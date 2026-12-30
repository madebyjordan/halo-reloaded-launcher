using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private static int checks;
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Failed: " + message);
        checks++;
    }
    private static async Task Throws<T>(Func<Task> action, string message) where T : Exception
    {
        try { await action(); }
        catch (T) { checks++; return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name + ": " + message);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (args is ["--fixture-child", var data, var arg])
            {
                if (Environment.GetEnvironmentVariable("RECOMPLAUNCHER_DATA") != data ||
                    Environment.GetEnvironmentVariable("RECOMPLAUNCHER") != "1" ||
                    arg != "Disc & Settings (test)") return 1;
                Console.WriteLine("progress 0.375 Preparing files");
                Console.Error.WriteLine("Setup required");
                return 78;
            }
            if (args is ["--check-verification"]) CheckVerification();
            else if (args is ["--check-profile-sharing"])
            {
                DiscoverProfiles();
                ProfileSharing().GetAwaiter().GetResult();
                LegacyProfiles().GetAwaiter().GetResult();
            }
            else if (args is ["--check-standalone"]) StandaloneMigration().GetAwaiter().GetResult();
            else if (args is ["--check-mac"] || args.Length == 0 && OperatingSystem.IsMacOS())
                MacContracts().GetAwaiter().GetResult();
            else if (args is ["--check-mac-ui"]) MacUi();
            else if (args is ["--check-mac-images", var folder, var version])
                MacImages(Path.GetFullPath(folder), version);
            else if (args is ["--screens", var path]) Screens(Path.GetFullPath(path));
            else if (args is ["--screens", var output, var font]) Screens(Path.GetFullPath(output), font);
            else if (args is ["--check-upgrade-ui"]) CheckUpgradeUi();
            else if (args is ["--check-menu-ui"]) CheckMenuUi();
            else if (args is ["--check-ux"]) CheckUx();
            else if (args is ["--check-ux", var shots]) CheckUx(Path.GetFullPath(shots));
            else if (args is ["--check-ux", var shotsFor, var face]) CheckUx(Path.GetFullPath(shotsFor), face);
            else if (args is ["--check-controller"]) CheckController();
            else if (args is ["--check-controller", var captures]) CheckController(Path.GetFullPath(captures));
            else if (args is ["--check-profile-ui"]) CheckRecoveryUi();
            else if (args is ["--check-sync"]) { CheckGamerscore(); AccountTests().GetAwaiter().GetResult(); CheckLinking(); }
            else if (args is ["--check-gamerscore"]) CheckGamerscore();
            else if (args is ["--check-accounts"]) AccountTests().GetAwaiter().GetResult();
            else if (args is ["--check-dashboard"]) { DashboardProfiles().GetAwaiter().GetResult(); CheckLinking(); }
            else if (args is ["--check-server", var script]) CheckServer(Path.GetFullPath(script)).GetAwaiter().GetResult();
            else if (args is ["--check-recovery"]) RecoveryTests().GetAwaiter().GetResult();
            else if (args is ["--check-sync", var frames]) CheckLinking(Path.GetFullPath(frames));
            else if (args is ["--check-releases"]) Published().GetAwaiter().GetResult();
            else if (args is ["--check-game-offers"]) GameOffers().GetAwaiter().GetResult();
            else if (args is ["--check-linked-updates"]) LinkedUpdates().GetAwaiter().GetResult();
            else if (args is ["--check-library"]) CheckLibrary();
            else if (args is ["--check-shortcuts"]) DesktopFiles();
            else
            {
                DesktopFiles();
                StandaloneMigration().GetAwaiter().GetResult();
                LauncherUpdateTests().GetAwaiter().GetResult();
                MacContracts().GetAwaiter().GetResult();
                Contracts().GetAwaiter().GetResult();
                ChildProcess().GetAwaiter().GetResult();
                Preferences();
                CheckVerification();
                DiscoverProfiles();
                CheckGamerscore();
                ProfileSharing().GetAwaiter().GetResult();
                LegacyProfiles().GetAwaiter().GetResult();
                RecoveryTests().GetAwaiter().GetResult();
                AccountTests().GetAwaiter().GetResult();
                FolderRecovery().GetAwaiter().GetResult();
                Lifecycle().GetAwaiter().GetResult();
                GameBranches().GetAwaiter().GetResult();
                Interrupted();
                Links().GetAwaiter().GetResult();
                LinkedUpdates().GetAwaiter().GetResult();
            }
            Console.WriteLine($"Passed {checks} assertions. No game executable was run.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void DesktopFiles()
    {
        if (OperatingSystem.IsWindows()) WindowsShortcuts();
        foreach (bool windows in OperatingSystem.IsWindows() ? new[] { true, false } : new[] { false })
        {
            using var temp = new Temporary();
            var source = Path.Combine(temp.Root, "source");
            var folder = temp.Folder("App folder");
            var shortcut = Path.Combine(temp.Root, windows ? "Halo Reloaded.lnk" : "halo-reloaded.desktop");
            var files = new DesktopIntegration(folder, shortcut, windows);
            File.WriteAllText(source, "test release");
            files.Deploy(source);
            Check(files.Exists && File.ReadAllText(files.Target) == "test release", "copied launcher with ownership marker");
            if (windows)
            {
                using var link = File.OpenRead(shortcut);
                Check(link.ReadByte() == 76 && link.Length > 76, "Windows shell link in temporary directory");
            }
            else
            {
                Check(File.ReadAllText(shortcut) == DesktopIntegration.DesktopFile(files.Target) &&
                    File.Exists(Path.ChangeExtension(files.Target, ".svg")), "Linux menu entry and icon");
                if (!OperatingSystem.IsWindows())
                    Check(File.GetUnixFileMode(files.Target).HasFlag(UnixFileMode.UserExecute), "executable per-user copy");
            }
            File.WriteAllText(source, "replacement");
            files.Deploy(source);
            Check(File.ReadAllText(files.Target) == "replacement", "replace per-user launcher");
            Fixtures.Write(folder, "keep.txt");
            files.RemoveFiles();
            Check(!File.Exists(files.Target) && !File.Exists(shortcut) && File.Exists(Path.Combine(folder, "keep.txt")),
                "uninstall preserves unrelated files");
            File.WriteAllText(shortcut, "another app");
            try { files.Deploy(source); }
            catch (IOException) { }
            Check(!files.Exists && File.ReadAllText(shortcut) == "another app", "unowned shortcut protected");
        }
    }

    private static async Task ChildProcess()
    {
        using var temp = new Temporary();
        var data = temp.Folder("Player data");
        string host = Environment.ProcessPath!;
        var argv = new List<string> { "--fixture-child", data, "Disc & Settings (test)" };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            argv.Insert(0, typeof(Tests).Assembly.Location);
        string? parent = Environment.GetEnvironmentVariable("RECOMPLAUNCHER_DATA");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Work? seen = null;
        var result = await new GameProcess().Run(new(host, argv.ToArray(), data),
            (n, text) => seen = new(n, text), timeout.Token);
        Check(result is { ExitCode: 78, Message: "Setup required" }, "child arguments, stderr and exit code");
        Check(seen == new Work(.375, "Preparing files"), "child progress");
        Check(Environment.GetEnvironmentVariable("RECOMPLAUNCHER_DATA") == parent, "child environment stays isolated");
    }

    // Optional integration test. Verify upstream packaging without invoking any downloaded tools.
    private static async Task Published()
    {
        var releases = new Releases();
        foreach (var t in Title.All)
        foreach (bool win in new[] { true, false })
        {
            using var temp = new Temporary();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(100));
            var release = await Releases.FindFor(t, false, null, win, timeout.Token);
            string file = Path.Combine(temp.Root, "archive");
            string dir = temp.Folder("staged");
            await releases.Fetch(release, file, _ => { }, timeout.Token);
            Packages.Extract(file, dir, win, timeout.Token);
            Packages.Validate(dir, release, win);
            var game = new Installation(Path.Combine(dir, t.EntryName(win)), release.Version, true);
            var settings = Setting.Load(t, game);
            Check(settings.Count > 3, "release settings");
            Console.WriteLine($"{release.Asset}: {release.Size} bytes verified, {settings.Count} options");
        }
    }

    private static async Task Contracts()
    {
        Check(Tag.Parse("v1.0.2-beta.2")!.Value.CompareTo(Tag.Parse("1.0.2")!.Value) < 0, "stable replaces beta");
        Check(Tag.Parse("0.10.0")!.Value.CompareTo(Tag.Parse("0.9.8")!.Value) > 0, "numeric versions");
        Check(Tag.Parse("v0.4.10.2") != null && Tag.Parse("../other") == null, "versions");
        var slot = new Slot(new("x", "v1.1.0-beta.1", true));
        var release = new Release(Title.Halo3, "v1.0.0", "x", 1, null);
        Check(release.OfferedFor(slot) && !release.OfferedFor(slot with { Beta = true }), "switch to Stable");
        var beta = release with { Version = "v1.0.0-beta.10" };
        var optIn = new Slot(new("x", release.Version, true), Beta: true);
        Check(beta.OfferedFor(optIn) && beta.SwitchesBranch(optIn) && !beta.OfferedFor(optIn with { Beta = false }),
            "an explicit switch can offer an older beta, never to a stable user");
        Check(!beta.OfferedFor(slot with { Beta = true }), "no downgrade within Beta");
        foreach (bool windows in new[] { true, false })
        {
            object Row(string tag, bool prerelease)
            {
                string asset = Title.Halo3.Asset(tag, windows);
                return new { tag_name = tag, draft = false, prerelease,
                    assets = new[] { new { name = asset, size = 1024 }, new { name = asset + ".sha256", size = 96 } } };
            }
            var rollover = JsonSerializer.SerializeToElement(new[] {
                Row("v0.21.0-beta.30", true), Row("v1.0.0-beta.1", true), Row("v0.20.4", false) });
            var upgrade = Releases.Choose(rollover, Title.Halo3, true, windows);
            var installed = new Slot(new("x", "v0.21.0-beta.30", true), Beta: true);
            Check(upgrade.Version == "v1.0.0-beta.1" && upgrade.OfferedFor(installed) &&
                !upgrade.SwitchesBranch(installed) && !upgrade.OfferedFor(installed with { Beta = false }),
                "the first 1.0 beta upgrades the previous beta without switching channels");
            Check(Releases.Choose(rollover, Title.Halo3, false, windows).Version == "v0.20.4",
                "the new beta series leaves Stable alone");
            var rows = JsonSerializer.SerializeToElement(new[] { Row("v1.0.0-beta.9", true), Row(beta.Version, true),
                Row("v2.0.0", false), Row("v3.0.0", true), Row("v4.0.0-beta.1", false) });
            Check(Releases.Choose(rows, Title.Halo3, true, windows).Version == beta.Version,
                "Beta stays on the newest beta even when a stable release is newer");
            Check(Releases.Choose(rows, Title.Halo3, false, windows).Version == "v2.0.0",
                "Stable ignores prereleases and mistagged betas");
            await Throws<InvalidDataException>(() => Task.FromResult(Releases.Choose(rows[2], Title.Halo3, true, windows)),
                "no fallback to Stable when a beta is missing");
        }
        Check(release.OfferedFor(new Slot(new("x", "v0.3.0", false))) &&
              !release.OfferedFor(new Slot(new("x", "v1.0.0", false))) &&
              !release.OfferedFor(new Slot(new("x", "v1.2.0", false))), "compare linked versions normally");
        Check(release.OfferedFor(new Slot(new("x", "Linked", false))) &&
              !release.OfferedFor(new Slot(new("x", "Unknown", true))), "offer a known version for an unversioned link");
        Check(GameProcess.Parse("PROGRESS 75 Extracting", out var pct, out _) && pct == .75, "extract progress");
        Check(GameProcess.Parse("progress 0.75 Preparing", out pct, out _) && pct == .75, "prepare progress");
        Check(!GameProcess.Parse("PROGRESS NaN Invalid", out _, out _), "invalid progress");
        GameLibrary.RequireSpace([("games", 110), ("data", 80)], _ => 120);
        await Throws<IOException>(() => Task.Run(() =>
            GameLibrary.RequireSpace([("same", 110), ("same", 80)], _ => 120)), "combine space on one volume");
        await Throws<IOException>(() => Task.Run(() =>
            GameLibrary.RequireSpace([("games", 110), ("data", 80)], volume => volume == "data" ? 50 : 200)),
            "account for a full data volume");
        Check(DesktopIntegration.DesktopFile("/home/Me/My 5% games/HaloReloaded").Contains("Exec=\"/home/Me/My 5%% games/HaloReloaded\""), "quoted desktop file");
        byte[] bytes = "small package"u8.ToArray();
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        using var output = new MemoryStream();
        await Releases.CopyVerified(new MemoryStream(bytes), output, bytes.Length, digest, _ => { }, default);
        Check(output.ToArray().SequenceEqual(bytes), "verified stream");
        await Throws<InvalidDataException>(() => Releases.CopyVerified(new MemoryStream(bytes), Stream.Null, bytes.Length,
            new string('0', 64), _ => { }, default), "checksum mismatch");
        await Throws<InvalidDataException>(() => Releases.CopyVerified(new MemoryStream(bytes), Stream.Null, bytes.Length - 1,
            digest, _ => { }, default), "size mismatch");
        foreach (var title in Title.All)
        foreach (bool win in new[] { false, true })
        {
            using var temp = new Temporary();
            var file = Path.Combine(temp.Root, "package");
            var dir = temp.Folder("version");
            var files = Fixtures.Files(title, release.Version, win);
            Fixtures.Package(file, files, win);
            Packages.Extract(file, dir, win, default);
            Packages.Validate(dir, release with { Title = title }, win);
            Check(File.Exists(Path.Combine(dir, title.EntryName(win))), "archive entry point");
            await Throws<InvalidDataException>(() => Task.Run(() => Packages.Resolve(dir, "../unknown")), "directory boundary");
        }
    }

    private static byte[] EarnAchievement(Title t, GamePaths paths, string id)
    {
        var dir = Path.Combine(paths.Profiles, id);
        if (t == Title.Odst) dir = Path.Combine(dir, t.TitleId);
        Directory.CreateDirectory(dir);
        var record = new byte[40];
        "H3AC"u8.CopyTo(record);
        record[4] = 1; record[8] = 1; record[12] = 16;
        record[24] = 2; record[30] = 2;
        uint hash = 0x811c9dc5;
        foreach (byte b in record[24..]) hash = unchecked((hash ^ b) * 0x1000193);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), hash);
        File.WriteAllBytes(Path.Combine(dir, "achievements.bin"), record);
        byte[] data = new byte[14 + 72];
        "XACH"u8.CopyTo(data);
        data[13] = 2;
        data[15] = 1; data[27] = 10;
        data[51] = 2; data[63] = 20;
        File.WriteAllBytes(Path.Combine(paths.Data, "default.pe"), data);
        return record;
    }

    private static void Preferences()
    {
        using var temp = new Temporary();
        var file = Path.Combine(temp.Root, "halo3.ini");
        File.WriteAllText(file, "; keep\r\n[display]\r\nfps_cap = 30  ; old\r\ncustom=xyz\r\n");
        Ini.Apply(file, new Dictionary<string,string> { ["display/fps_cap"] = "60", ["input/mouse_sensitivity"] = "1.25" });
        var result = File.ReadAllText(file);
        Check(result.Contains("; keep\r\n") && result.Contains("custom=xyz") && result.Contains("60  ; old"), "preserve INI");
        Check(Ini.Read(file)["input/mouse_sensitivity"] == "1.25", "new INI section");
        Check(PlayerProfiles.ValidName("Test 1") && !PlayerProfiles.ValidName("Test  1"), "profile names");
        foreach (var t in Title.All)
        {
            var root = temp.Folder(t.Key);
            var paths = new GamePaths(root, "", Path.Combine(root, "profiles"), Path.Combine(root, "dlc"));
            var record = EarnAchievement(t, paths, "E000000000000001");
            var player = PlayerRecord.Read(t, new("Player 1", "E000000000000001", paths));
            Check(player.Score == 20 && player.Earned == 1 && player.Completion == "50%", t.Name + " profile");
            record[24] = 0;
            Check(PlayerRecord.EarnedIds(record) == null, "damaged profile");
        }
    }

    private static async Task Lifecycle()
    {
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Root);
        var fake = new Fixtures();
        var app = new GameLibrary(store, fake, fake);
        var h3 = Title.Halo3;
        var odst = Title.Odst;
        var path = store.Paths(h3);
        var one = Fixtures.Disc(temp.Folder("Disc 1"), odst);
        var iso = Path.Combine(temp.Root, "Game disc.iso");
        var maps = Path.Combine(temp.Root, "Disc 2.iso");
        Fixtures.Image(iso, DiscKind.Halo3);
        Fixtures.Image(maps, DiscKind.Mythic);
        Check(DiscMedia.Require(maps, h3, true) == 13 * 2048, "Disc 2 only counts the 13 imported maps");
        var folder2 = Path.Combine(temp.Root, "Extracted Disc 2");
        Directory.CreateDirectory(Path.Combine(folder2, "maps/info"));
        Directory.CreateDirectory(Path.Combine(folder2, "maps/images"));
        File.WriteAllText(Path.Combine(folder2, "default.xex"), "x");
        await Throws<InvalidDataException>(() => Task.FromResult(DiscMedia.Require(folder2, h3, true)), "reject incomplete map folder");
        foreach (string map in DiscMedia.ExtraMaps)
        {
            string id = Path.GetFileNameWithoutExtension(map);
            File.WriteAllText(Path.Combine(folder2, "maps", map), "m");
            File.WriteAllText(Path.Combine(folder2, "maps/info", id + ".mapinfo"), "i");
            var art = id.Replace("ghosttown", "ghost_town").Replace("spacecamp", "space_camp").Replace("fortress", "citadel");
            foreach (string suffix in new[] { "", "_sm", "_clip", "_film", "_variant" })
                File.WriteAllText(Path.Combine(folder2, "maps/images", $"dlc_{art}{suffix}.blf"), "p");
        }
        Check(DiscMedia.Require(folder2, h3, true) == 92, "count extracted Disc 2 maps, metadata and previews");
        var progress = new List<double>();
        Task Start(Job job, CancellationToken token = default) => app.Run(job, p => progress.Add(p.Fraction), token);
        await Throws<InvalidDataException>(() => Start(new(h3, Operation.Install, one)), "wrong disc");
        await Throws<InvalidDataException>(() => Start(new(odst, Operation.Install, one, maps)), "Disc 2 is not ODST campaign");
        await Throws<InvalidDataException>(() => Start(new(odst, Operation.Install, maps)), "reject Disc 2 in Disc 1 slot");
        await Throws<InvalidDataException>(() => Start(new(h3, Operation.Install, iso, iso)), "reject base in Disc 2 slot");
        Check(fake.Called.Count == 0, "wrong disc rejected before any game tool");
        await Start(new(h3, Operation.Install, iso, maps));
        Check(progress[^1] == 1 && progress.SequenceEqual(progress.Order()), "ordered progress");
        Check(path.HasMaps && store.Current.Halo3.Install != null, "prepared maps");
        Check(fake.Called[0].Arguments[0] == "extract" && fake.Called[1].Arguments.Contains("--odst-dlc=" + maps), "ISO extraction");
        await Start(new(odst, Operation.Install, one));
        Check(fake.Called.Count == 3 && fake.Called[^1].Arguments[0] == "--prepare", "folder avoids extraction");
        var stable = new LibraryStore(temp.Root);
        Check(stable.Current.Odst.Install?.Disc == one && stable.Current.Halo3.Install!.Disc != one, "persistent independent installs");
        var sibling = store.Current.Odst;
        fake.ShaderRepair = true;
        var shaderSteps = new List<double>();
        await app.Play(h3, shaderSteps.Add);
        Check(shaderSteps.SequenceEqual(new[] { .25, 1d }), "Play forwards only the dedicated shader repair progress");
        fake.ShaderRepair = false;
        var info = fake.Called[^1].StartInfo();
        Check(info.ArgumentList[0] == "--play" && info.ArgumentList.Contains(path.Dlc), "Play and DLC");
        Check(info.Environment["RECOMPLAUNCHER_DATA"] == path.Data && info.ArgumentList.Contains(path.Config), "managed data");
        var original = app.State.Halo3.Install!;
        fake.Version = "v1.0.1";
        fake.InvalidPackage = true;
        await Throws<InvalidDataException>(() => Start(new(h3, Operation.Update)), "mismatched release");
        Check(store.Current.Halo3.Install == original, "bad update preserved version");
        fake.InvalidPackage = false;
        await Start(new(h3, Operation.Update));
        Check(app.State.Halo3.Install?.Version == "v1.0.1" && app.State.Halo3.Previous == original, "version swap");
        app.Rollback(h3);
        Check(app.State.Halo3.Install?.Entry == original.Entry, "rollback");
        fake.Exit = 78;
        await app.Play(h3);
        Check(app.State.Halo3.Install!.NeedsSetup, "exit 78");
        fake.Exit = 0;
        fake.FailNext = true;
        await Throws<IOException>(() => Start(new(h3, Operation.Prepare)), "bad disc worker");
        Check(File.ReadAllText(Path.Combine(path.Data, "default.pe")) == "v1.0.0" && path.HasMaps, "old setup preserved");
        using var cts = new CancellationTokenSource();
        fake.Pause = true;
        var active = app.Run(new(h3, Operation.Prepare), p => { if (p.Fraction > .4) cts.Cancel(); }, cts.Token);
        await Throws<OperationCanceledException>(() => active, "cancel setup");
        Check(!app.Busy && app.State.Odst == sibling && path.HasMaps, "cancel left both stores intact");
        fake.Pause = false;
        await Start(new(h3, Operation.Prepare));
        Check(!app.State.Halo3.Install!.NeedsSetup && path.HasMaps, "setup recovery");
        await Start(new(h3, Operation.Maps, Mythic: folder2));
        Check(path.HasMaps && app.State.Halo3.Install!.Mythic == folder2 &&
              fake.Called[^1].Arguments.Contains("--odst-dlc=" + folder2), "install maps from an extracted folder");
        store.Save(app.State with { Offline = true });
        await Start(new(h3, Operation.Repair));
        await Throws<InvalidOperationException>(() => Start(new(odst, Operation.Update)), "offline update");
        await app.Play(odst);
        Check(!fake.Called[^1].Arguments.Contains("--dlc"), "ODST offline Play");
        Fixtures.Write(original.Directory, "data/user-created.txt");
        Fixtures.Write(path.Data, "profiles/keep.txt");
        app.Remove(h3);
        Check(!File.Exists(original.Entry) && Directory.Exists(original.Disc), "removed program, retained extracted content");
        Check(File.Exists(Path.Combine(original.Directory, "data/user-created.txt")) &&
            File.Exists(Path.Combine(path.Data, "profiles/keep.txt")), "preserved saves");
        Check(app.State.Odst == sibling && app.State.Halo3.Install == null, "independent removal");
    }

    private static async Task GameBranches()
    {
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Root);
        var fake = new Fixtures { Version = "v1.0.0", BetaVersion = "v1.1.0-beta.2" };
        var app = new GameLibrary(store, fake, fake);
        var game = Title.Odst;
        var source = Fixtures.Disc(temp.Folder("Disc"), game);
        void Choose(bool beta) => store.Change(game, slot => slot with { Beta = beta });
        Task Run(Job job) => app.Run(job, _ => { }, default);
        var stable = await app.Latest(game, default);
        Choose(true);
        await Throws<InvalidOperationException>(() => Run(new(game, Operation.Install, source, Target: stable)),
            "a stale Stable offer cannot override a Beta install");
        await Run(new(game, Operation.Install, source));
        Check(app.State[game].Install?.Version == fake.BetaVersion, "first install uses the selected branch");
        fake.BetaVersion = "v1.1.0-beta.3";
        var beta = await app.Latest(game, default);
        Choose(false);
        await Throws<InvalidOperationException>(() => Run(new(game, Operation.Update, Target: beta)),
            "a stale Beta offer cannot override Stable");
        await Run(new(game, Operation.Repair));
        Check(fake.Lookups[^1] == (game.Id, true, "v1.1.0-beta.2") && !app.State[game].Beta &&
            app.State[game].Install?.Version == "v1.1.0-beta.2", "repair keeps the exact build and the saved preference");
        await Run(new(game, Operation.Update, Target: stable));
        Check(app.State[game].Install?.Version == stable.Version && app.State[game].Previous?.Version == "v1.1.0-beta.2",
            "a confirmed switch to an older stable version preserves the prior beta for rollback");
        Choose(true);
        await Run(new(game, Operation.Update));
        Check(app.State[game].Install?.Version == beta.Version && app.State[game].Previous?.Version == stable.Version,
            "a subsequent switch to Beta keeps the stable version for rollback");
    }

    private static void Interrupted()
    {
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Root);
        var t = Title.Odst;
        string data = store.Paths(t).Data;
        Fixtures.Write(data, "default.pe", "old");
        // Simulate an abrupt exit between the two renames in the publication step.
        var tx = InstallTransaction.Begin(store, t, store.Current.Root, true, true);
        var work = Path.GetDirectoryName(tx.Prepared)!;
        Fixtures.Write(work, "moves.txt", "default.pe\nsetup.ready");
        Directory.CreateDirectory(Path.Combine(work, "previous"));
        File.Move(Path.Combine(data, "default.pe"), Path.Combine(work, "previous", "default.pe"));
        Fixtures.Write(data, "default.pe", "new");
        Fixtures.Write(tx.Prepared, "setup.ready", "1");
        InstallTransaction.Recover(new LibraryStore(temp.Root), t);
        Check(File.ReadAllText(Path.Combine(data, "default.pe")) == "old" && !Directory.Exists(tx.DiscDir)
            && !Directory.Exists(tx.ProgramDir) && !File.Exists(Path.Combine(data, "setup.ready")), "crash rollback");
    }

    private static async Task Links()
    {
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Root);
        var fake = new Fixtures();
        var app = new GameLibrary(store, fake, fake);
        foreach (var t in Title.All)
        {
            bool win = OperatingSystem.IsWindows();
            string root = temp.Folder("linked", t.Key);
            foreach (var file in Fixtures.Files(t, "v1.1.2", win)) Fixtures.Write(root, file.Key, file.Value);
            string exe = Path.Combine(root, t.EntryName(win));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Fixtures.Write(root, "portable.txt");
            app.Link(t, exe);
            var link = store.Current[t].Install!;
            var paths = store.Paths(t, link);
            Check(paths.Data.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal),
                "fixture data must stay in the test directory (clear HALO3_DATA and ODST_DATA for these tests)");
            var cmd = Command.Play(t, link, app.Profiles[t]);
            Check(!link.Managed && link.Version == "v1.1.2" && cmd.Arguments.SequenceEqual(["--play"]) &&
                cmd.ManagedData == null && cmd.OdstProfiles == null, "linked direct play");
            Check(cmd.StartInfo().Environment[t == Title.Halo3 ? "HALO3_PROFILE_NAME" : "ODST_PROFILE_NAME"] ==
                "Player 1", "use the built-in default ID instead of hashing the literal gamertag");
            string discovered = Fixtures.Disc(temp.Folder("Existing disc", t.Key), t);
            Fixtures.Write(paths.Data, "launcher.ini", "disc_path=" + discovered + "\n");
            await app.Run(new(t, Operation.Repair), _ => { }, default);
            Check(fake.Called[^1].Arguments[0] == "--setup" && store.Current[t].Install!.Disc == discovered,
                "legacy setup refreshes the linked disc");
            if (t == Title.Odst)
            {
                Check(store.Current[t].Install!.NeedsSetup, "ODST still needs the direct play marker");
                await app.Run(new(t, Operation.Prepare), _ => { }, default);
                Check(!store.Current[t].Install!.NeedsSetup && fake.Called[^1].Arguments[0] == "--prepare",
                    "ODST can prepare the linked folder");
            }
            app.Remove(t);
            Check(File.Exists(exe), "unlink preserves files");
        }
    }
}
