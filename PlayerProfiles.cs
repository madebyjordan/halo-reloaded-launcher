using System.Globalization;
using System.Text.RegularExpressions;

namespace HaloReloaded;

// The shared online account is selected by gamertag. Achievements and saves still
// belong to a particular game's local profile. Only read public profile metadata.
internal sealed record GameProfile(string Name, string Xuid, GamePaths Paths);

internal sealed record PlayerProfiles(string Name, string[] Names, GameProfile Halo3, GameProfile Odst)
{
    public const string Default = "Player 1";
    private const string DefaultId = "E000000000000001";
    private static readonly StringComparer Tags = StringComparer.OrdinalIgnoreCase;
    public GameProfile this[Title t] => t == Title.Halo3 ? Halo3 : Odst;
    private static bool Named(string? tag) => ValidName(tag) && !Tags.Equals(tag, Default);

    public static bool ValidName(string? tag) => tag is { Length: > 0 and <= 15 } &&
        Regex.IsMatch(tag, @"\A[A-Za-z][A-Za-z0-9]*(?: [A-Za-z0-9]+)*\z");

    public static Library Migrate(Library library)
    {
        // Version 1.0.0 kept one selection on each slot. Prefer a real name over
        // the placeholder and retain both choices, including names absent from disk.
        var selected = Title.For(library.Selected);
        string?[] old = [library[selected].LegacyProfile, library[selected.Other].LegacyProfile];
        string? name = ValidName(library.Profile) ? library.Profile : old.FirstOrDefault(Named);
        return library with
        {
            Profile = name,
            KnownProfiles = (library.KnownProfiles ?? []).Concat(old).Where(Named).Select(n => n!).Distinct(Tags).ToArray(),
            Halo3 = library.Halo3 with { LegacyProfile = null },
            Odst = library.Odst with { LegacyProfile = null }
        };
    }

    public string Canonical(string tag) => Names.FirstOrDefault(n => Tags.Equals(n, tag)) ?? tag;

    internal static string LocalId(string tag)
    {
        if (Tags.Equals(tag, Default)) return DefaultId;
        ulong hash = 0xcbf29ce484222325;
        foreach (char c in tag) hash = unchecked((hash ^ c) * 0x100000001b3);
        return (0xe000000000000002 | (hash & 0x0000ffffffffffff)).ToString("X16", CultureInfo.InvariantCulture);
    }

    internal sealed class Catalog(string root)
    {
        private readonly Dictionary<string, string> records = new(Tags);
        private readonly HashSet<string> ids = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> candidates = new(Tags);
        private readonly Dictionary<string, string> identities = new(Tags);
        public IEnumerable<string> Names => records.Keys;
        public string? Find(string tag) => records.GetValueOrDefault(tag);
        internal string? NativeId(string tag) => identities.GetValueOrDefault(tag);
        internal IEnumerable<string> Ids(string tag) => candidates.TryGetValue(tag, out var entries) ? entries : [];
        internal bool HasSlot(string tag) => records.Count < 12 || records.Keys.Take(12).Contains(tag, Tags);

        private void Add(string name, string id, bool identity = false)
        {
            if (!Named(name) || !ValidId(id)) return;
            id = id.ToUpperInvariant();
            if (!candidates.TryGetValue(name, out var entries)) candidates.Add(name, entries = []);
            if (!entries.Contains(id) && entries.Count < 12) entries.Add(id);
            if (records.ContainsKey(name) || !ids.Add(id)) return;
            records.Add(name, id);
            if (identity) identities.Add(name, id);
        }

        private static bool ValidId(string id) => id.Length == 16 && id != "0000000000000000" &&
            id.All(char.IsAsciiHexDigit);

