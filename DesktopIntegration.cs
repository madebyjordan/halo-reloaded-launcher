using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace HaloReloaded;

// A bundled launcher can install itself. Development builds never copy dotnet or register shortcuts.
internal sealed class DesktopIntegration(string applicationDir, string shortcut, bool windows, WindowsDesktop? desktop = null)
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\HaloReloaded";
    private const string MarkerText = "Halo Reloaded launcher 1";
    internal static readonly DesktopIntegration Current = new(Path.Combine(LibraryStore.DefaultRoot, "launcher"),
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Halo Reloaded.lnk")
            : Path.Combine(LibraryStore.Local, "applications", "halo-reloaded.desktop"),
        OperatingSystem.IsWindows(), OperatingSystem.IsWindows()
            ? new WindowsDesktop(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), LibraryStore.WindowsInstallations)
            : null);
    internal string Target => Path.Combine(applicationDir, windows ? "HaloReloaded.exe" : "HaloReloaded");
    internal string Staged => Path.Combine(applicationDir, windows ? "HaloReloaded.next.exe" : "HaloReloaded.next");
    internal string Partial => Staged + ".partial";
    internal string Updating => Path.Combine(applicationDir, ".applying-launcher-update");
    internal string Previous => Target + ".previous";
    internal string VersionFile => Path.Combine(applicationDir, ".launcher-version");
    internal Version InstalledVersion => File.Exists(VersionFile) && new FileInfo(VersionFile).Length < 64
        && Version.TryParse(File.ReadAllText(VersionFile), out var version) ? version : new Version(0, 0, 0);
    private string Marker => Path.Combine(applicationDir, ".halo-reloaded");
    private string Icon => Path.ChangeExtension(Target, ".svg");
    internal bool Exists => File.Exists(Target) && File.Exists(Marker) && new FileInfo(Marker).Length < 128 &&
        File.ReadAllText(Marker) == MarkerText;
    private bool Same(string? path) => string.Equals(path, Target,
        windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    public static bool Installed => Current.Exists;
    public static bool RunningInstalled => Current.Same(Environment.ProcessPath);
    public static bool Available =>
#if BUNDLED
        Environment.ProcessPath != null && !OperatingSystem.IsMacOS();
#else
        false;
#endif

    public static string? Install(Action<string>? verify = null)
    {
        if (!Available) throw new InvalidOperationException("Run the packaged launcher to install shortcuts.");
        var warning = Current.Deploy(Environment.ProcessPath!, verify);
        if (OperatingSystem.IsWindows()) Current.RegisterWindows();
        return warning;
    }

    internal string? Deploy(string source, Action<string>? verify = null)
    {
        bool existing = Exists;
        if (existing && InstalledVersion > LauncherRelease.Current)
            throw new IOException("A newer version of Halo Reloaded is installed. Open it from your applications menu.");
        if (!existing && (File.Exists(Target) || File.Exists(shortcut) || File.Exists(Marker) || File.Exists(Previous)
            || File.Exists(VersionFile) || File.Exists(Staged) || File.Exists(Partial) || File.Exists(Updating)
            || (!windows && File.Exists(Icon))))
            throw new IOException("The launcher destination is already in use. Your existing files were left untouched.");
        Directory.CreateDirectory(applicationDir);
        Directory.CreateDirectory(Path.GetDirectoryName(shortcut)!);
        bool replaced = false, created = false;
        try
        {
            if (!Same(source))
            {
                string temp = Target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(source, temp);
                    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    if (existing) { File.Replace(temp, Target, Previous); replaced = true; }
                    else { File.Move(temp, Target); created = true; }
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            verify?.Invoke(Target);
            LibraryStore.AtomicText(Marker, MarkerText);
            if (windows && OperatingSystem.IsWindows()) WindowsDesktop.WriteShortcut(shortcut, Target);
            else
            {
                using var svg = typeof(DesktopIntegration).Assembly.GetManifestResourceStream("HaloReloaded.svg")!;
                using var reader = new StreamReader(svg);
                LibraryStore.AtomicText(Icon, reader.ReadToEnd());
                LibraryStore.AtomicText(shortcut, DesktopFile(Target));
            }
            LibraryStore.AtomicText(VersionFile, LauncherRelease.Current.ToString());
        }
        catch
        {
            if (replaced) File.Move(Previous, Target, true);
            if (created)
            {
                File.Delete(Target);
                File.Delete(Marker);
                File.Delete(shortcut);
                if (!windows) File.Delete(Icon);
            }
            throw;
        }
        return RepairDesktop();
    }

    // A redirected or read-only desktop must not roll back a verified launcher update.
    internal string? RepairDesktop()
    {
        if (!OperatingSystem.IsWindows() || desktop == null) return null;
        if (!Exists) throw new InvalidOperationException("The launcher installation marker is missing.");
        try { desktop.Install(Target); return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException)
        {
            return "Couldn't finish updating the desktop shortcuts. " + e.Message;
        }
    }

    internal static string DesktopFile(string path)
    {
        if (path.Contains('\n') || path.Contains('\r')) throw new IOException("Choose a single-line application path.");
        string quoted = path.Replace(@"\", @"\\\\").Replace("\"", "\\\\\"").Replace("\u0060", "\\\\\u0060")
            .Replace("$", "\\\\$").Replace("%", "%%");
        return $"[Desktop Entry]\nType=Application\nName=Halo Reloaded\nExec=\"{quoted}\"\n" +
            $"Icon={Path.ChangeExtension(path, ".svg")}\nTerminal=false\nCategories=Game;ActionGame;\n";
    }

    [SupportedOSPlatform("windows")]
    private void RegisterWindows()
    {
        using var registration = Registry.CurrentUser.CreateSubKey(Key);
        registration.SetValue("DisplayName", "Halo Reloaded");
        registration.SetValue("DisplayIcon", Target);
        registration.SetValue("DisplayVersion", typeof(DesktopIntegration).Assembly.GetName().Version!.ToString(3));
        registration.SetValue("InstallLocation", applicationDir);
        registration.SetValue("UninstallString", $"\"{Target}\" --uninstall");
        registration.SetValue("NoModify", 1);
        registration.SetValue("NoRepair", 1);
    }

    public static void Uninstall()
    {
        if (!Available || !Installed) throw new InvalidOperationException("The launcher was not installed by this copy.");
        Current.RemoveFiles();
        if (OperatingSystem.IsWindows()) Registry.CurrentUser.DeleteSubKey(Key, false);
    }

    // Only the holder of launcher.lock may reclaim a stale download. A previous
    // helper can still be winding down on Windows. Try again on the next start.
    internal bool ClearPending()
    {
        if (!Exists) return false;
        bool interrupted = File.Exists(Updating);
        foreach (string file in new[] { Partial, Staged, Updating })
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return interrupted;
    }

    internal void RemoveFiles()
    {
        if (!Exists) throw new InvalidOperationException("The launcher installation marker is missing.");
        ClearPending();
        if (windows && OperatingSystem.IsWindows())
        {
            desktop?.Remove(Target);
            WindowsDesktop.RemoveShortcut(shortcut, Target);
        }
        else File.Delete(shortcut);
        if (Same(Environment.ProcessPath) && windows)
        {
            // Windows holds the current executable open. Move just that file out of Programs.
            string retired = Path.Combine(Path.GetTempPath(), $"HaloReloaded-{Guid.NewGuid():N}.exe");
            File.Move(Target, retired);
            try { File.Delete(retired); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Windows can reclaim it in Temp. */ }
        }
        else File.Delete(Target);
        File.Delete(Previous);
        File.Delete(VersionFile);
        if (!windows) File.Delete(Icon);
        File.Delete(Marker);
        if (!Directory.EnumerateFileSystemEntries(applicationDir).Any()) Directory.Delete(applicationDir);
    }
}
