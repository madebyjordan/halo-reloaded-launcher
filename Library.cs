using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace HaloReloaded;

internal enum Game { Halo3, Odst }

internal sealed record Title(Game Id, string Name, string Slug, string Key, string Repo, string TitleId,
    string Map, string Ini, string Media, string UnixName)
{
    public static readonly Title Halo3 = new(Game.Halo3, "Halo 3", "Halo3", "halo3", "madebyjordan/halo-3-reloaded",
        "4D5307E6", "005_intro.map", "halo3.ini", "Halo 3 game disc", "halo3");
    public static readonly Title Odst = new(Game.Odst, "ODST", "Halo3ODST", "odst", "madebyjordan/odst-reloaded",
        "4D530877", "h100.map", "halo3_odst.ini", "ODST Campaign Disc 1", "halo3-odst");
    public static readonly Title[] All = [Halo3, Odst];
    public static Title For(Game id) => id == Game.Odst ? Odst : Halo3;
    public Title Other => Id == Game.Halo3 ? Odst : Halo3;
    public string WindowsInstallName => Id == Game.Halo3 ? "Halo 3" : "Halo 3 ODST";
    public string EntryName(bool windows) => windows ? Slug + ".exe" : "AppRun";
    public string Asset(string version, bool windows) => windows
        ? Slug + "-Windows-Portable.zip" : $"{Slug}-{version}-Linux-x86_64.tar.gz";
    public string Tool(string dir, string tool) => OperatingSystem.IsWindows()
        ? Path.Combine(dir, "bin", tool + ".exe") : Path.Combine(dir, "usr", "bin", tool);
    public bool ValidDisc(string? folder) => !string.IsNullOrEmpty(folder) &&
        File.Exists(Path.Combine(folder, "default.xex")) && File.Exists(Path.Combine(folder, "maps", Map));
    public string RequireDisc(string folder)
    {
        if (ValidDisc(folder)) return Path.GetFullPath(folder);
        if (Other.ValidDisc(folder))
            throw new InvalidDataException($"This folder is for {Other.Name}. Choose your {Media}.");
        throw new InvalidDataException($"Choose the extracted {Media} containing default.xex and maps/{Map}.");
    }
}

// Managed describes ownership of the program only. A downloaded replacement
// for a linked program keeps the original player's folders in LinkedPaths.
internal sealed record Installation(string Entry, string Version, bool Managed, string? Disc = null,
    string? Mythic = null, bool NeedsSetup = false, GamePaths? LinkedPaths = null)
{
    // Receipts live outside the signed app, at the same level as the whole bundle.
    [JsonIgnore] public string Directory => Managed && Entry.EndsWith(Path.DirectorySeparatorChar + MacGame.RelativeEntry,
        StringComparison.Ordinal) ? Entry[..^(MacGame.RelativeEntry.Length + 1)] : Path.GetDirectoryName(Entry)!;
}

