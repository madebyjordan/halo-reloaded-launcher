namespace HaloReloaded;

// The picker represents people, not individual paths, game IDs or backup versions.
internal sealed record RepairAccount(string Name, ProfileCopy[] Copies, ProfileBackup[] Backups, bool Remembered)
{
    public bool HasProgress(Title title) => Copies.Any(c => c.Title == title && c.HasProgress) ||
        Backups.Any(b => b.Header.Files.Any(f => f.Game == title.Id));
    public DateTimeOffset? LastActive => Copies.Select(c => c.Activity)
        .Concat(Backups.SelectMany(b => b.Header.Games.Select(g => g.Played ?? (DateTimeOffset?)b.Header.Created))).Max();
}

internal sealed partial class ProfileRecovery
{
    private static bool GameFolder(string name) => name.Contains("halo", StringComparison.OrdinalIgnoreCase)
        || name.Contains("odst", StringComparison.OrdinalIgnoreCase);

    private static bool PortableFolder(string folder) => GameFolder(Path.GetFileName(folder)) ||
        File.Exists(Path.Combine(folder, "portable.txt")) || Directory.Exists(Path.Combine(folder, "data", "profiles")) ||
        Directory.Exists(Path.Combine(folder, "userdata", "profiles")) || File.Exists(Path.Combine(folder, "profiles", "catalog.txt"));

