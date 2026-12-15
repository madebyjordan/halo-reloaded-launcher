using System.Runtime.Versioning;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    [SupportedOSPlatform("windows")]
    private static void WindowsShortcuts()
    {
        using var temp = new Temporary();
        string folder = temp.Folder("Redirected Desktop");
        string menu = Path.Combine(temp.Folder("Start Menu"), "Halo Reloaded.lnk");
        string desktop = Path.Combine(folder, "Halo Reloaded.lnk");
        string halo = Path.Combine(folder, "Halo 3.lnk");
        string odst = Path.Combine(folder, "Halo 3 ODST.lnk");
        string dev = Path.Combine(folder, "Halo 3 (playtest).lnk");
        string source = Path.Combine(temp.Root, "HaloReloaded-Setup.exe");
        File.WriteAllText(source, "release");
        string Entry(Title t) => Path.Combine(temp.Folder("Original games", t.Slug), t.EntryName(true));
        foreach (var title in Title.All) File.WriteAllText(Entry(title), "game");
        var app = new DesktopIntegration(temp.Folder("Installed launcher"), menu, true,
            new WindowsDesktop(folder, t => [Entry(t)]));

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        byte[] Link(string path, string target, string arguments = "")
        {
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = target;
            link.WorkingDirectory = Path.GetDirectoryName(target);
            link.IconLocation = target + ",0";
            link.Arguments = arguments;
            link.Save();
            return File.ReadAllBytes(path);
        }
        bool Matches(string path, byte[] original) => File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(original);
        bool InstalledLink(string path)
        {
            if (!File.Exists(path)) return false;
            dynamic link = shell.CreateShortcut(path);
            return link.TargetPath == app.Target && link.WorkingDirectory == Path.GetDirectoryName(app.Target) &&
                link.IconLocation == app.Target + ",0" && link.Arguments == "";
        }

        byte[] a = Link(halo, Entry(Title.Halo3)), b = Link(odst, Entry(Title.Odst));
        byte[] custom = Link(dev, Entry(Title.Halo3), "--no-update");
        try { app.Deploy(source, _ => throw new IOException("package verification")); }
        catch (IOException) { }
        Check(Matches(halo, a) && Matches(odst, b) && !File.Exists(desktop), "failed verification leaves desktop alone");
        Check(app.Deploy(source) == null && InstalledLink(menu) && InstalledLink(desktop), "install both links to installed copy");
        Check(!File.Exists(halo) && !File.Exists(odst) && Matches(dev, custom), "consolidate only standalone installer links");
        Link(desktop, Path.Combine(temp.Root, "old", "HaloReloaded.exe"));
        Link(halo, Entry(Title.Halo3));
        Check(app.Deploy(source) == null && InstalledLink(desktop), "update fixes stale launcher target and icon");
        Check(!File.Exists(halo), "consolidate a standard shortcut recreated by the game installer");
        File.Delete(desktop);
        Check(app.RepairDesktop() == null && InstalledLink(desktop), "repair on an existing installation");
        Link(desktop, source);
        Check(app.RepairDesktop() == null && InstalledLink(desktop), "replace shortcut to the downloaded setup program");
        app.RemoveFiles();
        Check(!File.Exists(menu) && !File.Exists(desktop) && Matches(halo, a) && Matches(odst, b) && Matches(dev, custom),
            "uninstall restores both original links byte for byte after updates and repair");

        byte[] unrelated = Link(desktop, Path.Combine(temp.Root, "Another.exe"));
        Check(app.Deploy(source) != null && InstalledLink(menu) && Matches(desktop, unrelated) && Matches(halo, a) && Matches(odst, b),
            "desktop name collision keeps existing links without blocking installation");
        File.Delete(desktop);
        byte[] setup = Link(halo, Entry(Title.Halo3), "--setup");
        byte[] portable = Link(odst, Path.Combine(temp.Root, "Portable", "Halo3ODST.exe"));
        Check(app.RepairDesktop() == null && InstalledLink(desktop) && Matches(halo, setup) && Matches(odst, portable),
            "preserve custom arguments and non-installer paths even with the standard names");
        dynamic customized = shell.CreateShortcut(halo);
        customized.Arguments = "";
        customized.IconLocation = source + ",0";
        customized.Save();
        byte[] icon = File.ReadAllBytes(halo);
        Check(app.RepairDesktop() == null && Matches(halo, icon), "leave a custom desktop icon alone");
        File.WriteAllBytes(halo, a);
        Check(app.RepairDesktop() == null && !File.Exists(halo), "migrate a single standalone shortcut on repair");
        byte[] replacement = Link(halo, Path.Combine(temp.Root, "Custom.exe"));
        byte[] modified = Link(desktop, app.Target, "--custom");
        app.RemoveFiles();
        Check(Matches(halo, replacement) && Matches(odst, portable) && Matches(desktop, modified),
            "uninstall leaves new occupants and modified shortcuts in place");
        Check(Matches(Path.Combine(Path.GetDirectoryName(app.Target)!, "Original desktop shortcuts", "Halo 3.lnk"), a),
            "keep the original for manual recovery when the name is taken");
    }
}
