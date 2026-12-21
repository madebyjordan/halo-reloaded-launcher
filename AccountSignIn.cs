using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HaloReloaded;

// The sign-in Halo 3 keeps for one profile. The file's name and contents match profile_account_path_at and
// save_account_file in the game's live.c, so a game reads one written here as its own.
internal sealed record AccountSignIn(string Xuid, string Name, string Token)
{
    internal const string Server = "https://34-68-131-83.sslip.io";

    // A record prints every value. This one must never reach a log or a message.
    public override string ToString() => "Sign-in";

    // Made like the server's own: 36 random bytes, base64url.
    internal static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(36)).Replace('+', '-').Replace('/', '_');
    internal static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token))).ToLowerInvariant();

    internal static string FileName(string profile)
    {
        string tag = profile.ToLowerInvariant();
        ulong hash = 0xcbf29ce484222325;
        foreach (char c in tag + "/" + Server) hash = unchecked((hash ^ c) * 0x100000001b3);
        var slug = tag.Take(15).Select(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-');
        return $"live_account.{string.Concat(slug)}.{hash:X16}.json";
    }

    private static string[] Files(LibraryStore store, GameProfile player) =>
        new[] { player.Paths.Data, store.SharedAccounts }.Select(f => Path.Combine(f, FileName(player.Name))).ToArray();

    // Older versions of the game kept one sign-in for every profile.
    private static string Legacy(GameProfile player) => Path.Combine(player.Paths.Data, "live_account.json");

    private static AccountSignIn? Read(string file)
    {
        try
        {
            // The game reads no more than this either.
            if (!File.Exists(file) || new FileInfo(file).Length > 1023) return null;
            using var json = JsonDocument.Parse(File.ReadAllBytes(file));
            string Text(string key) => json.RootElement.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";
            var found = new AccountSignIn(Text("xuid"), Text("gamertag"), Text("token"));
            return Text("server") == Server && ProfileFiles.ValidId(found.Xuid) && found.Name.Length > 0 &&
                found.Token.Length > 0 && found.Token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? found : null;
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e) || e is InvalidOperationException) { return null; }
    }

    private static AccountSignIn? ReadLegacy(GameProfile player) => Read(Legacy(player)) is { } old &&
        old.Name.Equals(player.Name, StringComparison.OrdinalIgnoreCase) ? old : null;

    // In the order the game looks for one.
    internal static AccountSignIn[] All(LibraryStore store, GameProfile player)
    {
        var files = Files(store, player);
        return new[] { Read(files[0]), ReadLegacy(player), Read(files[1]) }.OfType<AccountSignIn>().Distinct().ToArray();
    }
    public static AccountSignIn? Find(LibraryStore store, GameProfile player) => All(store, player).FirstOrDefault();

    internal static string Taken(GameProfile player) => $"The profile {player.Name} on this device is signed in to another account.";

    // A file that cannot be read may still be somebody's only sign-in.
    internal static void Check(LibraryStore store, GameProfile player)
    {
        if (Files(store, player).Any(f => File.Exists(f) && new FileInfo(f).Length > 0 && Read(f) == null))
            throw new IOException(Taken(player));
    }

    public void Save(LibraryStore store, GameProfile player)
    {
        Check(store, player);
        if (All(store, player).Any(old => old.Xuid != Xuid)) throw new IOException(Taken(player));
        string text = $"{{\"xuid\":\"{Xuid}\",\"gamertag\":\"{Name}\",\"token\":\"{Token}\",\"server\":\"{Server}\"}}\n";
        foreach (string file in Files(store, player))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".sync.tmp";
            try
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var stream = new FileStream(temp, options))
                {
                    stream.Write(Encoding.ASCII.GetBytes(text));
                    stream.Flush(true);
                }
                File.Move(temp, file, true);
            }
            finally { File.Delete(temp); }
        }
    }
}
