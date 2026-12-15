using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace HaloReloaded;

[SupportedOSPlatform("windows")]
internal sealed class WindowsDesktop(string folder, Func<Title, IEnumerable<string>> installations)
{
    private const string Launcher = "Halo Reloaded.lnk";
    private static dynamic OpenLink(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("Windows shortcuts are unavailable.");
        dynamic shell = Activator.CreateInstance(type)!;
        return shell.CreateShortcut(path);
    }

    private static string? PlainTarget(string path, bool standalone = false)
    {
        if (!File.Exists(path) || new FileInfo(path).LinkTarget != null) return null;
        try
        {
            dynamic link = OpenLink(path);
            if (!string.IsNullOrEmpty((string?)link.Arguments) || !string.IsNullOrEmpty((string?)link.Hotkey)) return null;
            string target = link.TargetPath;
            if (standalone)
            {
                string icon = link.IconLocation;
                string working = link.WorkingDirectory;
                if (!string.IsNullOrEmpty((string?)link.Description) || link.WindowStyle != 1 ||
                    (icon is not ("" or ",0") && !Same(icon, target + ",0")) ||
                    (working.Length != 0 && !Same(working, Path.GetDirectoryName(target)))) return null;
            }
            return target;
        }
        catch (COMException) { return null; } // An unreadable link does not belong to us.
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static void WriteShortcut(string path, string target, bool replace = true)
    {
        // Editing a link in place retains old arguments, icons and other shell properties.
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $"HaloReloaded-{Guid.NewGuid():N}.lnk");
        try
        {
            dynamic link = OpenLink(temp);
            link.TargetPath = target;
            link.WorkingDirectory = Path.GetDirectoryName(target);
            link.Description = "Halo Reloaded";
            link.IconLocation = target + ",0";
            link.Save();
            File.Move(temp, path, replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string Originals(string target) => Path.Combine(Path.GetDirectoryName(target)!, "Original desktop shortcuts");

    internal void Install(string target)
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
            throw new IOException("Your Windows desktop folder is unavailable.");
        string path = Path.Combine(folder, Launcher);
        bool replace = Path.Exists(path);
        if (replace)
        {
            string? old = PlainTarget(path);
            if (!Same(old, target) && !Same(Path.GetFileName(old), "HaloReloaded-Setup.exe") &&
                !(Same(Path.GetFileName(old), "HaloReloaded.exe") && !File.Exists(old)))
                throw new IOException("Another item named Halo Reloaded is already on your desktop. Rename it before repairing the shortcut.");
        }
        WriteShortcut(path, target, replace);

        // Keep the originals intact, including their icons and working directories.
        // Never retire either game until the replacement is in place.
        string originals = Originals(target);
        foreach (var title in Title.All)
        {
            string name = title.WindowsInstallName + ".lnk";
            string game = Path.Combine(folder, name);
            string saved = Path.Combine(originals, name);
            if (PlainTarget(game, standalone: true) is not { Length: > 0 } entry ||
                !installations(title).Contains(entry, StringComparer.OrdinalIgnoreCase))
                continue;
            Directory.CreateDirectory(originals);
            if (!Path.Exists(saved)) File.Move(game, saved);
            // A standalone installer can recreate its default link during an update.
            // Keep the first backup and only discard a second standard link to the same game.
            else if (Same(PlainTarget(saved, standalone: true), entry)) File.Delete(game);
        }
    }

    internal void Remove(string target)
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) return;
        string originals = Originals(target);
        foreach (var title in Title.All)
        {
            string name = title.WindowsInstallName + ".lnk";
            string saved = Path.Combine(originals, name);
            string game = Path.Combine(folder, name);
            if (!Path.Exists(game) && Same(Path.GetFileName(PlainTarget(saved)), title.EntryName(true)))
                File.Move(saved, game);
        }
        if (Directory.Exists(originals) && !Directory.EnumerateFileSystemEntries(originals).Any()) Directory.Delete(originals);
        RemoveShortcut(Path.Combine(folder, Launcher), target);
    }

    internal static void RemoveShortcut(string path, string target)
    {
        if (Same(PlainTarget(path), target)) File.Delete(path);
    }
}
