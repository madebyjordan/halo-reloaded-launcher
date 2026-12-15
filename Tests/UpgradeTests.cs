using System.Security.Cryptography;
using System.Text;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private static async Task StandaloneMigration()
    {
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Folder("library"));
        var h3 = Title.Halo3;
        var odst = Title.Odst;
        string Portable(Title title, string folder)
        {
            var path = temp.Folder("Players & Games", folder);
            foreach (var (name, data) in Fixtures.Files(title, "v0.9.0-beta.3", OperatingSystem.IsWindows()))
                Fixtures.Write(path, name, data);
            Fixtures.Write(path, "portable.txt");
            var entry = Path.Combine(path, title.EntryName(OperatingSystem.IsWindows()));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(entry, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            return entry;
        }
        var a = Portable(h3, "Halo 3");
        var b = Portable(odst, "Halo 3 ODST");
        var h = store.Paths(h3, store.Link(h3, a));
        var o = store.Paths(odst, store.Link(odst, b));
        var profile = "Grey Pilot";
        var id = PlayerProfiles.LocalId(profile);
        Fixtures.Write(h.Data, "launcher.ini", "profile=Grey Pilot\nchannel=release\n");
        Fixtures.Write(o.Data, "launcher.ini", "profile=Player 1\nchannel=beta\n");
        Fixtures.Write(h.Profiles, "catalog.txt", $"H3PROFILES 1\n{id} {profile}\n");
        Fixtures.Write(o.Profiles, id + "/save.dat", "existing campaign");
        Fixtures.Write(h.Data, h3.Ini, "existing settings");
        var imported = StandaloneUpgrade.Prepare(store, odst, b, [a, a]);
        Check(imported.Root == Path.Combine(Path.GetDirectoryName(b)!, "Halo Reloaded"),
            "portable upgrades keep subsequent program and disc installs with the source");
        Check(!File.Exists(store.LibraryFile) && store.Current[odst].Install == null, "plan migration before any writes");
        Check(imported.Selected == Game.Odst && imported.Profile == profile && imported.KnownProfiles.Contains(profile),
            "ODST handoff uses the existing named Halo 3 account");
        Check(imported.Halo3.Install is { Managed: false } && imported.Odst.Install is { Managed: false } &&
            imported.Halo3.Install.Entry == a && imported.Odst.Install.Entry == b, "link both exactly once");
        Check(!imported.Halo3.Beta && imported.Odst.Beta, "respect standalone channel choices");
        store.Save(imported);
        var reloaded = new LibraryStore(store.State);
        var profiles = reloaded.LoadProfiles();
        foreach (var title in Title.All)
        {
            var game = reloaded.Current[title].Install!;
            var paths = title == h3 ? h : o;
            var play = Command.Play(title, game, profiles[title]).StartInfo();
            Check(profiles[title].Name == profile && play.ArgumentList.SequenceEqual(["--play", "--profile", profile]),
                "linked play passes the shared selection");
            var prefix = title == h3 ? "HALO3_" : "ODST_";
            Check(play.Environment[prefix + "DATA"] == paths.Data && play.Environment[prefix + "CONFIG"] == paths.Config &&
                !play.Environment.ContainsKey("RECOMPLAUNCHER"), "persist standalone data and settings across shortcut launches");
            if (title == odst) Check(play.Environment["ODST_PROFILES"] == o.Profiles, "keep ODST save scope");
        }
        Check(File.ReadAllText(Path.Combine(o.Profiles, id, "save.dat")) == "existing campaign" &&
            File.ReadAllText(h.Config) == "existing settings" &&
            File.ReadAllText(Path.Combine(o.Data, "launcher.ini")).Contains("Player 1"), "source files unchanged");
        var preserved = imported with { Profile = "Existing", Offline = true, AutomaticLauncherUpdates = false,
            Halo3 = new Slot(new(a, "v1.5.0", true), Seconds: 213) };
        store.Save(preserved);
        var repeated = StandaloneUpgrade.Prepare(store, h3, a, [b]);
        Check(repeated.Halo3 == preserved.Halo3 && repeated.Odst == preserved.Odst && repeated.Profile == "Existing"
            && repeated.Offline && !repeated.AutomaticLauncherUpdates, "repeat handoff preserves managed installs and preferences");
        var fresh = new LibraryStore(temp.Folder("new library"));
        var copy = Portable(odst, "another copy");
        var ambiguous = StandaloneUpgrade.Prepare(fresh, h3, a, [b, copy]);
        Check(ambiguous.Odst.Install == null && ambiguous.Halo3.Install?.Entry == a, "never guess between two installations");
        var nearby = StandaloneUpgrade.Prepare(fresh, h3, a, []);
        Check(nearby.Odst.Install?.Entry == b, "discover adjacent portable installations");
        Check(nearby.Root == Path.Combine(Path.GetDirectoryName(a)!, "Halo Reloaded"),
            "install ODST and new versions beside a portable Halo 3");
        var chosenRoot = temp.Folder("chosen library");
        fresh.Save(fresh.Current with { Root = chosenRoot });
        Check(StandaloneUpgrade.Prepare(fresh, h3, a, []).Root == chosenRoot,
            "an explicit library location wins even before the first install");
        var installed = new LibraryStore(temp.Folder("installed library"));
        File.Delete(Path.Combine(Path.GetDirectoryName(copy)!, "portable.txt"));
        Check(StandaloneUpgrade.Prepare(installed, odst, copy, []).Root == installed.Current.Root,
            "non-portable handoff keeps the normal library root");
        await Throws<InvalidDataException>(() => Task.FromResult(StandaloneUpgrade.Prepare(store, h3, "relative", [])),
            "reject relative sources");
        await Throws<InvalidDataException>(() => Task.FromResult(StandaloneUpgrade.Prepare(store, h3, b, [])),
            "reject a handoff for the other game");
        using var held = LibraryStore.Acquire(store.State);
        await Throws<IOException>(() => Task.FromResult(LibraryStore.Acquire(store.State)), "single instance during handoff");
    }

    private static async Task LauncherUpdateTests()
    {
        var bytes = Encoding.UTF8.GetBytes("synthetic launcher bundle");
        string sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        string text = $"9.0.1 {bytes.Length} {sha}";
        var release = LauncherRelease.Parse(text + "\n");
        Check(release.ToString() == text && release.Version > LauncherRelease.Current, "canonical release pointer");
        Check(LauncherRelease.Project == "https://github.com/madebyjordan/halo-reloaded-launcher" &&
            LauncherRelease.Url(true).StartsWith(LauncherRelease.Project + "/releases/download/") &&
            LauncherRelease.Url(false).StartsWith(LauncherRelease.Project + "/releases/download/"),
            "installed launcher updates use the standalone project");
        Check(LauncherRelease.Url(true).EndsWith("/halo-reloaded/HaloReloaded-Setup.exe") &&
            LauncherRelease.Url(false).EndsWith("/halo-reloaded/HaloReloaded-Linux-x86_64.run"), "separate fixed platform assets");
        foreach (var bad in new[] { "9.0.1 0 " + sha, "9.0.1 999999999 " + sha, "9.0.1-beta.1 4 " + sha,
            text + "\nhttps://example.invalid", text[..^1], "09.0.1 1 " + sha, "1.1 1 " + sha, "1.1.1 1 " + sha + "\0" })
            await Throws<InvalidDataException>(() => Task.FromResult(LauncherRelease.Parse(bad)), "reject malformed pointer");

        using var temp = new Temporary();
        var library = new LibraryStore(temp.Folder("data")).Current;
        Check(LauncherUpdates.Enabled(library, false) && !LauncherUpdates.Enabled(library with { Offline = true }, true)
            && !LauncherUpdates.Enabled(library with { AutomaticLauncherUpdates = false }, false)
            && LauncherUpdates.Enabled(library with { AutomaticLauncherUpdates = false }, true), "offline, automatic and manual controls");
        var app = new DesktopIntegration(temp.Folder("installed"), Path.Combine(temp.Root, "shortcut.desktop"), false);
        string source = Path.Combine(temp.Root, "first");
        File.WriteAllText(source, "existing");
        app.Deploy(source);
        Task Download(string path, CancellationToken token) => File.WriteAllBytesAsync(path, bytes, token);
        await Throws<InvalidOperationException>(() => LauncherUpdates.Stage(app, release with { Version = LauncherRelease.Current },
            Download, default), "never reinstall the running version");
        await Throws<InvalidDataException>(() => LauncherUpdates.Stage(app, release with { Sha256 = new string('0', 64) },
            Download, default), "reject corrupt update");
        await Throws<InvalidDataException>(() => LauncherUpdates.Stage(app, release with { Size = 999 },
            Download, default), "reject truncated update");
        using var cancel = new CancellationTokenSource();
        await Throws<OperationCanceledException>(() => LauncherUpdates.Stage(app, release, async (path, ct) =>
        {
            await Download(path, ct);
            cancel.Cancel();
        }, cancel.Token), "cancellation before staging");
        Check(!File.Exists(app.Staged) && !File.Exists(app.Partial) && File.ReadAllText(app.Target) == "existing",
            "failed downloads leave installed launcher intact");
        File.WriteAllText(app.Partial, "unfinished");
        File.WriteAllText(app.Staged, "stale");
        File.WriteAllText(app.Updating, "1.1.1");
        Check(app.ClearPending() && !app.ClearPending() && !File.Exists(app.Staged) && !File.Exists(app.Partial)
            && File.ReadAllText(app.Target) == "existing", "report failed handoff once and remove interrupted downloads");
        await Throws<InvalidDataException>(() => LauncherUpdates.Stage(app, release, Download, default,
            _ => throw new InvalidDataException("wrong bundle version")), "reject package with wrong application version");
        Check(!File.Exists(app.Staged), "failed preflight cannot schedule an update");
        await LauncherUpdates.Stage(app, release, Download, default);
        Check(File.ReadAllBytes(app.Staged).SequenceEqual(bytes) && File.ReadAllText(app.Target) == "existing",
            "keep old app until exit");
        await Throws<IOException>(() => Task.Run(() => app.Deploy(app.Staged, _ => throw new IOException("smoke test failure"))),
            "simulate failed startup");
        Check(File.ReadAllText(app.Target) == "existing" && app.Exists, "restore old app after failed smoke test");
        app.Deploy(app.Staged, release.Verify);
        Check(File.ReadAllText(app.Previous) == "existing" && File.ReadAllBytes(app.Target).SequenceEqual(bytes),
            "successful upgrade retains previous launcher");
        File.AppendAllText(app.Staged, "corrupt");
        await Throws<InvalidDataException>(() => Task.Run(() => release.Verify(app.Staged)), "detect modification before exit");
        File.WriteAllText(app.VersionFile, "19.8.1");
        await Throws<IOException>(() => Task.Run(() => app.Deploy(source)), "older installer cannot downgrade a newer app");
        app.RemoveFiles();
        Check(!File.Exists(app.Previous) && !File.Exists(app.Staged) && !File.Exists(app.VersionFile), "remove update files on uninstall");
    }
}
