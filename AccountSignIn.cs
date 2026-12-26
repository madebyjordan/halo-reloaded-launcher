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
    internal static bool ValidToken(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static ulong FileHash(string text)
    {
        ulong hash = 0xcbf29ce484222325;
        foreach (char c in text) hash = unchecked((hash ^ c) * 0x100000001b3);
        return hash;
    }

    internal static string FileName(string profile)
    {
        string tag = profile.ToLowerInvariant();
        ulong hash = FileHash(tag + "/" + Server);
        var slug = tag.Take(15).Select(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-');
        return $"live_account.{string.Concat(slug)}.{hash:X16}.json";
    }

    // Both games look in their own folder before using the shared sign-in. Keep a working ODST
    // sign-in available to the launcher even on a machine that has never played Halo 3.
    private static IEnumerable<string> Files(LibraryStore store, GameProfile player)
    {
        string file = FileName(player.Name);
        yield return Path.Combine(player.Paths.Data, file);
        yield return Path.Combine(store.SharedAccounts, file);
        if (store.IsMac) yield break;
        var profiles = PlayerProfiles.Discover(store, store.Current with { Profile = player.Name });
        string odst = Path.Combine(profiles.Odst.Paths.Profiles, file);
        // An install without its own file will already read the shared one.
        if (File.Exists(odst)) yield return odst;
    }

    private static AccountSignIn? Read(string file)
    {
        try
        {
            // The game reads no more than this either.
            if (!File.Exists(file) || new FileInfo(file).Length > 1023) return null;
            using var json = JsonDocument.Parse(ProfileFiles.Small(file, 1023));
            string Text(string key) => json.RootElement.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";
            var found = new AccountSignIn(Text("xuid").ToUpperInvariant(), Text("gamertag"), Text("token"));
            return Text("server") == Server && ProfileFiles.ValidId(found.Xuid) && found.Name.Length > 0 &&
                ValidToken(found.Token) ? found : null;
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e) || e is InvalidOperationException) { return null; }
    }

    private static AccountSignIn? ReadLegacy(GameProfile player) => Read(Path.Combine(player.Paths.Data, "live_account.json")) is { } old &&
        old.Name.Equals(player.Name, StringComparison.OrdinalIgnoreCase) ? old : null;

    // In the order the game looks for one.
    internal static AccountSignIn[] All(LibraryStore store, GameProfile player)
    {
        var files = Files(store, player).ToArray();
        return new[] { Read(files[0]), ReadLegacy(player) }.Concat(files.Skip(1).Select(Read))
            .OfType<AccountSignIn>().Distinct().ToArray();
    }
    public static AccountSignIn? Find(LibraryStore store, GameProfile player) => All(store, player).FirstOrDefault();

    internal static string Taken(GameProfile player) => $"The profile {player.Name} on this device is signed in to another account.";

    // A file that cannot be read may still be somebody's only sign-in.
    internal static void Check(LibraryStore store, GameProfile player)
    {
        if (Files(store, player).Any(f => Directory.Exists(f) ||
            File.Exists(f) && new FileInfo(f).Length > 0 && Read(f) == null))
            throw new IOException(Taken(player));
    }

    // The service only issues the first sign-in once. Check both destinations before asking.
    internal static void PrepareRegistration(LibraryStore store, GameProfile player)
    {
        foreach (string file in Files(store, player))
        {
            ProfileFiles.CheckPath(file, true);
            if (ProfileFiles.Attributes(file) != null) throw new IOException(Taken(player));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var probe = new FileStream(file + "." + Guid.NewGuid().ToString("N") + ".sync.tmp",
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
    }

    internal static void CheckOwner(LibraryStore store, GameProfile player, string id)
    {
        if (!ProfileFiles.ValidId(id)) throw new InvalidDataException("Invalid player ID.");
        // Halo 3 keeps the original name for a renamed player's saves. Never create a second owner.
        string marker = Path.Combine(player.Paths.Data, $"live_profile.{FileHash(Server):X16}.{id}.txt");
        if (ProfileFiles.Attributes(marker) != null)
        {
            string owner = Encoding.ASCII.GetString(ProfileFiles.Small(marker, 15));
            if (!owner.Equals(player.Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("This player already has a different local profile. Select the original profile to keep your saves.");
        }
        foreach (var (name, saved) in store.Current.Accounts)
        {
            bool same = name.Equals(player.Name, StringComparison.OrdinalIgnoreCase);
            if (same && saved.Xuid != id) throw new InvalidDataException(Taken(player));
            if (!same && saved.Xuid == id)
                throw new InvalidDataException($"This account already uses {name}. Switch to that profile to keep your progress.");
        }
    }

    internal static bool NeedsSharing(LibraryStore store, PlayerProfiles profiles, Title title, AccountSignIn[] saved)
    {
        if (saved.Length == 0) return false;
        if (saved.Length > 1) return true;
        string file = FileName(profiles.Name);
        string root = title == Title.Halo3 ? profiles.Halo3.Paths.Data : profiles.Odst.Paths.Profiles;
        return !File.Exists(Path.Combine(root, file)) && !File.Exists(Path.Combine(store.SharedAccounts, file));
    }

    public void Save(LibraryStore store, GameProfile player)
    {
        Check(store, player);
        CheckOwner(store, player, Xuid);
        if (All(store, player).Any(old => old.Xuid != Xuid)) throw new IOException(Taken(player));
        string text = JsonSerializer.Serialize(new { xuid = Xuid, gamertag = Name, token = Token, server = Server }) + "\n";
        foreach (string file in Files(store, player))
        {
            if (Read(file) == this) continue;
            ProfileFiles.CheckPath(file, true);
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