internal sealed record Slot(Installation? Install = null, bool Beta = false, long Seconds = 0,
    [property: JsonPropertyName("Profile"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? LegacyProfile = null, Installation? Previous = null, Guid Transaction = default,
    string? LastDisc = null, string? LastMythic = null)
{
    [JsonIgnore] public string Branch => Beta ? "Beta" : "Stable";
    public string[] UpdateHistory { get; init; } = [];
}
internal sealed record SyncedItem(long Version, string Hash, string? ScoreHash = null);
internal sealed record SyncedAccount(string Xuid)
{
    public Dictionary<string, SyncedItem> Items { get; init; } = [];
}

internal sealed record Library(string Root, Game Selected = Game.Halo3, bool Offline = false)
{
    public Slot Halo3 { get; init; } = new();
    public Slot Odst { get; init; } = new();
    public string? Profile { get; init; }
    public string[] KnownProfiles { get; init; } = [];
    public Dictionary<string, DateTimeOffset> ProfileCreated { get; init; } = [];
    public Dictionary<string, Gamerscore> Scores { get; init; } = [];
    internal Gamerscore Score(string name) => Scores.GetValueOrDefault(name) ?? Gamerscore.Empty;
    internal Library WithScore(string name, Gamerscore score)
    {
        if (Score(name).Same(score)) return this;
        var scores = new Dictionary<string, Gamerscore>(Scores);
        if (score.Total == null) scores.Remove(name);
        else scores[name] = score;
        return this with { Scores = scores };
    }
    // By profile name: accounts used on more than one machine, and what this machine last had of each.
    public Dictionary<string, SyncedAccount> Accounts { get; init; } = [];
    public bool AutomaticLauncherUpdates { get; init; } = true;
    public bool AutomaticProfileBackups { get; init; } = true;
    public PlayerLocation[] Players { get; init; } = [];
    public PlayerLocation? Last(Title title, string name) => Players.FirstOrDefault(x => x.Game == title.Id &&
        x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public Library Remember(PlayerLocation location) => this with
    {
        Players = Players.Prepend(location).DistinctBy(x => (x.Game, x.Name.ToUpperInvariant(), x.Profiles, x.Data))
            .Take(96).ToArray()
    };

    public Slot this[Title t] => t.Id == Game.Halo3 ? Halo3 : Odst;
    public Library With(Title t, Slot slot) => t.Id == Game.Halo3 ? this with { Halo3 = slot } : this with { Odst = slot };
}

internal sealed record GamePaths(string Data, string Config, string Profiles, string Dlc)
{
    public bool HasMaps => DiscMedia.ExtraMaps
        .All(name => File.Exists(Path.Combine(Dlc, "odst_mythic", name)));

    public static string? FindDisc(Title t, string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        try { path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (Path.GetFileName(path).Equals("maps", StringComparison.OrdinalIgnoreCase))
            path = Path.GetDirectoryName(path)!;
        return new[] { path, Path.Combine(path, "disc"), Path.Combine(path, "data", "disc") }
            .FirstOrDefault(t.ValidDisc);
    }

    public static string? FindDlc(string path, bool requireCatalogue = false)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.GetFileName(path) == "odst_mythic") path = Path.GetDirectoryName(path)!;
        string? fallback = null;
        foreach (var root in new[] { path, Path.Combine(path, "launcher-dlc"), Path.Combine(path, "dlc") })
        {
            if (!DiscMedia.ExtraMaps.All(map =>
                new FileInfo(Path.Combine(root, "odst_mythic", map)) is { Exists: true, Length: > 0 })) continue;
            if ((!requireCatalogue && root == path) || PlayerRecord.DiscTwoTotal(root) is > 49) return root;
            fallback ??= root;
        }
        return requireCatalogue ? null : fallback;
    }

    public static bool HasMarketplacePackages(string folder)
    {
        if (!Directory.Exists(folder)) return false;
        Span<byte> signature = stackalloc byte[4];
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (string file in Directory.EnumerateFiles(folder, "*", options).Take(512))
        {
            try
            {
                using var stream = File.OpenRead(file);
                if (stream.Read(signature) == 4 && (signature.SequenceEqual("LIVE"u8) ||
                    signature.SequenceEqual("PIRS"u8) || signature.SequenceEqual("CON "u8))) return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return false;
    }

    public string? SavedDisc(Title t, Installation install)
    {
        if (FindDisc(t, install.Disc) is { } known) return known;
        string? preference = null;
        try { preference = Preference(Data, "disc_path"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var dir in new[] { preference, t == Title.Halo3 ? MacGame.Disc(Data) : null,
                                    Path.Combine(Data, "disc"),
                                    Path.Combine(install.Directory, "disc") })
            if (FindDisc(t, dir) is { } found) return found;
        return null;
    }

    public static string? Preference(string data, string key)
    {
        var file = Path.Combine(data, "launcher.ini");
        if (!File.Exists(file) || new FileInfo(file).Length > 256 * 1024) return null;
        var line = File.ReadLines(file).FirstOrDefault(x => x.StartsWith(key + "=", StringComparison.Ordinal));
        return line?[(key.Length + 1)..];
    }
}

internal sealed class LibraryStore
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string Local => OperatingSystem.IsWindows()
        ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        : OperatingSystem.IsMacOS() ? Path.Combine(Home, "Library", "Application Support")
        : Xdg("XDG_DATA_HOME", Path.Combine(Home, ".local", "share"));
    public static string Xdg(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return value != null && Path.IsPathFullyQualified(value) ? value : fallback;
    }
    public static string DefaultHome => Path.Combine(Local, OperatingSystem.IsLinux() ? "halo-reloaded" : "Halo Reloaded");
    public static string DefaultRoot => OperatingSystem.IsWindows()
        ? Path.Combine(Local, "Programs", "Halo Reloaded") : DefaultHome;
    public string State { get; }
    public Target Platform { get; }
    public bool IsMac => Platform.IsMac();
    public IEnumerable<Title> Titles => Title.All.Where(t => Platform.Supports(t));
    public string UserData { get; }
    private readonly bool isolated;
    internal bool Isolated => isolated;
    public string SharedProfiles => Path.Combine(UserData, "halo-profiles");
    // The folder Halo 3 and ODST share their sign-ins in (shared_accounts_directory in the game's live.c).
    // On a Mac it is not in Application Support, where the rest of the player's data is.
    internal string SharedAccounts =>
        isolated ? Path.Combine(UserData, "halo3online", "accounts") :
        Environment.GetEnvironmentVariable("HALO_ONLINE_ACCOUNTS") is { Length: > 0 } folder ? Path.GetFullPath(folder) :
        Path.Combine(OperatingSystem.IsWindows() ? Local : Xdg("XDG_DATA_HOME", Path.Combine(Home, ".local", "share")),
            "halo3online", "accounts");
    private string ManagedOdstProfiles
    {
        get
        {
            if (OdstProfilesOverride != null) return OdstProfilesOverride;
            string local = Path.Combine(State, "data", Title.Odst.Key, "profiles");
            // New Linux libraries are self-contained. Preserve pre-existing shared saves.
            return Platform == Target.Linux && !Directory.Exists(SharedProfiles) ? local : SharedProfiles;
        }
    }
    public string? OdstProfilesOverride { get; }
    public string LibraryFile => Path.Combine(State, "library.json");
    public string RecoveryFolder => Path.Combine(State, "recovery");
    public string LastLibrary => Path.Combine(RecoveryFolder, "library.last-good.json");
    public bool NeedsLibraryRecovery { get; private set; }
    public bool HasLastLibrary { get; private set; }
    public string? MirrorWarning { get; private set; }
    // Match the native app's flock while replacing data shared with Finder installs.
    internal FileStream? LockMacGame()
    {
        if (!IsMac) return null;
        string data = Paths(Title.Halo3).Data;
        Directory.CreateDirectory(data);
        try { return new FileStream(Path.Combine(data, ".halo3-app.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) { throw new IOException("Quit Halo 3 before changing game files or profiles.", e); }
    }

    // The standalone Windows launcher remembers data directories, newest first.
    // Do not scan drives or look in unrelated folders for a player's files.
    internal IEnumerable<string> PreviousHaloData()
    {
        string file = Path.Combine(UserData, "halo3online", "installs.txt");
        if (!File.Exists(file)) yield break;
        string history;
        try { history = Encoding.UTF8.GetString(ProfileFiles.Small(file, 65536)); }
        catch (Exception e) when (ProfileFiles.FileProblem(e)) { yield break; }
        foreach (string entry in history.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(ProfileFiles.Paths).Take(16))
        {
            if (entry.Length > 1024 || !Absolute(entry) || entry.StartsWith(@"\\") || entry.StartsWith("//")) continue;
            string path;
            try
            {
                path = Path.GetFullPath(entry);
                if (!Directory.Exists(path)) continue;
                ProfileFiles.CheckPath(path);
            }
            catch (Exception e) when (ProfileFiles.FileProblem(e)) { continue; }
            yield return path;
        }
    }
    public Library Current { get; private set; }
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, MaxDepth = 16 };

    public static FileStream Acquire(string home)
    {
        Directory.CreateDirectory(home);
        try
        {
            return new FileStream(Path.Combine(home, "launcher.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e)
        {
            throw new IOException("Halo Reloaded is already open or the library is unavailable.", e);
        }
    }

    public LibraryStore(string? home = null, string? userData = null, Target? platform = null)
    {
        Platform = platform ?? Platforms.Current;
        State = Path.GetFullPath(home ?? DefaultHome);
        isolated = home != null;
        // An isolated library (e.g. a fixture) must not consult the host user's profiles.
        UserData = userData ?? (home == null ? Local : Path.Combine(State, "user"));
        if (home == null && Environment.GetEnvironmentVariable("ODST_PROFILES") is { Length: > 0 } root &&
            Path.IsPathFullyQualified(root)) OdstProfilesOverride = Path.GetFullPath(root);
        Directory.CreateDirectory(State);
        Current = new(home == null ? DefaultRoot : Path.Combine(State, "library"));
        if (!File.Exists(LibraryFile) && !File.Exists(LastLibrary)) return;
        try { Current = SupportedSelection(ReadLibrary(LibraryFile)); }
        catch (Exception e) when (BadLibrary(e))
        {
            NeedsLibraryRecovery = true;
            try { Current = SupportedSelection(ReadLibrary(LastLibrary)); HasLastLibrary = true; }
            catch (Exception error) when (BadLibrary(error)) { /* The independent profile archives are still available. */ }
            return;
        }
    }

    private static bool BadLibrary(Exception e) => e is JsonException or InvalidDataException or IOException
        or UnauthorizedAccessException or ArgumentException;

    private Library ReadLibrary(string file)
    {
        if (new FileInfo(file).Length > 256 * 1024) throw new InvalidDataException("Invalid library size.");
        var value = JsonSerializer.Deserialize<Library>(File.ReadAllText(file), Json)
            ?? throw new InvalidDataException("The library record is empty.");
        if (value.Halo3 == null || value.Odst == null || !Enum.IsDefined(value.Selected) ||
            (value.Profile != null && !PlayerProfiles.ValidName(value.Profile)) ||
            !Absolute(value.Root) || value.Players is not { Length: <= 96 } ||
            value.Players.Any(p => p == null || !Enum.IsDefined(p.Game) || !PlayerProfiles.ValidName(p.Name)
                || !ProfileFiles.ValidId(p.Id) || !Absolute(p.Data) || !Absolute(p.Profiles)))
            throw new InvalidDataException("Invalid Halo Reloaded library.");
        foreach (var t in Title.All)
            if (value[t].Install is { } i && (!Absolute(i.Entry) || string.IsNullOrWhiteSpace(i.Version) ||
                (i.LinkedPaths is { } paths && (!Absolute(paths.Data) || !Absolute(paths.Profiles)
                    || !Absolute(paths.Config) || !Absolute(paths.Dlc)))))
                throw new InvalidDataException($"Invalid {t.Name} installation record.");
        // Early manual links did not record the standalone channel or folders.
        // Capture them once, so a later choice in Reloaded survives a restart.
        foreach (var title in Titles)
            if (value[title].Install is { Managed: false, LinkedPaths: null } linked)
                value = value.With(title, LinkedSlot(title, value[title], linked));
        // A damaged display cache must not block recovery of the actual profiles.
        if (value.Scores == null || value.Scores.Any(p => !PlayerProfiles.ValidName(p.Key) || p.Value?.Valid != true))
            value = value with { Scores = [] };
        if (value.Accounts == null || value.Accounts.Any(a => !PlayerProfiles.ValidName(a.Key) || a.Value is not { Items: not null } ||
            !ProfileFiles.ValidId(a.Value.Xuid) || a.Value.Items.Any(i => i.Value is not { Hash: not null })))
            value = value with { Accounts = [] };
        return PlayerProfiles.Migrate(value);
    }

    private static bool Absolute(string? path) => !string.IsNullOrWhiteSpace(path) &&
        !path.Contains('\0') && Path.IsPathFullyQualified(path);

    public void RecoverLibrary()
    {
        if (!NeedsLibraryRecovery) return;
        Directory.CreateDirectory(RecoveryFolder);
        // Never replace the only copy of a broken record. Preserve it for manual recovery.
        if (File.Exists(LibraryFile))
            File.Move(LibraryFile, Path.Combine(RecoveryFolder, $"library-damaged-{Guid.NewGuid():N}.json"));
        NeedsLibraryRecovery = false;
        try { Save(Current); }
        catch { NeedsLibraryRecovery = true; throw; }
    }

    public PlayerProfiles LoadProfiles()
    {
        var profiles = PlayerProfiles.Discover(this);
        // Persist an inferred account with the next ordinary library save. Opening
        // the launcher and browsing profiles alone never writes a player's files.
        if (Current.Profile == null && profiles.Name != PlayerProfiles.Default)
            Current = Current with { Profile = profiles.Name };
        return profiles;
    }

    private Library SupportedSelection(Library value) => IsMac && value.Selected != Game.Halo3
        ? value with { Selected = Game.Halo3 } : value;

    public void Save(Library value)
    {
        value = SupportedSelection(value);
        if (NeedsLibraryRecovery) throw new InvalidOperationException("Recover your library before making changes.");
        string json = JsonSerializer.Serialize(value, Json);
        if (Encoding.UTF8.GetByteCount(json) > 256 * 1024) throw new InvalidDataException("The library record is too large.");
        AtomicText(LibraryFile, json);
        Current = value;
        UpdateRecoveryCopy(json);
    }

    internal void EnsureRecoveryCopy()
    {
        if (!NeedsLibraryRecovery && File.Exists(LibraryFile) && !File.Exists(LastLibrary))
            UpdateRecoveryCopy(JsonSerializer.Serialize(Current, Json));
    }

    private void UpdateRecoveryCopy(string json)
    {
        // A failed mirror must not roll back a committed game installation.
        try { AtomicText(LastLibrary, json); MirrorWarning = null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { MirrorWarning = "The library recovery copy could not be updated. Check free space and folder permissions."; }
    }

    public void Change(Title t, Func<Slot, Slot> update) => Save(Current.With(t, update(Current[t])));

    public static void AtomicText(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(text));
                stream.Flush(true);
            }
            File.Move(temp, file, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public GamePaths Paths(Title t, Installation? install = null)
    {
        if (install?.LinkedPaths is { } linked) return linked;
        var data = Path.Combine(State, "data", t.Key);
        bool h3 = t == Title.Halo3;
        if (IsMac && h3)
        {
            data = MacGame.Data(UserData);
            return new(data, Path.Combine(data, t.Ini), Path.Combine(data, "profiles"), Path.Combine(data, "dlc"));
        }
        if (install is not { Managed: false })
            return new(data, Path.Combine(data, t.Ini), h3 ? Path.Combine(data, "profiles") :
                ManagedOdstProfiles, Path.Combine(data, "launcher-dlc"));
        string here = install.Directory;
        bool windows = OperatingSystem.IsWindows();
        bool portable = File.Exists(Path.Combine(here, "portable.txt")) ||
            (!h3 && File.Exists(Path.Combine(here, t.Ini)));
        if (!windows && install.Entry.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)) portable = false;
        string prefix = h3 ? "HALO3_" : "ODST_";
        data = Xdg(prefix + "DATA", portable ? Path.Combine(here, h3 ? "data" : "userdata") : Path.Combine(UserData, t.UnixName));
        var config = portable ? Path.Combine(h3 ? data : here, t.Ini) :
            Path.Combine(isolated ? Path.Combine(State, "config") : windows ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : Xdg("XDG_CONFIG_HOME", Path.Combine(Home, ".config")), t.UnixName, t.Ini);
        string profiles = !h3 && !portable && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ODST_DATA"))
            ? SharedProfiles : Path.Combine(data, "profiles");
        return new(data, Xdg(prefix + "CONFIG", config), h3 ? profiles : Xdg("ODST_PROFILES", profiles),
            Xdg(prefix + "DLC", Path.Combine(data, "dlc")));
    }

    // Search only known library locations. Never guess between multiple disc dumps.
    internal string? ResolveDisc(Title t)
    {
        var slot = Current[t];
        var game = slot.Install;
        if (game != null && Paths(t, game).SavedDisc(t, game) is { } saved) return saved;
        if (GamePaths.FindDisc(t, slot.LastDisc) is { } last) return last;
        if (IsMac) return null;
        var candidates = new List<string?> { slot.Previous?.Disc, Path.Combine(UserData, t.UnixName, "disc"),
            Path.Combine(Current.Root, "data", t.Key, "disc") };
        var content = Path.Combine(Current.Root, "content", t.Key);
        try
        {
            if (t == Title.Halo3)
                candidates.AddRange(PreviousHaloData().Select(root => Path.Combine(root, "disc")));
            if (Directory.Exists(content))
            {
                var dumps = Directory.EnumerateDirectories(content, "hr-*").Take(65).ToArray();
                if (dumps.Length > 64) return null;
                candidates.AddRange(dumps);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        var matches = candidates.Select(dir => GamePaths.FindDisc(t, dir)).OfType<string>()
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    internal Slot LinkedSlot(Title title, Slot slot, Installation game)
    {
        var paths = Paths(title, game);
        string? channel = null;
        try { channel = GamePaths.Preference(paths.Data, "channel"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        bool beta = channel switch
        {
            "beta" => true, "release" => false, _ => slot.Beta || Tag.Parse(game.Version) is { Beta: >= 0 }
        };
        return slot with { Install = game with { LinkedPaths = paths }, Beta = beta };
    }

    public Installation Link(Title t, string path, bool fromStandalone = false)
    {
        Platform.Require(t);
        if (IsMac) return MacGame.Link(this, path);
        var entry = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(entry)!;
        var file = Path.GetFileName(entry);
        bool win = OperatingSystem.IsWindows();
        bool appImage = !win && file.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) &&
            (file.StartsWith("Halo3", StringComparison.OrdinalIgnoreCase)
                ? file.StartsWith("Halo3ODST", StringComparison.OrdinalIgnoreCase) == (t == Title.Odst)
                : fromStandalone && IsAppImage(entry));
        var binary = win ? Path.Combine(dir, "bin", t.UnixName + ".exe")
            : Path.Combine(dir, "usr", "bin", t.UnixName + "-launcher");
        if (!File.Exists(entry) || (!appImage && (!file.Equals(t.EntryName(win), win
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || !File.Exists(binary))))
            throw new InvalidDataException($"Choose the {t.Name} launcher at the top of the installation folder.");
        if (!win && (File.GetUnixFileMode(entry) & UnixFileMode.UserExecute) == 0)
            throw new IOException("The chosen launcher needs permission to run.");
        var versionFile = win ? Path.Combine(dir, "VERSION") : Path.Combine(dir, "usr", "share", t.UnixName, "VERSION");
        string? version = !appImage && File.Exists(versionFile) && new FileInfo(versionFile).Length < 128
            ? File.ReadAllText(versionFile).Trim() : null;
        var link = new Installation(entry, string.IsNullOrEmpty(version) ? "Linked" : version, false);
        var paths = Paths(t, link);
        string? disc = paths.SavedDisc(t, link);
        return link with { Disc = disc, NeedsSetup = t == Title.Odst && disc != null &&
            !File.Exists(Path.Combine(paths.Data, "setup.ready")) };
    }

    private static bool IsAppImage(string path)
    {
        using var input = File.OpenRead(path);
        Span<byte> header = stackalloc byte[11];
        return input.Read(header) == header.Length && header[..4].SequenceEqual("\u007fELF"u8)
            && header[8..].SequenceEqual("AI\u0002"u8);
    }

    // Only installer locations identify the standalone Windows shortcuts.
    // A portable copy next to the launcher is also playable, but isn't ours to migrate.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static IEnumerable<string> WindowsInstallations(Title t)
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\";
        if (Registry.GetValue(key + t.Slug + "PCPort", "InstallLocation", null) is string dir && Path.IsPathFullyQualified(dir))
            yield return Path.Combine(dir, t.EntryName(true));
        yield return Path.Combine(Local, "Programs", t.WindowsInstallName, t.EntryName(true));
    }

    public IEnumerable<string> Candidates(Title t)
    {
        if (IsMac)
        {
            if (!Platform.Supports(t)) yield break;
            string arch = Platform == Target.MacArm64 ? "ARM64" : "Intel";
            foreach (var folder in new[] { Path.Combine(Home, "Applications"), "/Applications" })
                foreach (var name in new[] { MacGame.Name, $"Halo 3 {arch}.app", "Halo3.app", "Halo 3 Intel.app" }.Distinct())
                    yield return MacGame.Entry(Path.Combine(folder, name));
            yield break;
        }
        if (OperatingSystem.IsWindows())
        {
            foreach (string entry in WindowsInstallations(t)) yield return entry;
        }
        else
        {
            yield return Path.Combine(Local, t.UnixName, t.Slug + ".AppImage");
            yield return Path.Combine(Home, "Applications", t.Slug + "-x86_64.AppImage");
        }
        yield return Path.Combine(AppContext.BaseDirectory, t.EntryName(OperatingSystem.IsWindows()));
    }
}
