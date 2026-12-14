using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace HaloReloaded;

// A verified archive lives only until the review dialog is dismissed or the
// existing, journalled import completes. Never put received files into Backups.
internal sealed class SyncFile : IDisposable
{
    internal string Path { get; }
    internal SyncFile(LibraryStore store)
    {
        ProfileFiles.CheckPath(store.RecoveryFolder, true);
        Directory.CreateDirectory(store.RecoveryFolder);
        Path = System.IO.Path.Combine(store.RecoveryFolder, $"sync-{Guid.NewGuid():N}.haloprofile");
    }

    public void Dispose() => File.Delete(Path);
}

internal sealed class ProfileSync(ProfileNetwork network)
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private const string Host = "halo-reloaded.local";
    private const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    internal static bool Valid(string code) => code.Length == 6 && code.All(Alphabet.Contains);

    // A short, out-of-band pin identifies the ephemeral TLS certificate, not a
    // reusable password. The source must separately approve a matching number
    // for this connection before we even read the player's files.
    private static string Code(X509Certificate certificate)
    {
        uint bits = BinaryPrimitives.ReadUInt32BigEndian(certificate.GetCertHash(HashAlgorithmName.SHA256));
        Span<char> result = stackalloc char[6];
        for (int i = 0; i < result.Length; i++, bits >>= 5) result[i] = Alphabet[(int)(bits & 31)];
        return new string(result);
    }

    private static X509Certificate2 Certificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + Host, key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        using var generated = request.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(10));
        // Schannel needs a key handle from an imported certificate. The default
        // import is temporary (no PersistKeySet) and is disposed after one offer.
        byte[] pfx = generated.Export(X509ContentType.Pfx);
        try { return new X509Certificate2(pfx); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    private static string Match(X509Certificate certificate, byte[] challenge)
    {
        byte[] digest = SHA256.HashData([.. certificate.GetCertHash(HashAlgorithmName.SHA256), .. challenge]);
        return (BinaryPrimitives.ReadUInt32BigEndian(digest) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    internal async Task Send(Action<string> ready, Func<string, bool, Task<bool>> approve,
        Func<bool, CancellationToken, string> export, CancellationToken token)
    {
        using var certificate = Certificate();
        using var tcp = new TcpListener(network.Bind, network.Port);
        tcp.Start(4);
        using var udp = new UdpClient(new IPEndPoint(network.Bind, network.Port));
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
        waiting.CancelAfter(Lifetime);
        using var advertising = CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
        var discovery = network.Respond(udp, advertising.Token);
        try
        {
            ready(Code(certificate));
            while (true)
            {
                var accept = tcp.AcceptTcpClientAsync(waiting.Token).AsTask();
                if (await Task.WhenAny(discovery, accept) == discovery) await discovery;
                using var client = await accept;
                if (client.Client.RemoteEndPoint is not IPEndPoint peer || !network.Local(peer.Address)) continue;
                using var channel = new SslStream(client.GetStream());
                byte[] request = new byte[1];
                try
                {
                    using var handshake = CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
                    handshake.CancelAfter(TimeSpan.FromSeconds(5));
                    await channel.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = certificate, AllowRenegotiation = false, AllowTlsResume = false
                    }, handshake.Token);
                    await channel.ReadExactlyAsync(request, handshake.Token);
                    if (request[0] is not (1 or 2)) continue;
                }
                catch (Exception ex) when (!waiting.IsCancellationRequested &&
                    ex is AuthenticationException or IOException or OperationCanceledException) { continue; }

                // One request consumes the offer, even when declined.
                advertising.Cancel();
                tcp.Stop();
                bool halo3Only = request[0] == 1;
                var challenge = RandomNumberGenerator.GetBytes(32);
                await channel.WriteAsync(challenge, waiting.Token);
                bool allowed = await approve(Match(certificate, challenge), halo3Only).WaitAsync(waiting.Token);
                waiting.Token.ThrowIfCancellationRequested();
                if (!allowed)
                {
                    await channel.WriteAsync(new byte[8], token);
                    throw new OperationCanceledException("Profile transfer declined.");
                }
                waiting.Cancel();
                string path = export(halo3Only, token);
                await using var input = File.OpenRead(path);
                var header = new byte[8];
                BinaryPrimitives.WriteInt64BigEndian(header, input.Length);
                await channel.WriteAsync(header, token);
                await input.CopyToAsync(channel, 65536, token);
                await channel.ReadExactlyAsync(request, token);
                if (request[0] != 1) throw new IOException("The other device could not verify the profile.");
                return;
            }
        }
        finally
        {
            waiting.Cancel();
            try { await discovery; }
            catch (OperationCanceledException) when (advertising.IsCancellationRequested) { }
        }
    }

    internal async Task<ProfileBackup> Receive(string code, bool halo3Only, string path,
        Action<string> verify, CancellationToken token)
    {
        if (!Valid(code)) throw new InvalidDataException("Enter the six characters from the other launcher.");
        var tried = new HashSet<IPAddress>();
        await foreach (var peer in network.Find(token))
        {
            if (!tried.Add(peer.Address)) continue;
            using var client = new TcpClient(AddressFamily.InterNetwork);
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
            handshake.CancelAfter(TimeSpan.FromSeconds(4));
            try { await client.ConnectAsync(peer, handshake.Token); }
            catch (SocketException) { continue; }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { continue; }
            using var channel = new SslStream(client.GetStream(), false,
                (_, cert, _, _) => cert != null && Code(cert) == code);
            try
            {
                await channel.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = Host, AllowRenegotiation = false, AllowTlsResume = false
                }, handshake.Token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is AuthenticationException or IOException or OperationCanceledException) { continue; }

            await channel.WriteAsync(new byte[] { halo3Only ? (byte)1 : (byte)2 }, token);
            byte[] challenge = new byte[32];
            await channel.ReadExactlyAsync(challenge, token);
            verify(Match(channel.RemoteCertificate!, challenge));
            byte[] header = new byte[8];
            await channel.ReadExactlyAsync(header, token);
            long length = BinaryPrimitives.ReadInt64BigEndian(header);
            if (length == 0) throw new IOException("The other device declined the transfer.");
            if (length is < 1 or > ProfileArchive.MaxArchive) throw new InvalidDataException("Invalid profile size.");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var output = new FileStream(path, options))
            {
                var buffer = new byte[65536];
                while (length > 0)
                {
                    int count = (int)Math.Min(length, buffer.Length);
                    await channel.ReadExactlyAsync(buffer.AsMemory(0, count), token);
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    length -= count;
                }
            }
            var backup = ProfileArchive.Read(path, true, token);
            await channel.WriteAsync(new byte[] { 1 }, token);
            return backup;
        }
        throw new IOException("No matching launcher found. Check the code and local network access on both devices. You can also use Export profile and Import profile.");
    }
}