        public Catalog Read(bool recover = false)
        {
            // ODST's profile.txt is authoritative. catalog.txt is its compatibility
            // mirror and Halo 3's main catalog. A partially written mirror can lag.
            try
            {
                if (!Directory.Exists(root)) return this;
                ProfileFiles.CheckPath(root);
                foreach (var folder in new DirectoryInfo(root).EnumerateDirectories()
                    .Where(d => ValidId(d.Name) && !d.Attributes.HasFlag(FileAttributes.ReparsePoint)).Take(512).OrderBy(d => d.Name, Tags))
                {
                    var lines = ReadLines(Path.Combine(folder.FullName, "profile.txt"), 128);
                    if (lines is ["H3PROFILE 1", var xuid, var name] && xuid.StartsWith("xuid ", StringComparison.Ordinal)
                        && Tags.Equals(xuid[5..], folder.Name) && name.StartsWith("gamertag ", StringComparison.Ordinal))
                        Add(name[9..], folder.Name, true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var catalog = ReadLines(Path.Combine(root, "catalog.txt"), 65536);
            if (catalog.Length > 0 && catalog[0] == "H3PROFILES 1")
                foreach (var line in catalog.Skip(1))
                    if (line.Length >= 18 && line[16] == ' ') Add(line[17..], line[..16]);
            if (recover)
            {
                // Only the explicit account search can salvage a broken catalog.
                // Require the matching local ID folder for every recovered row.
                foreach (var line in catalog.Concat(ReadLines(Path.Combine(root, "catalog.txt.corrupt"), 65536)))
                {
                    if (line.Length < 18 || line[16] != ' ' || !ValidId(line[..16]) || !Named(line[17..])) continue;
                    string id = line[..16].ToUpperInvariant();
                    if (Directory.Exists(Path.Combine(root, id))) Add(line[17..], id);
                }
            }
            return this;
        }

        private static string[] ReadLines(string file, int limit)
        {
            try
            {
                if (File.Exists(file) && new FileInfo(file).Length <= limit)
                {
                    ProfileFiles.CheckPath(file);
                    return File.ReadAllLines(file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return [];
        }
    }

    private static string? Preference(string data)
    {
        try
        {
            return GamePaths.Preference(data, "profile")?.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static PlayerProfiles Discover(LibraryStore store, Library? pending = null)
    {
        var library = pending ?? store.Current;
        var h3 = store.Paths(Title.Halo3, library.Halo3.Install);
        var odst = store.Paths(Title.Odst, library.Odst.Install);
        var legacyOdst = Path.Combine(store.State, "data", Title.Odst.Key, "profiles");
        var installedH3 = Path.Combine(store.UserData, Title.Halo3.UnixName);
        var installedOdst = Path.Combine(store.UserData, Title.Odst.UnixName);
        var catalogs = new Dictionary<string, Catalog>(OperatingSystem.IsWindows() ? Tags : StringComparer.Ordinal);
        Catalog Load(string root)
        {
            if (!catalogs.TryGetValue(root, out var data)) catalogs.Add(root, data = new Catalog(root).Read());
            return data;
        }
        Load(h3.Profiles);
        if (!store.IsMac)
        {
            Load(odst.Profiles);
            Load(store.SharedProfiles);
            Load(legacyOdst);
            Load(Path.Combine(installedOdst, "profiles"));
        }
        Load(Path.Combine(installedH3, "profiles"));
        Load(store.Paths(Title.Halo3).Profiles);
        foreach (var path in store.PreviousHaloData()) Load(Path.Combine(path, "profiles"));

        // Switching the highlighted title must never change the selected account.
        string?[] prefs = store.IsMac ? [Preference(h3.Data), Preference(installedH3)] :
            [Preference(h3.Data), Preference(odst.Data), Preference(installedH3), Preference(installedOdst)];
        var names = catalogs.Values.SelectMany(c => c.Names).Concat(library.KnownProfiles).Concat(library.Players.Select(x => x.Name))
            .Concat(prefs).Append(library.Profile).Where(Named).Select(s => s!).Distinct(Tags).Order(Tags).ToArray();
        // Old standalone installs can disagree. Never persist whichever one we happened to scan first.
        var preferences = prefs.Where(Named).Distinct(Tags).ToArray();
        var wanted = library.Profile ?? library.Players.FirstOrDefault(p => p.Played != null)?.Name ??
            (preferences.Length == 1 ? preferences[0] : names.Length == 1 ? names[0] : Default);
        // The native offline ID hashes the exact spelling. Keep the last verified
        // spelling even if a stale catalog changes its capitalization.
        var name = library.Players.FirstOrDefault(p => Tags.Equals(p.Name, wanted))?.Name ??
            names.FirstOrDefault(n => Tags.Equals(n, wanted)) ?? Default;
        GameProfile For(Title title, GamePaths paths)
        {
            // Halo 3 hashes the exact launch name, even if a copied catalog names
            // another ID. ODST resolves profile.txt first, in ascending ID order.
            if (title == Title.Halo3 || name == Default) return new(name, LocalId(name), paths);
            var catalog = Load(paths.Profiles);
            string? remembered = library.Players.FirstOrDefault(x => x.Game == title.Id &&
                Tags.Equals(x.Name, name) && ProfileFiles.Paths.Equals(x.Profiles, paths.Profiles))?.Id;
            return new(name, catalog.NativeId(name) ?? remembered ?? catalog.Find(name) ?? LocalId(name), paths);
        }
        if (store.IsMac)
            return new(name, [.. names, Default], For(Title.Halo3, h3), new(name, LocalId(name), odst));
        var odstProfile = For(Title.Odst, odst);
        if (library.Odst.Install is not { Managed: false } && library.Odst.Install?.LinkedPaths == null &&
            store.OdstProfilesOverride == null)
        {
            // Older managed copies scoped ODST profiles under their own data directory.
            // Keep playing an existing local save in place. Other profiles use the standard
            // shared root, even when the old folder contains a different player's progress.
            var legacy = For(Title.Odst, odst with { Profiles = legacyOdst });
            var last = library.Last(Title.Odst, name);
            bool preferShared = last is { HadProgress: true } && ProfileFiles.Paths.Equals(last.Profiles, odst.Profiles);
            if ((!preferShared && HasProgress(legacy)) || (Load(legacyOdst).Find(name) != null &&
                Load(odst.Profiles).Find(name) == null && !HasProgress(odstProfile)))
                odstProfile = legacy;
        }
        return new(name, [.. names, Default], For(Title.Halo3, h3), odstProfile);
    }

    private static bool HasProgress(GameProfile player)
    {
        string path = Path.Combine(player.Paths.Profiles, player.Xuid, Title.Odst.TitleId);
        try { return Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
