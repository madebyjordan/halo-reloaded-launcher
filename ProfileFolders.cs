namespace HaloReloaded;

internal sealed partial class ProfileRecovery
{
    // Recognize a selected data directory, profiles directory, individual ID,
    // or the top level of a portable installation. Never recurse through a drive.
    private static IEnumerable<(string Profiles, string Data, string? Id)> FolderRoots(Title t, string directory)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        ProfileFiles.CheckPath(root);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Reconnect the drive and select its profile folder.");
        string? parent = Path.GetDirectoryName(root);
        if (t == Title.Odst && Path.GetFileName(root).Equals(t.TitleId, StringComparison.OrdinalIgnoreCase) &&
            parent != null && ProfileFiles.ValidId(Path.GetFileName(parent).ToUpperInvariant()))
        {
            root = parent;
            parent = Path.GetDirectoryName(root);
        }
        string? id = null;
        if (parent != null && ProfileFiles.ValidId(Path.GetFileName(root).ToUpperInvariant()))
        {
            id = Path.GetFileName(root).ToUpperInvariant();
            root = parent;
        }
        var data = Path.GetFileName(root).Equals("profiles", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(root) ?? root : root;
        if (id != null || !Directory.Exists(Path.Combine(root, "profiles")))
            yield return (root, data, id);
        if (id != null) yield break;
        foreach (var path in new[] { root, Path.Combine(root, t == Title.Halo3 ? "data" : "userdata") })
        {
            var profiles = Path.Combine(path, "profiles");
            if (Directory.Exists(profiles) || Directory.Exists(Path.Combine(path, "content")))
                yield return (profiles, path, null);
        }
    }

    internal ProfileCopy[] FindFolder(Title title, string folder, PlayerProfiles players, CancellationToken token)
    {
        var copies = new List<ProfileCopy>();
        var seen = new HashSet<string>(ProfileFiles.Paths);
        foreach (var (root, data, restrict) in FolderRoots(title, folder))
        {
            token.ThrowIfCancellationRequested();
            ProfileFiles.CheckPath(root);
            var paths = new GamePaths(data, Path.Combine(data, title.Ini), root, Path.Combine(data, "dlc"));
            var catalog = new PlayerProfiles.Catalog(root).Read();
            var names = catalog.Names.Prepend(players.Name).Concat(players.Names).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names.Take(32))
            {
                foreach (string id in catalog.Ids(name).Append(PlayerProfiles.LocalId(name)).Distinct())
                {
                    token.ThrowIfCancellationRequested();
                    if (restrict != null && id != restrict) continue;
                    var candidate = new GameProfile(name, id, paths);
                    if (!Directory.Exists(ProfileFiles.ProgressRoot(title, candidate)) &&
                        !Directory.Exists(ProfileFiles.ContentRoot(title, candidate))) continue;
                    var copy = ProfileCopy.Inspect(title, candidate, "Selected folder", null, false);
                    if (!copy.Usable || !copy.HasProgress || (!copy.Identity.Present && id != PlayerProfiles.LocalId(name))) continue;
                    if (seen.Add(string.Join("\0", copy.Files.Select(f => f.Source)))) copies.Add(copy);
                }
            }
        }
        return copies.OrderByDescending(c => c.Activity).ToArray();
    }
}
