namespace HaloReloaded;

// Passive setup search is intentionally much shallower than a folder the player drops.
internal static class DiscDiscovery
{
    private const FileAttributes Skip = FileAttributes.Hidden | FileAttributes.System |
        FileAttributes.ReparsePoint | FileAttributes.Offline;

    internal static IEnumerable<string> Locations(string library, bool requested)
    {
        yield return library;
        yield return AppContext.BaseDirectory;
        if (Environment.ProcessPath is { } exe && Path.GetDirectoryName(exe) is { } path) yield return path;
        // On macOS, checking these folders can prompt for access.
        if (requested || !OperatingSystem.IsMacOS())
        {
            if (LibraryStore.Home.Length > 0) yield return Path.Combine(LibraryStore.Home, "Downloads");
            yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (IOException) { yield break; }
        foreach (var drive in drives)
        {
            if (drive.DriveType is DriveType.CDRom or DriveType.Removable ||
                drive.DriveType == DriveType.Fixed && drive.Name.StartsWith("/Volumes/", StringComparison.Ordinal))
                yield return drive.Name;
        }
    }

    internal static List<DiscMedia.Found> Find(IEnumerable<string> locations, CancellationToken token)
    {
        var matches = new List<DiscMedia.Found>();
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var options = new EnumerationOptions { AttributesToSkip = Skip, MatchCasing = MatchCasing.CaseInsensitive };
        bool Unreadable(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException or OverflowException;

        void Inspect(string candidate)
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(candidate)) return;
            try
            {
                var disc = DiscMedia.Inspect(candidate);
                if (disc.Kind != DiscKind.Unknown && !matches.Any(d => comparer.Equals(d.Path, disc.Path)))
                    matches.Add(disc);
            }
            catch (Exception e) when (Unreadable(e)) { }
        }

        void Search(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return;
                Inspect(path);
                foreach (var iso in Directory.EnumerateFiles(path, "*.iso", options).Take(32)) Inspect(iso);
                foreach (var folder in Directory.EnumerateDirectories(path, "*", options).Take(64)) Inspect(folder);
            }
            catch (Exception e) when (Unreadable(e)) { }
        }

        foreach (string location in locations.Distinct(comparer).Take(24))
        {
            token.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(location) || location.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            if (OperatingSystem.IsWindows() && new DriveInfo(location).DriveType == DriveType.Network) continue;
            Search(Path.TrimEndingDirectorySeparator(location));
            foreach (var name in new[] { "ISOs", "Discs", "Halo 3", "Halo 3 ODST" })
                Search(Path.Combine(location, name));
        }
        return matches;
    }
}
