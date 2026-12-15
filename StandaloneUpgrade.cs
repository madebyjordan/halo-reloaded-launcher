namespace HaloReloaded;

// This path is entered only after a player accepts the offer in a standalone launcher.
// Link in place, including the source launcher's resolved folders. Moving a portable
// profile or replacing a managed slot would change which saves the game opens.
internal static class StandaloneUpgrade
{
    public static int Run(string[] args)
    {
        if (!DesktopIntegration.Available || args is not ["--upgrade-from", var key, var entry]
            || Title.All.SingleOrDefault(t => t.Key == key) is not { } title || !Path.IsPathFullyQualified(entry))
            return 2;

        var app = DesktopIntegration.Current;
        using (LibraryStore.Acquire(LibraryStore.DefaultHome))
        {
            var store = new LibraryStore();
            if (store.NeedsLibraryRecovery) throw new IOException("Open Halo Reloaded to recover your library first.");
            if (ProfileTransaction.Interrupted(store)) throw new IOException("Open Halo Reloaded to finish profile recovery.");
            foreach (var game in Title.All) InstallTransaction.Recover(store, game);
            var imported = Prepare(store, title, entry, store.Candidates(title.Other));
            if (!app.Exists || app.InstalledVersion < LauncherRelease.Current)
                DesktopIntegration.Install(LauncherUpdates.CheckPackage);
            else
                app.RepairDesktop();
            store.Save(imported);
        }
        LauncherUpdates.Start(app.Target, "--upgraded");
        return 0;
    }

    internal static Library Prepare(LibraryStore store, Title source, string entry, IEnumerable<string> candidates)
    {
        if (!Path.IsPathFullyQualified(entry)) throw new InvalidDataException("The game launcher path must be absolute.");
        var origin = store.Link(source, entry, fromStandalone: true);
        var library = store.Current with { Selected = source.Id };
        // The launcher itself is installed per user. Keep later games and disc
        // extractions beside a portable source on the first explicit upgrade.
        // Never redirect an existing library, even an empty one with a custom root.
        if (!File.Exists(store.LibraryFile) && !File.Exists(store.LastLibrary) &&
            File.Exists(Path.Combine(origin.Directory, "portable.txt")) &&
            !origin.Entry.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
            library = library with { Root = Path.Combine(origin.Directory, "Halo Reloaded") };

        void Import(Title title, Installation game)
        {
            var slot = library[title];
            if (slot.Install != null) return;
            library = library.With(title, store.LinkedSlot(title, slot, game) with { Previous = null });
        }

        Import(source, origin);
        var other = source.Other;
        if (library[other].Install == null)
        {
            // Multiple copies must remain a choice, even if one is registered and another is portable.
            Installation? match = null;
            var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var path in candidates.Concat(Nearby(origin.Directory, other)))
            {
                if (!Path.IsPathFullyQualified(path) || !File.Exists(path) || !seen.Add(Path.GetFullPath(path))) continue;
                try
                {
                    var candidate = store.Link(other, path);
                    if (match != null) { match = null; break; }
                    match = candidate;
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { }
            }
            if (match != null) Import(other, match);
        }

        // Discover both games together before picking an account. Never seed a new
        // ODST "Player 1" over a named Halo 3 profile, or overwrite an explicit choice.
        var profiles = PlayerProfiles.Discover(store, library);
        return library with
        {
            Profile = library.Profile ?? (profiles.Name != PlayerProfiles.Default ? profiles.Name : null),
            KnownProfiles = profiles.Names.Where(n => n != PlayerProfiles.Default).ToArray()
        };
    }

    private static IEnumerable<string> Nearby(string directory, Title title)
    {
        bool win = OperatingSystem.IsWindows();
        if (!win)
        {
            yield return Path.Combine(directory, title.Slug + ".AppImage");
            yield return Path.Combine(directory, title.Slug + "-x86_64.AppImage");
        }
        if (Path.GetDirectoryName(directory) is not { } parent) yield break;
        foreach (var name in new[] { title.Slug, title.UnixName, title == Title.Halo3 ? "Halo 3" : "Halo 3 ODST" })
            yield return Path.Combine(parent, name, title.EntryName(win));
    }
}
