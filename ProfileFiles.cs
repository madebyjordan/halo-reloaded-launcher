using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HaloReloaded;

// Launchers up to 1.5.4 noted a mission's save under the name Saves too. That note says nothing here, so this one has
// a name of its own, which those launchers ignore in turn.
internal sealed record PlayerLocation(Game Game, string Name, string Id, string Profiles, string Data,
    DateTimeOffset? Played, bool HadProgress, bool HadIdentity, string? Alternatives = null, bool Settings = false,
    bool Achievements = false, [property: JsonPropertyName("KeptSaves")] bool Saves = false);

internal sealed record ProgressFile(string Name, string Source, long Size, DateTimeOffset Modified);

// Only files belonging to a particular local player and title can enter an archive.
// All paths in an archive are relative to one of these two logical roots. Account
// data, cache files, game binaries, shared downloadable content and paths stay out.
internal static class ProfileFiles
{
    internal const int MaxFiles = 2048;
    internal const long MaxBytes = 512L * 1024 * 1024;
    internal const long MaxFile = 128L * 1024 * 1024;
    internal static readonly StringComparer Paths = OperatingSystem.IsWindows() ?
        StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    internal static bool ValidId(string? id) => id is { Length: 16 } && id != "0000000000000000" &&
        id.All(char.IsAsciiHexDigit) && id == id.ToUpperInvariant();
    internal static bool FileProblem(Exception e) => e is IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Text.Json.JsonException;
    internal static string Digest(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static string DigestText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static bool Hash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);

    internal static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    internal static void CheckPath(string path, bool writable = false)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("Choose an absolute folder path.");
        // No following file or directory links out of player storage, including
        // intermediate directories on a portable drive.
        for (string? part = Path.GetFullPath(path); part != null; part = Path.GetDirectoryName(part))
        {
            if (Attributes(part) is not { } attributes) continue;
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("A linked file or directory needs to be resolved before recovery.");
            if (writable && (attributes.HasFlag(FileAttributes.ReadOnly) && !attributes.HasFlag(FileAttributes.Directory) ||
                !OperatingSystem.IsWindows() && (File.GetUnixFileMode(part) &
                    (UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0))
                throw new UnauthorizedAccessException("The profile location is read-only.");
            // Only the nearest existing folder needs to permit new files.
            if (attributes.HasFlag(FileAttributes.Directory)) writable = false;
        }
    }

    internal static string ProgressRoot(Title title, GameProfile player) => title == Title.Halo3
        ? Path.Combine(player.Paths.Profiles, player.Xuid)
        : Path.Combine(player.Paths.Profiles, player.Xuid, title.TitleId);

    internal static string ContentRoot(Title title, GameProfile player) =>
        Path.Combine(player.Paths.Data, "content", player.Xuid, title.TitleId);

    private static bool SafePart(string part) => part.Length is > 0 and <= 150 && part[0] != '.' &&
        !part.EndsWith('.') && !part.EndsWith(' ') && !part.Any(c => c < 32 || "<>:\"\\|?*".Contains(c)) &&
        !Regex.IsMatch(part, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)", RegexOptions.IgnoreCase |
            RegexOptions.CultureInvariant) &&
        !part.Contains("account", StringComparison.OrdinalIgnoreCase) &&
        !part.Contains("token", StringComparison.OrdinalIgnoreCase);

    // A map the player saved in Forge, in a package of its own. Any other .map file belongs to the game.
    internal static bool ForgeMap(string name) => name.Split('/') is ["content", "00000001", _, var file] &&
        file.Equals("sandbox.map", StringComparison.OrdinalIgnoreCase);

    internal static bool Allowed(string? name)
    {
        if (name is "profile/profile_settings.bin" or "profile/achievements.bin" or "profile/save.dat") return true;
        if (name == null || name.Length > 440 || !name.StartsWith("content/", StringComparison.Ordinal)) return false;
        var pieces = name.Split('/');
        if (pieces.Length is < 3 or > 10 || pieces[1].Length != 8 || !pieces[1].All(char.IsAsciiHexDigit)
            || pieces[1] is "00000000" or "00000002" || !pieces.All(SafePart)) return false;
        if (ForgeMap(name)) return true;
        if (pieces.Length == 3) return name.EndsWith(".header", StringComparison.OrdinalIgnoreCase);
        return Path.GetExtension(name).ToLowerInvariant() is not
            (".exe" or ".com" or ".dll" or ".cmd" or ".ps1" or ".bat" or ".sh" or ".lnk" or ".desktop"
             or ".json" or ".ini" or ".iso" or ".pe" or ".xex" or ".map" or ".bik" or ".pack" or ".corrupt" or ".tmp");
    }

