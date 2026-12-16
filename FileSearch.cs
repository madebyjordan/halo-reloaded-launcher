namespace HaloReloaded;

// What a dropped file or chosen folder holds. Players often pick the folder above the right one,
// so look a few levels down. The search never leaves the folder it was given.
internal static class FileSearch
{
    internal sealed record Result(List<(Title Title, string Path)> Games, List<DiscMedia.Found> Discs);
    private const int Levels = 3, Limit = 600;

    public static Result Look(LibraryStore store, IEnumerable<string> paths)
    {
        var result = new Result([], []);
        var queue = new Queue<(string Path, int Level)>(paths.Select(Path.GetFullPath).Distinct(ProfileFiles.Paths).Select(p => (p, 0)));
        for (int seen = 0; seen < Limit && queue.TryDequeue(out var next); seen++)
        {
            var (path, level) = next;
            if (Program(store, path) is { } game)
            {
                result.Games.Add(game);
                continue;
            }
            DiscMedia.Found disc;
            try { disc = DiscMedia.Inspect(path); }
            // Explain a problem with the file the player chose. Pass over anything else on the way.
            catch (Exception e) when (level > 0 && Unreadable(e)) { continue; }
            if (disc.Kind != DiscKind.Unknown)
            {
                result.Discs.Add(disc);
                continue;
            }
            if (level == Levels || !Directory.Exists(path)) continue;
            var options = new EnumerationOptions { IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden };
            try
            {
                foreach (string file in Directory.EnumerateFiles(path, "*.iso", options).Take(32)) queue.Enqueue((file, level + 1));
                foreach (string folder in Directory.EnumerateDirectories(path, "*", options).Take(200)) queue.Enqueue((folder, level + 1));
            }
            catch (Exception e) when (Unreadable(e)) { }
        }
        return result;
    }

    private static bool Unreadable(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException;

    private static (Title, string)? Program(LibraryStore store, string path)
    {
        foreach (var title in store.Titles)
            foreach (string entry in Entries(store, title, path))
                try
                {
                    store.Link(title, entry);
                    return (title, entry);
                }
                catch (Exception e) when (Unreadable(e)) { }
        return null;
    }

    private static IEnumerable<string> Entries(LibraryStore store, Title title, string path)
    {
        if (store.IsMac)
        {
            if (path.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && Directory.Exists(path)) yield return path;
            yield break;
        }
        bool windows = OperatingSystem.IsWindows();
        if (File.Exists(path))
        {
            if (Path.GetFileName(path).Equals(title.EntryName(windows), StringComparison.OrdinalIgnoreCase) ||
                (!windows && path.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))) yield return path;
            yield break;
        }
        string entry = Path.Combine(path, title.EntryName(windows));
        if (File.Exists(entry)) yield return entry;
        if (windows || !Directory.Exists(path)) yield break;
        var options = new EnumerationOptions { IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        foreach (string image in Directory.EnumerateFiles(path, "Halo3*.AppImage", options).Take(16)) yield return image;
    }
}