    private static bool LocalFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\") || path.StartsWith("//")) return false;
        try
        {
            if (!Directory.Exists(path)) return false;
            ProfileFiles.CheckPath(path);
            return true;
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e)) { return false; }
    }

    private static string[] ChildFolders(string parent, CancellationToken token)
    {
        if (!LocalFolder(parent)) return [];
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip =
                FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden };
            var folders = new List<string>();
            foreach (string folder in Directory.EnumerateDirectories(parent, "*", options).Take(512))
            {
                token.ThrowIfCancellationRequested();
                folders.Add(folder);
            }
            return folders.ToArray();
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e)) { return []; }
    }

    // Bounded discovery on demand. Check app-owned locations and the top levels
    // of common install folders, without walking a whole disk or following links.
    private IEnumerable<string> InstallFolders(CancellationToken token)
    {
        string home = Store.Isolated ? Store.State : LibraryStore.Home;
        var roots = new HashSet<string>(ProfileFiles.Paths)
        {
            State.Root, Store.UserData, Path.Combine(Store.UserData, "Programs"),
            Path.Combine(home, "Desktop"), Path.Combine(home, "Downloads"), Path.Combine(home, "Games"),
            Path.Combine(home, "Documents"), Path.Combine(home, "Documents", "My Games"),
            Path.Combine(home, "Saved Games"), Path.Combine(home, "Applications")
        };
        if (!Store.Isolated)
        {
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            if (OperatingSystem.IsWindows())
            {
                roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
                roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
                roots.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
                foreach (var drive in DriveInfo.GetDrives())
                    if (drive.DriveType is DriveType.Fixed or DriveType.Removable)
                    {
                        roots.Add(drive.Name);
                        roots.Add(Path.Combine(drive.Name, "Games"));
                    }
            }
            else if (Store.IsMac)
            {
                roots.Add("/Applications");
                foreach (string drive in ChildFolders("/Volumes", token))
                    if (LocalFolder(drive)) roots.Add(Path.Combine(drive, "Games"));
            }
            else
            {
                roots.Add(Path.Combine(home, ".local", "share"));
                roots.Add(Path.Combine(home, ".var", "app"));
                roots.Add("/opt");
                foreach (string mount in new[] { "/mnt", "/media/" + Environment.UserName, "/run/media/" + Environment.UserName })
                    foreach (string drive in ChildFolders(mount, token))
                    {
                        roots.Add(drive);
                        roots.Add(Path.Combine(drive, "Games"));
                    }
            }
            foreach (var t in Store.Titles)
                foreach (var file in Store.Candidates(t))
                    if (File.Exists(file) && Path.GetDirectoryName(file) is { } dir) yield return dir;
        }
        foreach (var t in Store.Titles)
        {
            if (State[t].Install is { } current) yield return current.Directory;
            if (State[t].Previous is { } previous) yield return previous.Directory;
        }
        foreach (var folder in ChildFolders(home, token))
            if (GameFolder(Path.GetFileName(folder))) yield return folder;
        foreach (string root in roots)
        {
            token.ThrowIfCancellationRequested();
            if (!LocalFolder(root)) continue;
            yield return root;
            foreach (string child in ChildFolders(root, token))
            {
                var name = Path.GetFileName(child);
                bool game = GameFolder(name);
                if (PortableFolder(child)) yield return child;
                if (game || name.ToLowerInvariant() is "apps" or "games" or "backups" or "my games")
                    foreach (string nested in ChildFolders(child, token))
                        if (game || PortableFolder(nested)) yield return nested;
            }
        }
    }

    private IEnumerable<(Title Title, GamePaths Paths)> SearchLocations(CancellationToken token)
    {
        foreach (var t in Store.Titles)
        {
            foreach (var (_, paths) in Locations(t, null)) yield return (t, paths);
            if (State[t].Previous is { } old) yield return (t, Store.Paths(t, old));
            if (!Store.Isolated)
            {
                string prefix = t == Title.Halo3 ? "HALO3_" : "ODST_";
                if (Environment.GetEnvironmentVariable(prefix + "DATA") is { } data && LocalFolder(data))
                    yield return (t, Store.Paths(t) with { Data = data, Profiles = Path.Combine(data, "profiles") });
            }
        }
        var visited = new HashSet<string>(ProfileFiles.Paths);
        foreach (string dir in InstallFolders(token))
        {
            token.ThrowIfCancellationRequested();
            if (!visited.Add(dir) || !LocalFolder(dir)) continue;
            string leaf = Path.GetFileName(dir);
            bool odst = leaf.Contains("odst", StringComparison.OrdinalIgnoreCase) || leaf.Equals("userdata", StringComparison.OrdinalIgnoreCase);
            if (!Store.IsMac && leaf.Equals("halo-profiles", StringComparison.OrdinalIgnoreCase))
                yield return (Title.Odst, Store.Paths(Title.Odst) with { Data = dir, Profiles = dir });
            foreach (var t in Store.Titles)
            {
                string data = Path.Combine(dir, t == Title.Halo3 ? "data" : "userdata");
                foreach (var path in new[] { data, Path.Combine(dir, "data", t.Key), Path.Combine(dir, "data", t.UnixName),
                    Path.Combine(dir, "data", "share", t.UnixName), dir }.Distinct(ProfileFiles.Paths))
                {
                    if (path == dir && (t == Title.Odst) != odst) continue;
                    string profiles = Path.Combine(path, "profiles");
                    if (Directory.Exists(profiles) || Directory.Exists(Path.Combine(path, "content")))
                        yield return (t, Store.Paths(t) with { Data = path, Profiles = profiles });
                }
            }
        }
    }

    private IEnumerable<(Title Title, GamePaths Paths)> SelectedLocations(string folder, CancellationToken token)
    {
        foreach (string path in ChildFolders(folder, token).Where(PortableFolder).Prepend(folder))
            foreach (var t in Store.Titles)
            {
                token.ThrowIfCancellationRequested();
                foreach (var (profiles, data, _) in FolderRoots(t, path))
                    yield return (t, Store.Paths(t) with { Profiles = profiles, Data = data });
            }
    }

    private IEnumerable<ProfileBackup> SearchBackups(CancellationToken token, string? selectedFolder)
    {
        string home = Store.Isolated ? Store.State : LibraryStore.Home;
        var folders = new HashSet<string>(ProfileFiles.Paths)
        {
            Backups, Path.Combine(home, "Desktop"), Path.Combine(home, "Documents"), Path.Combine(home, "Downloads"),
            Path.Combine(home, "Documents", "Halo Reloaded"), Path.Combine(home, "Saved Games", "Halo Reloaded")
        };
        if (!Store.Isolated)
        {
            folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        }
        if (selectedFolder != null) folders = new(ProfileFiles.Paths) { selectedFolder };
        foreach (string folder in folders)
        {
            token.ThrowIfCancellationRequested();
            if (!LocalFolder(folder)) continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder, "*.haloprofile", new EnumerationOptions
                {
                    IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
                }).ToArray();
            }
            catch (Exception e) when (ProfileFiles.FileProblem(e)) { continue; }
            foreach (string file in files)
            {
                token.ThrowIfCancellationRequested();
                ProfileBackup preview;
                try { preview = ProfileArchive.Read(file, false, token); }
                catch (Exception e) when (ProfileFiles.FileProblem(e)) { continue; }
                yield return preview;
            }
        }
    }

    internal RepairAccount[] SearchAccounts(CancellationToken token, string? selectedFolder = null)
    {
        token.ThrowIfCancellationRequested();
        var players = PlayerProfiles.Discover(Store);
        var remembered = players.Names.Where(n => selectedFolder == null && n != PlayerProfiles.Default)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { players.Name };
        names.UnionWith(players.Names);
        var archives = SearchBackups(token, selectedFolder)
            .Where(b => b.Header.Games.Any(g => Store.Platform.Supports(Title.For(g.Game)))).OrderByDescending(b => b.Header.Created).ToArray();
        names.UnionWith(archives.Select(b => b.Header.Name));
        var locations = new List<(Title Title, GamePaths Paths, PlayerProfiles.Catalog Catalog)>();
        var roots = new HashSet<string>(ProfileFiles.Paths);
        var scan = selectedFolder == null ? SearchLocations(token) : SelectedLocations(selectedFolder, token);
        foreach (var (title, paths) in scan)
        {
            token.ThrowIfCancellationRequested();
            if (!roots.Add(title.Key + "\0" + paths.Data + "\0" + paths.Profiles) ||
                !LocalFolder(paths.Profiles) && !LocalFolder(paths.Data)) continue;
            var catalog = new PlayerProfiles.Catalog(paths.Profiles).Read(recover: true);
            names.UnionWith(catalog.Names);
            try
            {
                string file = Path.Combine(paths.Data, "launcher.ini");
                if (File.Exists(file))
                {
                    ProfileFiles.CheckPath(file);
                    var preference = GamePaths.Preference(paths.Data, "profile")?.Trim();
                    if (PlayerProfiles.ValidName(preference) && preference != PlayerProfiles.Default)
                    {
                        names.Add(preference!);
                        remembered.Add(preference!);
                    }
                }
            }
            catch (Exception e) when (ProfileFiles.FileProblem(e)) { /* Try the public catalog and the other roots. */ }
            locations.Add((title, paths, catalog));
        }

        var accounts = new List<RepairAccount>();
        foreach (string name in names)
        {
            token.ThrowIfCancellationRequested();
            var copies = new List<ProfileCopy>();
            foreach (var (title, paths, catalog) in locations)
            {
                token.ThrowIfCancellationRequested();
                var history = State.Players.FirstOrDefault(x => x.Game == title.Id && Same(x.Profiles, paths.Profiles)
                    && Same(x.Data, paths.Data) && name.Equals(x.Name, StringComparison.OrdinalIgnoreCase));
                foreach (var id in catalog.Ids(name).Append(history?.Id).Append(PlayerProfiles.LocalId(name)).OfType<string>().Distinct())
                {
                    var player = new GameProfile(name, id, paths);
                    if (history == null && catalog.Find(name) != id && !Directory.Exists(ProfileFiles.ProgressRoot(title, player)) &&
                        !Directory.Exists(ProfileFiles.ContentRoot(title, player))) continue;
                    var copy = ProfileCopy.Inspect(title, player, "Local profile", history, false);
                    if (copy.Identity.Occupied || copy.AccessError != null ||
                        !(copy.Identity.Present || copy.HasProgress || copy.Damage != null)) continue;
                    if (copy.HasProgress && copies.Any(c => c.Title == title && c.Files.Select(f => f.Source)
                        .SequenceEqual(copy.Files.Select(f => f.Source), ProfileFiles.Paths))) continue;
                    copies.Add(copy);
                }
            }
            var backups = archives.Where(b => b.Header.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (name == PlayerProfiles.Default && !copies.Any(c => c.HasProgress || c.Damage != null) &&
                !backups.Any(b => b.Header.Files.Length > 0)) continue;
            if (copies.Count > 0 || backups.Length > 0 || remembered.Contains(name))
                accounts.Add(new(name, copies.ToArray(), backups, remembered.Contains(name)));
        }
        return accounts.OrderByDescending(a => a.Name == players.Name && a.Name != PlayerProfiles.Default)
            .ThenByDescending(a => a.LastActive).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