    internal static bool CanSetAside(string name) => name is "profile/achievements.bin" or "profile/profile_settings.bin"
        or "profile/achievements.bin.corrupt" or "profile/profile_settings.bin.corrupt";

    internal static string Target(Title title, GameProfile player, string name)
    {
        if (!ValidId(player.Xuid)) throw new InvalidDataException("Invalid local player ID.");
        return name switch
        {
            "catalog" => Path.Combine(player.Paths.Profiles, "catalog.txt"),
            "identity" when title == Title.Odst => Path.Combine(player.Paths.Profiles, player.Xuid, "profile.txt"),
            "controls" => player.Paths.Config,
            _ when CanSetAside(name) => Path.Combine(ProgressRoot(title, player), name[8..]),
            _ when Allowed(name) => name.StartsWith("profile/", StringComparison.Ordinal)
                ? Path.Combine(ProgressRoot(title, player), name[8..])
                : Path.Combine(ContentRoot(title, player), name[8..].Replace('/', Path.DirectorySeparatorChar)),
            _ => throw new InvalidDataException("Unsupported profile file.")
        };
    }

    internal static IReadOnlyList<ProgressFile> Enumerate(Title t, GameProfile player, bool checkWrite = false)
    {
        var files = new List<ProgressFile>();
        long total = 0;
        void Add(string name, string path)
        {
            if (Attributes(path) is not { } attributes) return;
            if (attributes.HasFlag(FileAttributes.Directory)) throw new IOException("A profile file is now a folder.");
            var info = new FileInfo(path);
            CheckPath(path, checkWrite);
            if (files.Count >= MaxFiles || info.Length > MaxFile || (total += info.Length) > MaxBytes)
                throw new InvalidDataException("The profile is too large for a single backup.");
            files.Add(new(name, path, info.Length, info.LastWriteTimeUtc));
        }
        string root = ProgressRoot(t, player);
        CheckPath(root, checkWrite);
        foreach (var leaf in new[] { "profile_settings.bin", "achievements.bin", "save.dat" })
            Add("profile/" + leaf, Path.Combine(root, leaf));

        int entries = 0;
        void Walk(string folder, string prefix, int depth)
        {
            if (depth > 9) throw new InvalidDataException("The saved-game folder is nested too deeply.");
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if (++entries > 8192) throw new InvalidDataException("The saved-game folder has too many entries.");
                if (!SafePart(entry.Name) || (depth == 0 && (entry.Name.Length != 8 || !entry.Name.All(char.IsAsciiHexDigit)
                    || entry.Name is "00000002" or "00000000"))) continue;
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("A saved-game folder contains a linked file.");
                string name = prefix + "/" + entry.Name;
                if (entry is DirectoryInfo) Walk(entry.FullName, name, depth + 1);
                else if (Allowed(name)) Add(name, entry.FullName);
            }
        }
        string content = ContentRoot(t, player);
        CheckPath(content, checkWrite);
        if (Directory.Exists(content)) Walk(content, "content", 0);
        return files.OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
    }

    internal static byte[] Small(string path, int limit)
    {
        CheckPath(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > limit) throw new InvalidDataException("Unexpected profile file size.");
        var data = new byte[(int)input.Length];
        input.ReadExactly(data);
        return data;
    }

    internal static uint Fnv(ReadOnlySpan<byte> bytes)
    {
        uint result = 2166136261;
        foreach (byte b in bytes) result = unchecked((result ^ b) * 16777619);
        return result;
    }

    // Match profile_settings_parse in the native game. A malformed file is never
    // fixed by inventing values or recomputing a check over damaged data.
    internal static bool SettingsValid(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 24 or > 65536 || !bytes[..4].SequenceEqual("H3PS"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]) != bytes.Length - 24
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]) != Fnv(bytes[24..])) return false;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        if (count > 64) return false;
        var ids = new HashSet<uint>();
        var data = bytes[24..];
        for (int i = 0; i < count; i++)
        {
            if (data.Length < 12) return false;
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(data);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
            uint capacity = (id >> 16) & 0xfff;
            if (!ids.Add(id) || type != id >> 28 || size > 1000 || !(type switch
            {
                1 or 5 => size == 4,
                2 or 3 or 7 => size == 8,
                4 or 6 => capacity <= 1000 && size <= capacity && (type != 4 || size % 2 == 0),
                _ => false
            })) return false;
            int length = 12 + (((int)size + 3) & ~3);
            if (data.Length < length) return false;
            data = data[length..];
        }
        return data.IsEmpty;
    }

    internal static int? Validate(Title t, string id, string name, string path)
    {
        if (name == "profile/achievements.bin")
            return PlayerRecord.EarnedIds(Small(path, 24 + 128 * 16))?.Count
                ?? throw new InvalidDataException("The achievement record is damaged.");
        if (name == "profile/profile_settings.bin" && !SettingsValid(Small(path, 65536)))
            throw new InvalidDataException("The profile settings record is damaged.");
        if (name.StartsWith("content/", StringComparison.Ordinal) && name.Split('/').Length == 3)
        {
            var data = Small(path, 336).AsSpan();
            if (data.Length != 336 || !data[..4].SequenceEqual("H3CH"u8)
                || BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != 1 ||
                BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) != Fnv(data[12..]) ||
                BinaryPrimitives.ReadUInt64LittleEndian(data[12..]) != ulong.Parse(id, NumberStyles.HexNumber) ||
                BinaryPrimitives.ReadUInt32LittleEndian(data[20..]) != uint.Parse(t.TitleId, NumberStyles.HexNumber) ||
                BinaryPrimitives.ReadUInt32LittleEndian(data[24..]) != uint.Parse(name.Split('/')[1], NumberStyles.HexNumber))
                throw new InvalidDataException("A saved-game header is damaged or belongs to a different player.");
        }
        return null;
    }

    // Match PORT_KBM_ACTIONS and port_kbm_code_of. Ignore any other options a
    // third-party tool might store in the same section of the configuration.
    private static readonly HashSet<string> Actions = new((
        "move_forward move_back move_left move_right jump crouch fire zoom fire_left melee throw_grenade " +
        "reload action use_equipment switch_weapon switch_grenade flashlight vehicle_boost dpad_up dpad_down " +
        "dpad_left dpad_right scoreboard pause start_menu guide").Split(' '), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Keys = new((
        "none escape tab space return backspace up down left right lshift rshift lctrl rctrl lalt ralt " +
        "capslock home end insert delete pageup pagedown grave minus equals lbracket rbracket backslash " +
        "semicolon apostrophe comma period slash mouse_left mouse_right mouse_middle mouse4 mouse5 wheel_up " +
        "wheel_down wheel esc enter ctrl control shift alt del lmb rmb mmb mouse1 mouse2 mouse3 wheelup wheeldown " +
        "f1 f2 f3 f4 f5 f6 f7 f8 f9 f10 f11 f12").Split(' '), StringComparer.OrdinalIgnoreCase);

    internal static bool IsControl(string key, string? value)
    {
        if (key.Length > 70 || !Ini.ValidKey(key) || value is not { Length: > 0 and <= 32 } ||
            value.Any(c => c < 32 || c > 126)) return false;
        var k = key.ToLowerInvariant();
        if (k.StartsWith("bindings/", StringComparison.Ordinal) && Actions.Contains(k[9..]))
        {
            var codes = value.Split(',', StringSplitOptions.TrimEntries);
            return codes.Length <= 2 && codes.All(code =>
                code.Length == 1 && char.IsAsciiLetterOrDigit(code[0]) || Keys.Contains(code));
        }
        bool Number(decimal min, decimal max) => decimal.TryParse(value, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var n) && n >= min && n <= max;
        return k switch
        {
            "input/raw_mouse" or "input/invert_mouse_y" or "input/crouch_hold" or "input/dual_wield_by_hand"
                => value.ToLowerInvariant() is "1" or "0" or "on" or "off" or "true" or "false" or "yes" or "no",
            "input/mouse_sensitivity" => Number(.1m, 10),
            "input/mouse_acceleration" => Number(0, 2),
            "input/mouse_zoom_sensitivity" or "input/mouse_vehicle_sensitivity" => Number(.1m, 3),
            "input/vibration" => value.All(char.IsAsciiDigit) && Number(0, 100),
            "input/kbm_preset" => value.ToLowerInvariant() is "modern" or "classic",
            "input/controller_aiming" => value.ToLowerInvariant() is "modern" or "original",
            _ => false
        };
    }

    internal static Dictionary<string, string> Controls(GamePaths paths)
    {
        CheckPath(paths.Config);
        return Ini.Read(paths.Config).Where(p => IsControl(p.Key, p.Value))
            .ToDictionary(p => p.Key.ToLowerInvariant(), p => p.Value, StringComparer.Ordinal);
    }
}
