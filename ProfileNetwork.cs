using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace HaloReloaded;

// Discovery contains only a protocol marker and a fresh request nonce. No account
// names or pairing codes are advertised. Only the device offering a profile listens.
internal sealed class ProfileNetwork
{
    private static ReadOnlySpan<byte> Query => "HaloReloaded/sync/1?"u8;
    private readonly record struct Subnet(uint Network, uint Mask)
    {
        public IPAddress Broadcast
        {
            get
            {
                byte[] address = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(address, Network | ~Mask);
                return new IPAddress(address);
            }
        }
    }

    private readonly Subnet[] subnets;
    private readonly bool test;
    internal int Port { get; }
    internal IPAddress Bind => test ? IPAddress.Loopback : IPAddress.Any;

    private static uint Number(IPAddress address) => BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes());
    private static bool Private(uint ip) => ip >> 24 == 10 || ip >> 20 == 0xAC1 ||
        ip >> 16 is 0xC0A8 or 0xA9FE;

    internal bool Local(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        if (test) return address.Equals(IPAddress.Loopback);
        uint ip = Number(address);
        return Private(ip) && subnets.Any(s => (ip & s.Mask) == s.Network);
    }

    internal ProfileNetwork(int? loopbackPort = null)
    {
        test = loopbackPort.HasValue;
        Port = loopbackPort ?? 49763;
        if (test) { subnets = []; return; }
        subnets = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork &&
                a.PrefixLength is >= 8 and <= 30 && Private(Number(a.Address)))
            .Select(a => new Subnet(Number(a.Address) & Number(a.IPv4Mask), Number(a.IPv4Mask)))
            .Distinct().ToArray();
        if (subnets.Length == 0)
            throw new IOException("Connect both devices to the same private Wi-Fi or Ethernet network, or use Export profile.");
    }

    internal async Task Respond(UdpClient socket, CancellationToken token)
    {
        while (true)
        {
            var packet = await socket.ReceiveAsync(token);
            byte[] data = packet.Buffer;
            if (data.Length != Query.Length + 16 || !data.AsSpan().StartsWith(Query) ||
                !Local(packet.RemoteEndPoint.Address)) continue;
            data[Query.Length - 1] = (byte)'!';
            await socket.SendAsync(data, packet.RemoteEndPoint, token);
        }
    }

    internal async IAsyncEnumerable<IPEndPoint> Find([EnumeratorCancellation] CancellationToken token)
    {
        using var socket = new UdpClient(new IPEndPoint(Bind, 0)) { EnableBroadcast = true };
        var destinations = test ? [IPAddress.Loopback] : subnets.Select(s => s.Broadcast).ToArray();
        var query = RandomNumberGenerator.GetBytes(Query.Length + 16);
        Query.CopyTo(query);
        byte[] reply = (byte[])query.Clone();
        reply[Query.Length - 1] = (byte)'!';
        using var search = CancellationTokenSource.CreateLinkedTokenSource(token);
        search.CancelAfter(TimeSpan.FromSeconds(12));
        while (!search.IsCancellationRequested)
        {
            foreach (var address in destinations)
            {
                try { await socket.SendAsync(query, new IPEndPoint(address, Port), token); }
                catch (SocketException) when (destinations.Length > 1) { }
            }
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(search.Token);
            attempt.CancelAfter(TimeSpan.FromSeconds(1));
            while (!attempt.IsCancellationRequested)
            {
                UdpReceiveResult packet;
                try { packet = await socket.ReceiveAsync(attempt.Token); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { break; }
                if (packet.RemoteEndPoint.Port == Port && Local(packet.RemoteEndPoint.Address) &&
                    packet.Buffer.AsSpan().SequenceEqual(reply))
                    yield return packet.RemoteEndPoint;
            }
        }
        token.ThrowIfCancellationRequested();
    }
}
