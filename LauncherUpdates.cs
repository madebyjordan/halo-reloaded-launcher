using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HaloReloaded;

// A fixed, non-game release. Neither the pointer nor the caller can supply a URL,
// file name, command line or destination. Each platform reads its own pointer
// from the same verified release set.
internal sealed record LauncherRelease(Version Version, long Size, string Sha256)
{
    public static readonly Version Current = new(typeof(Program).Assembly.GetName().Version!.ToString(3));
    // Show the development suffix, but keep package and update checks strictly numeric.
    internal static readonly string Display = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion.Split('+')[0] ?? Current.ToString();
    internal const string Project = "https://github.com/madebyjordan/halo-reloaded-launcher";
    internal const string Channel = Project + "/releases/download/halo-reloaded/";
    internal static string Url(bool windows) => Channel + (windows ? Target.Windows : Target.Linux).LauncherAsset();

    public static LauncherRelease Parse(string text, bool mac = false)
    {
        var fields = Regex.Match(text, @"\A([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}) ([1-9][0-9]{0,8}) ([a-f0-9]{64})\r?\n?\z");
        if (!fields.Success || !Version.TryParse(fields.Groups[1].Value, out var version)
            || version.ToString() != fields.Groups[1].Value
            || !long.TryParse(fields.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long size)
            || size > (mac ? 512 : 160) * 1024 * 1024)
            throw new InvalidDataException("Invalid Halo Reloaded update information.");
        return new(version, size, fields.Groups[3].Value);
    }

    public override string ToString() => FormattableString.Invariant($"{Version} {Size} {Sha256}");

    internal void Verify(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length != Size || !Convert.ToHexString(SHA256.HashData(input)).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded launcher failed verification.");
    }
}

internal interface ILauncherUpdates
{
    Task<LauncherRelease?> Check(Action<double> report, CancellationToken token);
    void OnExit(LauncherRelease release, bool restart);
    Task DrainCancelledCheck() => Task.CompletedTask;
}

internal sealed class LauncherUpdates : ILauncherUpdates
{
    private readonly SemaphoreSlim downloads = new(1, 1);

    internal static bool Enabled(Library library, bool manual) =>
        !library.Offline && (manual || library.AutomaticLauncherUpdates);

    public async Task<LauncherRelease?> Check(Action<double> report, CancellationToken token)
    {
        // A rapid offline/online toggle can start a new check while the previous
        // one is closing its file. Keep the two writers away from the same path.
        await downloads.WaitAsync(token);
        try { return await Download(report, token); }
        finally { downloads.Release(); }
    }

    private static async Task<LauncherRelease?> Download(Action<double> report, CancellationToken token)
    {
        var url = LauncherRelease.Channel + Platforms.Current.LauncherAsset();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var release = LauncherRelease.Parse(Encoding.ASCII.GetString(await Releases.ReadSmall(url + ".update", 256, timeout.Token)));
        if (release.Version <= LauncherRelease.Current) return null;
        return await Stage(DesktopIntegration.Current, release,
            (path, ct) => Releases.FetchVerified(url, path, release.Size, release.Sha256, report, ct), token,
            path => CheckPackage(path, release.Version));
    }

    internal static async Task<LauncherRelease> Stage(DesktopIntegration app, LauncherRelease release,
        Func<string, CancellationToken, Task> download, CancellationToken token, Action<string>? preflight = null)
    {
        if (!app.Exists || release.Version <= LauncherRelease.Current || release.Version <= app.InstalledVersion)
            throw new InvalidOperationException("This launcher update is no longer applicable.");
        string partial = app.Partial;
        try
        {
            File.Delete(partial);
            await download(partial, token);
            token.ThrowIfCancellationRequested();
            release.Verify(partial);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(partial,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            token.ThrowIfCancellationRequested();
            if (!app.Exists) throw new IOException("The launcher has been removed.");
            File.Move(partial, app.Staged, true);
            try
            {
                preflight?.Invoke(app.Staged);
                token.ThrowIfCancellationRequested();
            }
            catch
            {
                File.Delete(app.Staged);
                throw;
            }
            return release;
        }
        finally { File.Delete(partial); }
    }

    private static Process Spawn(string path, params string[] args)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        foreach (var name in new[] { "APPIMAGE", "APPDIR", "RECOMPLAUNCHER", "RECOMPLAUNCHER_DATA" })
            info.Environment.Remove(name);
        return Process.Start(info) ?? throw new IOException("Could not start Halo Reloaded.");
    }

    internal static void Start(string path, params string[] args) => Spawn(path, args).Dispose();

    internal static void CheckPackage(string path) => CheckPackage(path, LauncherRelease.Current);

    internal static void CheckPackage(string path, Version expected)
    {
        using var child = Spawn(path, "--check-package", expected.ToString());
        if (!child.WaitForExit(30000))
        {
            child.Kill();
            child.WaitForExit(5000);
            throw new IOException("The new launcher did not start in time.");
        }
        if (child.ExitCode != 0) throw new InvalidDataException("The new launcher could not start.");
    }

    // Keep the authorization to run this file in memory. A stale download left
    // after an interruption is never trusted by a later invocation of the launcher.
    public void OnExit(LauncherRelease release, bool restart)
    {
        var app = DesktopIntegration.Current;
        if (!DesktopIntegration.RunningInstalled || !app.Exists || release.Version <= app.InstalledVersion)
            throw new IOException("The installed launcher has changed.");
        release.Verify(app.Staged);
        LibraryStore.AtomicText(app.Updating, release.Version.ToString());
        Start(app.Staged, "--apply-launcher-update", Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            release.ToString(), restart ? "restart" : "exit");
    }

    // The verified new bundle is its own update helper. Wait for Windows to
    // release the previous executable, then hold the same lock as a normal launch.
    public static int Apply(string[] args)
    {
        var app = DesktopIntegration.Current;
        if (!DesktopIntegration.Available || !app.Exists ||
            !string.Equals(Environment.ProcessPath, app.Staged, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || args is not ["--apply-launcher-update", var parent, var pointer, "restart" or "exit"]
            || !int.TryParse(parent, out int pid) || pid <= 0 || pid == Environment.ProcessId) return 2;
        var release = LauncherRelease.Parse(pointer);
        if (release.Version != LauncherRelease.Current || release.Version <= app.InstalledVersion
            || !File.Exists(app.Updating) || File.ReadAllText(app.Updating) != release.Version.ToString()) return 2;
        release.Verify(app.Staged);
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.WaitForExit(30000)) return 3;
        }
        catch (ArgumentException) { /* The old process already exited. */ }

        bool success = false;
        try
        {
            using var instance = LibraryStore.Acquire(LibraryStore.DefaultHome);
            if (!app.Exists || release.Version <= app.InstalledVersion || !File.Exists(app.Updating)) return 3;
            release.Verify(app.Staged);
            DesktopIntegration.Install(path =>
            {
                release.Verify(path);
                CheckPackage(path);
            });
            File.Delete(app.Updating);
            success = true;
        }
        finally
        {
            if (args[3] == "restart" && app.Exists)
                Start(app.Target, success ? "--updated" : "--update-failed");
        }
        return 0;
    }
}
