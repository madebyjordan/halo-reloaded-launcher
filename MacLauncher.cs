using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace HaloReloaded;

// Finder installs the launcher by dragging an app out of the disk image. Leave
// its signed contents intact and swap whole bundles on the same volume at exit.
internal sealed class MacLauncher(string installed) : ILauncherUpdates
{
    internal const string Identifier = "io.github.madebyjordan.haloreloaded";
    internal const string AppName = "Halo Reloaded.app";
    internal const string Binary = "HaloReloaded";
    private readonly SemaphoreSlim gate = new(1, 1);
    private Pending? pending;
    private sealed record Pending(string Folder, LauncherRelease Release)
    {
        public string App => Path.Combine(Folder, AppName);
    }

    internal static string? Running => BundlePath(Environment.ProcessPath);
    internal static string? BundlePath(string? executable)
    {
        if (executable == null || !Path.IsPathFullyQualified(executable) || Path.GetFileName(executable) != Binary) return null;
        var dir = new FileInfo(executable).Directory;
        return dir?.Name == "MacOS" && dir.Parent?.Name == "Contents" &&
            dir.Parent.Parent is { } app && app.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
            ? app.FullName : null;
    }

    internal static bool CanUpdate(string path) =>
        !path.StartsWith("/Volumes/", StringComparison.Ordinal) &&
        !path.Contains("/AppTranslocation/", StringComparison.Ordinal) && new DirectoryInfo(path).LinkTarget == null;

    internal static bool WaitForExit(string parent)
    {
        if (!int.TryParse(parent, out int pid) || pid <= 0 || pid == Environment.ProcessId) return false;
        try { using var old = Process.GetProcessById(pid); return old.WaitForExit(30000); }
        catch (ArgumentException) { return true; }
    }

    private static string Entry(string bundle) => Path.Combine(bundle, "Contents", "MacOS", Binary);
    internal static void Verify(string bundle, Version version)
    {
        string number = MacBundles.Version(MacBundles.Info(bundle), Identifier, Binary);
        if (number != "v" + version || !MacBundles.HasSlice(Entry(bundle), "arm64") ||
            !MacBundles.HasSlice(Entry(bundle), "x86_64"))
            throw new InvalidDataException("The downloaded launcher is not the expected universal version.");
        MacBundles.VerifySignature(bundle, Platforms.Current.MacArch());
    }

    public async Task<LauncherRelease?> Check(Action<double> report, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            Cancel();
            string url = LauncherRelease.Channel + Platforms.Current.LauncherAsset();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var release = LauncherRelease.Parse(Encoding.ASCII.GetString(
                await Releases.ReadSmall(url + ".update", 256, timeout.Token)), mac: true);
            if (release.Version <= LauncherRelease.Current) return null;
            Verify(installed, LauncherRelease.Current);
            var candidate = new Pending(Path.Combine(Path.GetDirectoryName(installed)!,
                ".HaloReloaded-update-" + Guid.NewGuid().ToString("N")), release);
            if (!OperatingSystem.IsMacOS() || !CanUpdate(installed)) throw new IOException("Move Halo Reloaded to Applications first.");
            Directory.CreateDirectory(candidate.Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try
            {
                string image = Path.Combine(candidate.Folder, "HaloReloaded.dmg");
                await Releases.FetchVerified(url, image, release.Size, release.Sha256, report, token);
                MacBundles.CopyImage(image, candidate.App, app => Verify(app, release.Version), token);
                File.Delete(image);
                LauncherUpdates.CheckPackage(Entry(candidate.App), release.Version);
                Interlocked.Exchange(ref pending, candidate);
                token.ThrowIfCancellationRequested();
                return release;
            }
            catch
            {
                Interlocked.CompareExchange(ref pending, null, candidate);
                Discard(candidate);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    private static void Discard(Pending staged)
    {
        try
        {
            var folder = new DirectoryInfo(staged.Folder);
            if (folder.Exists && folder.LinkTarget == null) folder.Delete(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal void Cancel()
    {
        if (Interlocked.Exchange(ref pending, null) is { } old) Discard(old);
    }

    public async Task DrainCancelledCheck()
    {
        // The main window must stay alive while ditto finishes and hdiutil
        // detaches the read-only image. The check releases this gate last.
        await gate.WaitAsync().ConfigureAwait(false);
        try { Cancel(); }
        finally { gate.Release(); }
    }

    [DllImport("libSystem.B.dylib", EntryPoint = "renamex_np", SetLastError = true)]
    private static extern int Rename(string from, string to, uint flags);

    internal static void Exchange(string a, string b)
    {
        const uint RenameSwap = 2;
        if (Rename(a, b, RenameSwap) != 0)
            throw new IOException("Could not exchange Mac applications. Check the Applications folder permissions.",
                new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
    }

    public void OnExit(LauncherRelease release, bool restart)
    {
        var staged = Interlocked.Exchange(ref pending, null) ?? throw new IOException("Check for updates again.");
        bool swapped = false;
        try
        {
            if (staged.Release != release || release.Version <= LauncherRelease.Current || Running != installed)
                throw new InvalidDataException("The installed launcher has changed.");
            Verify(installed, LauncherRelease.Current);
            Verify(staged.App, release.Version);
            Exchange(staged.App, installed);
            swapped = true;
            try
            {
                LauncherUpdates.CheckPackage(Entry(installed), release.Version);
                if (restart) LauncherUpdates.Start(Entry(installed), "--relaunch-after", Environment.ProcessId.ToString());
                swapped = false;
            }
            catch
            {
                Exchange(staged.App, installed);
                swapped = false;
                throw;
            }
        }
        finally
        {
            // If rollback itself failed, retain the previous app for recovery.
            if (!swapped) Discard(staged);
        }
    }
}
