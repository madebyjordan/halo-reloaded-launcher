using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private sealed class MacFixtures(Target host) : IPackages, IGameProcess
    {
        internal string Version = "v0.21.0-beta.31";
        internal bool Broken;
        internal bool BetaOnly;
        internal readonly List<(Title Title, bool Beta)> Checks = [];
        internal int Downloads;
        internal readonly List<Command> Calls = [];

        public Task<Release> Find(Title title, bool beta, string? exact, CancellationToken token)
        {
            Checks.Add((title, beta));
            if (BetaOnly && !beta) throw new NoStableMacGame();
            string tag = exact ?? Version;
            return Task.FromResult(new Release(title, tag, host.GameAsset(title, tag), 256, null));
        }

        public Task Fetch(Release release, string path, Action<double> report, CancellationToken token)
        {
            Check(path.EndsWith(".dmg") && release.Asset == host.GameAsset(Title.Halo3, release.Version), "Mac disk image download");
            Downloads++;
            File.WriteAllText(path, "fake disk image");
            return Task.CompletedTask;
        }

        public void Unpack(Release release, string archive, string program, Target target, CancellationToken token)
        {
            Check(target == host && File.Exists(archive), "Mac install uses the selected architecture");
            string app = Path.Combine(program, MacGame.Name);
            WriteBundle(app, target.MacArch(), release.Version);
        }

        internal static void WriteBundle(string app, string architecture, string version)
        {
            string contents = Path.Combine(app, "Contents");
            Fixtures.Write(contents, "Info.plist", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0"><dict>
                <key>CFBundleIdentifier</key><string>{MacGame.Identifier}</string>
                <key>CFBundleExecutable</key><string>Halo3Launcher</string>
                <key>CFBundlePackageType</key><string>APPL</string>
                <key>CFBundleShortVersionString</key><string>{version[1..].Split('-')[0]}</string>
                <key>Halo3ReleaseVersion</key><string>{version}</string>
                <key>Halo3Architecture</key><string>{architecture}</string>
                <key>Halo3SetupProtocol</key><integer>1</integer>
                </dict></plist>
                """);
            foreach (string part in new[] { "MacOS/Halo3Launcher", "MacOS/halo3-game", "Frameworks/libMoltenVK.dylib",
                "Resources/Tools/xiso", "Resources/Tools/shaderpack", "Resources/Tools/xex2pe", "Resources/Tools/extract-odst-dlc" })
                Fixtures.Write(contents, part);
        }

        public Task<RunResult> Run(Command cmd, Action<double, string>? progress, CancellationToken token)
        {
            Calls.Add(cmd);
            if (cmd.Arguments.FirstOrDefault() == "extract")
            {
                Check(cmd.Program.EndsWith(Path.Combine("Tools", "xiso")), "bundled Mac disc tool");
                Fixtures.Disc(cmd.Arguments[3], Title.Halo3);
            }
            else if (cmd.Mac is { Staging: { } data } env)
            {
                Check(cmd.Arguments.SequenceEqual(["--prepare"]) && !Directory.EnumerateFileSystemEntries(data).Any(),
                    "prepare-only mode in an empty private folder");
                Fixtures.Write(data, "default.pe", Version);
                Fixtures.Write(data, "disc-path", env.Disc!);
                if (!Broken) Fixtures.Write(data, MacGame.ShaderPack, Version);
                Fixtures.Write(data, "shader-preparation", "stamp");
                if (env.Maps != null)
                    foreach (string map in DiscMedia.ExtraMaps) Fixtures.Write(data, "dlc/odst_mythic/" + map);
            }
            return Task.FromResult(new RunResult(0, ""));
        }
    }

    private static void MacMetadata()
    {
        Check(Platforms.Detect(false, false, true, Architecture.Arm64) == Target.MacArm64 &&
            Platforms.Detect(false, false, true, Architecture.X64) == Target.MacIntel, "Mac runtime detection");
        Check(Target.MacArm64.LauncherAsset() == "HaloReloaded.dmg" &&
            Target.MacIntel.LauncherAsset() == Target.MacArm64.LauncherAsset(), "single universal launcher asset");
        Fails<PlatformNotSupportedException>(() => Target.MacIntel.GameAsset(Title.Odst, "v1.0.0"), "no Mac ODST package");
        string pointer = "1.4.0 210000000 " + new string('a', 64);
        Check(LauncherRelease.Parse(pointer, mac: true).Size == 210000000, "accept a dual runtime update");
        Fails<InvalidDataException>(() => LauncherRelease.Parse(pointer), "keep desktop update size limits");
        Fails<InvalidDataException>(() => LauncherRelease.Parse(pointer.Replace("210000000", "550000000"), true),
            "limit disk image size");
        object Row(string tag, string arch, bool complete = true, bool draft = false)
        {
            string asset = $"Halo3-macos-{arch}.dmg";
            return new { tag_name = tag, draft, prerelease = tag.Contains("-beta."),
                assets = new[] { new { name = asset, size = 1024 }, new { name = asset + ".sha256", size = 86 } }
                    .Take(complete ? 2 : 1) };
        }
        foreach (var target in new[] { Target.MacArm64, Target.MacIntel })
        {
            string cpu = target == Target.MacArm64 ? "arm64" : "x86_64";
            var installed = new Slot(new("x", "v0.21.0-beta.31", true), Beta: true);
            var rows = JsonSerializer.SerializeToElement(new[] { Row("v0.21.0-beta.31", cpu),
                Row("v1.0.0-beta.1", cpu), Row("v1.0.0-beta.2", cpu, draft: true) });
            var upgrade = Releases.Choose(rows, Title.Halo3, true, target);
            Check(upgrade.Version == "v1.0.0-beta.1" && upgrade.OfferedFor(installed) &&
                !upgrade.SwitchesBranch(installed) && !upgrade.OfferedFor(installed with { Beta = false }),
                $"first 1.0 beta upgrades the {cpu} beta without offering drafts or switching channels");
        }
        var json = JsonSerializer.SerializeToElement(new[] { Row("v0.21.0-beta.10", "arm64"),
            Row("v0.21.0-beta.9", "arm64"), Row("v0.21.0-beta.12", "x86_64"), Row("v0.20.0", "arm64"),
            Row("v0.22.0", "arm64", false), Row("v0.23.0", "arm64", true, true) });
        Check(Releases.Choose(json, Title.Halo3, true, Target.MacArm64).Version == "v0.21.0-beta.10", "latest usable ARM beta");
        Check(Releases.Choose(json, Title.Halo3, true, Target.MacIntel).Version == "v0.21.0-beta.12", "latest usable Intel beta");
        Check(Releases.Choose(json, Title.Halo3, false, Target.MacArm64).Version == "v0.20.0", "stable filters betas and drafts");
        Fails<NoStableMacGame>(() => Releases.Choose(json, Title.Halo3, false, Target.MacIntel), "no Linux fallback");
        using var temp = new Temporary();
        var app = temp.Folder(MacGame.Name);
        MacFixtures.WriteBundle(app, "arm64", "v0.21.0-beta.9");
        var info = MacBundles.Info(app);
        Check(MacBundles.Version(info, MacGame.Identifier, "Halo3Launcher") == "v0.21.0-beta.9", "full game version");
        Fails<InvalidDataException>(() => MacGame.Validate(app, Target.MacIntel), "wrong processor");
        Fails<InvalidDataException>(() => MacGame.Validate(app, Target.MacArm64, "v0.21.0-beta.10"), "unexpected patch level");
        info["Halo3PlaytestProfile"] = "test";
        Fails<InvalidDataException>(() => MacBundles.Version(info, MacGame.Identifier, "Halo3Launcher"), "reject playtest data roots");
        info.Remove("Halo3PlaytestProfile");
        info["CFBundleIdentifier"] = MacLauncher.Identifier;
        Fails<InvalidDataException>(() => MacBundles.Version(info, MacGame.Identifier, "Halo3Launcher"), "reject wrong app");
        var bin = Path.Combine(temp.Root, "synthetic-header");
        File.WriteAllBytes(bin, [0xcf, 0xfa, 0xed, 0xfe, 12, 0, 0, 1]);
        Check(MacBundles.HasSlice(bin, "arm64") && !MacBundles.HasSlice(bin, "x86_64"), "thin Mach-O detection");
        var fat = new byte[48];
        new byte[] { 0xca, 0xfe, 0xba, 0xbe, 0, 0, 0, 2, 1, 0, 0, 12 }.CopyTo(fat, 0);
        new byte[] { 1, 0, 0, 7 }.CopyTo(fat, 28);
        File.WriteAllBytes(bin, fat);
        Check(MacBundles.HasSlice(bin, "arm64") && MacBundles.HasSlice(bin, "x86_64"), "universal Mach-O detection");
        File.WriteAllBytes(bin, fat[..35]);
        Check(!MacBundles.HasSlice(bin, "arm64"), "reject truncated universal header");
        var launcher = temp.Folder("Halo Reloaded.app");
        Check(MacLauncher.BundlePath(Path.Combine(launcher, "Contents", "MacOS", "HaloReloaded")) == launcher &&
            MacLauncher.BundlePath(Path.Combine(launcher, "HaloReloaded")) == null, "find actual app bundle");
        Check(!MacLauncher.CanUpdate("/Volumes/Halo Reloaded/Halo Reloaded.app") &&
            !MacLauncher.CanUpdate("/private/var/folders/AppTranslocation/tmp/Halo Reloaded.app"), "read-only app locations");
    }

    // Exercise the actual installer against fresh local build outputs. The
    // launcher runs in --check-package mode and the game is never executed.
    private static void MacImages(string folder, string version)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Run this check on macOS.");
        string image = Path.Combine(folder, Platforms.Current.LauncherAsset());
        var update = LauncherRelease.Parse(File.ReadAllText(image + ".update"), mac: true);
        Check(update.Version == LauncherRelease.Current, "packaged launcher matches its update pointer");
        update.Verify(image);
        using (var temp = new Temporary())
        {
            string app = Path.Combine(temp.Folder("Incoming"), MacLauncher.AppName);
            MacBundles.CopyImage(image, app, path => MacLauncher.Verify(path, update.Version), default);
            string installed = temp.Folder("Applications", MacLauncher.AppName);
            Fixtures.Write(installed, "previous", "original");
            MacLauncher.Exchange(app, installed);
            Check(File.Exists(Path.Combine(app, "previous")), "Mac update retains the previous bundle");
            MacLauncher.Verify(installed, update.Version);
            LauncherUpdates.CheckPackage(Path.Combine(installed, "Contents", "MacOS", MacLauncher.Binary));
            MacLauncher.Exchange(app, installed);
            Check(File.ReadAllText(Path.Combine(installed, "previous")) == "original", "native Mac app rollback");
        }
        if (version == "launcher") return;
        if (Tag.Parse(version) == null) throw new ArgumentException("Specify the packaged Halo 3 release tag.");
        foreach (var target in new[] { Target.MacArm64, Target.MacIntel })
        {
            using var temp = new Temporary();
            var store = new LibraryStore(temp.Folder("Halo Reloaded"), temp.Folder("Application Support"), target);
            string name = target.GameAsset(Title.Halo3, version);
            var dmg = new FileInfo(Path.Combine(folder, name));
            using (var stream = dmg.OpenRead())
            {
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
                Check(File.ReadAllText(dmg.FullName + ".sha256").TrimEnd() == hash + "  " + name,
                    "packaged game matches its checksum");
            }
            var game = new Release(Title.Halo3, version, name, dmg.Length, null);
            string program = temp.Folder("Local Games");
            MacGame.Install(target, game, dmg.FullName, program, default);
            var linked = store.Link(Title.Halo3, Path.Combine(program, MacGame.Name));
            Check(linked.Version == version && !linked.Managed && linked.Entry == Path.Combine(program, MacGame.RelativeEntry),
                "link the copied " + target.MacArch() + " game from Finder");
            Check(Setting.Load(Title.Halo3, linked).Any(x => x.Key == "display/window_mode"),
                "load settings from the packaged game");
        }
    }

    private static async Task MacContracts()
    {
        MacMetadata();
        foreach (var target in new[] { Target.MacArm64, Target.MacIntel })
        {
            using var temp = new Temporary();
            var store = new LibraryStore(temp.Folder("Halo Reloaded"), temp.Folder("Application Support"), target);
            var fake = new MacFixtures(target);
            var engine = new GameLibrary(store, fake, fake);
            var game = Title.Halo3;
            var paths = store.Paths(game);
            string data = paths.Data;
            Check(data == Path.Combine(store.UserData, "Halo 3 macOS") && paths.Profiles == Path.Combine(data, "profiles"),
                "reuse native data location");
            Check(store.Titles.SequenceEqual([game]) && !store.Candidates(Title.Odst).Any(), "one supported title");
            store.Save(store.Current with { Selected = Game.Odst });
            Check(store.Current.Selected == Game.Halo3, "ignore stale unsupported selection");
            Fails<PlatformNotSupportedException>(() => engine.Link(Title.Odst, "ODST.app"), "reject ODST links");
            await Throws<PlatformNotSupportedException>(() => engine.Latest(Title.Odst, default), "no ODST requests");
            await Throws<PlatformNotSupportedException>(() => engine.Run(new(Title.Odst, Operation.Install), _ => {}, default),
                "reject ODST installs before any files or downloads");
            await Throws<PlatformNotSupportedException>(() => engine.Play(Title.Odst), "reject ODST play");
            Check(fake.Calls.Count == 0 && fake.Downloads == 0, "no unsupported side effects");
            var old = SeparatePlayer(game, data, Pilot);
            SeedProfile(game, old, "Mac progress");
            var save = ProfileFiles.Target(game, old, "profile/save.dat");
            engine.RefreshProfiles();
            Check(engine.Profiles.Name == Pilot && engine.Profiles.Halo3.Xuid == old.Xuid, "discover existing Mac profile");
            string image = Path.Combine(temp.Root, "Disc image.iso");
            Fixtures.Image(image, DiscKind.Halo3);
            fake.BetaOnly = true;
            await Throws<MacBetaAvailable>(() => engine.Run(new(game, Operation.Install, image), _ => {}, default),
                "offer a real beta when no Mac stable exists");
            Check(!store.Current.Halo3.Beta && fake.Downloads == 0 && fake.Calls.Count == 0, "require an explicit beta choice");
            store.Change(game, slot => slot with { Beta = true });
            await engine.Run(new(game, Operation.Install, image), _ => {}, default);
            var install = store.Current.Halo3.Install!;
            Check(install.Entry.EndsWith(MacGame.RelativeEntry) && File.Exists(Path.Combine(install.Directory, ".reloaded-files")),
                "receipt outside code-signed app");
            Check(MacGame.Disc(data) == install.Disc && File.Exists(Path.Combine(data, MacGame.ShaderPack)), "native setup outputs");
            Check(File.ReadAllText(save) == "Mac progress", "installation preserves saves");
            Check(fake.Calls.Last().StartInfo().Environment["HALO3_DISC"] == install.Disc, "pass the extracted disc to native setup");
            await engine.Play(game);
            var play = fake.Calls.Last();
            var env = play.StartInfo().Environment;
            Check(play.Arguments.Length == 0 && env["HALO3_DATA"] == data && env["HALO3_DLC"] == paths.Dlc &&
                env["HALO3_DISC"] == install.Disc && env["HALO3_NO_UPDATE"] == "1" &&
                env["HALO3_MANAGED"] == "1" && env["HALO3_PROFILE_NAME"] == Pilot, "play selects correct native account");
            var builtIn = old with { Name = PlayerProfiles.Default };
            var start = MacGame.Launch(install, builtIn).StartInfo();
            Check(!start.Environment.ContainsKey("HALO3_PROFILE_NAME"), "built-in Player 1 keeps original identity");
            var linked = MacGame.Launch(install with { Managed = false }, old, setup: true);
            Check(linked.Arguments.SequenceEqual(["--game-setup"]) &&
                !linked.StartInfo().Environment.ContainsKey("HALO3_MANAGED"), "linked setup keeps standalone management");
            if (!OperatingSystem.IsMacOS())
            {
                var link = store.Link(game, Path.Combine(install.Directory, MacGame.Name));
                Check(!link.Managed && link.Disc == install.Disc && link.Version == install.Version &&
                    link.Entry == install.Entry, "discover an installed standalone game");
            }
            fake.Version = "v0.21.0-beta.32";
            var before = fake.Calls.Count;
            await engine.Run(new(game, Operation.Update), _ => {}, default);
            Check(fake.Calls.Count == before && store.Current.Halo3.Previous == install, "no setup on program-only update");
            engine.Rollback(game);
            Check(store.Current.Halo3.Install?.Entry == install.Entry, "roll back a Mac game update");
            store.Save(store.Current with { Offline = true });
            int downloads = fake.Downloads;
            fake.Broken = true;
            await Throws<InvalidDataException>(() => engine.Run(new(game, Operation.Repair), _ => {}, default),
                "reject incomplete prepared data");
            Check(File.ReadAllText(Path.Combine(data, "default.pe")) == install.Version && File.ReadAllText(save) == "Mac progress",
                "failed setup leaves game data and saves intact");
            fake.Broken = false;
            await engine.Run(new(game, Operation.Repair), _ => {}, default);
            Check(fake.Downloads == downloads && File.ReadAllText(save) == "Mac progress", "offline repair reuses app");
            var maps = Path.Combine(temp.Root, "Optional Disc 2.iso");
            Fixtures.Image(maps, DiscKind.Mythic);
            await engine.Run(new(game, Operation.Maps, Mythic: maps), _ => {}, default);
            Check(paths.HasMaps && fake.Calls.Last().StartInfo().Environment["HALO3_ODST_DISC"] == maps,
                "Disc 2 supplies Halo 3 maps while standalone ODST remains unavailable");
            File.Delete(maps);
            await engine.Run(new(game, Operation.Repair), _ => {}, default);
            Check(paths.HasMaps && !fake.Calls.Last().StartInfo().Environment.ContainsKey("HALO3_ODST_DISC"),
                "repair keeps installed maps without original Disc 2");
            var backup = engine.Recovery.Export(engine.Profiles, Path.Combine(temp.Root, "mac.haloprofile"), default);
            Check(backup.Header.Games.Single().Game == Game.Halo3, "only back up Halo 3 on Mac");
            var desktop = new LibraryStore(temp.Folder("Desktop library"), platform: Target.Linux);
            var source = new GameLibrary(desktop, fake, fake);
            source.SelectProfile(Pilot);
            foreach (var title in Title.All) SeedProfile(title, source.Profiles[title], "imported " + title.Key);
            var both = source.Recovery.Export(source.Profiles, Path.Combine(temp.Root, "both.haloprofile"), default);
            Check(both.Header.Games.Length == 2, "two-game archive fixture");
            engine.Recovery.Restore(both, true, null, false, default);
            Check(File.ReadAllText(save) == "imported halo3" && !Directory.Exists(store.SharedProfiles),
                "restore only Halo 3 from a two-game desktop backup on Mac");
            engine.Recovery.Restore(backup, true, game, false, default);
            Check(File.ReadAllText(save) == "Mac progress", "restore original Mac progress");
            Check(engine.Recovery.SearchAccounts(default).Any(x => x.Name == Pilot && x.HasProgress(game)),
                "repair search finds the active Mac player");
            Check(!Directory.Exists(store.SharedProfiles), "no ODST profile created");
            using (var gameLock = store.LockMacGame())
                Fails<IOException>(() => store.LockMacGame(), "respect concurrent setup or play");
            engine.Remove(game);
            Check(!Directory.Exists(install.Directory) && File.Exists(save) && Directory.Exists(install.Disc),
                "remove complete bundles but keep profiles and player media");
        }
    }

    private sealed class MountedImage : ILauncherUpdates
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Detached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken CheckToken;
        public async Task<LauncherRelease?> Check(Action<double> report, CancellationToken token)
        {
            CheckToken = token;
            Started.SetResult();
            await Detached.Task;
            token.ThrowIfCancellationRequested();
            return null;
        }
        public Task DrainCancelledCheck() => Detached.Task;
        public void OnExit(LauncherRelease release, bool restart) =>
            throw new InvalidOperationException("A cancelled update cannot be installed.");
    }

    private static void MacUi()
    {
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Root, platform: Target.MacArm64);
        var fake = new MacFixtures(store.Platform);
        var input = Path.Combine(temp.Root, "Halo 3.iso");
        Fixtures.Image(input, DiscKind.Halo3);
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var window = new LauncherWindow(new GameLibrary(store, fake, fake), automatic: false,
            picker: (_, _) => Task.FromResult<string?>(input));
        void Refresh() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        Button? Button(string name) => window.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => AutomationProperties.GetName(b) == name);
        void Press(string name)
        {
            var button = Button(name) ?? throw new InvalidOperationException("Missing control " + name);
            button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Refresh();
        }
        void WaitFor(string name)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (Button(name) == null && timer.Elapsed < TimeSpan.FromSeconds(8))
            {
                Refresh();
                Thread.Sleep(5);
            }
            Check(Button(name) != null, "Mac UI reaches " + name);
        }
        window.Show();
        Refresh();
        Check(Button("INSTALL ODST") == null && window.GetVisualDescendants().OfType<TextBlock>()
            .Any(b => b.Text == "Coming to Mac later"), "ODST unavailable in Mac library");
        Press("INSTALL HALO 3");
        Press("Install Options");
        Check(Button("Also install ODST") == null, "no ODST install options");
        Press("Close");
        Press("Channel   ·   Stable");
        Press("Beta");
        Check(store.Current.Halo3.Beta && Button("Channel   ·   Beta") != null, "select Mac beta before installation");
        string first = Path.Combine(temp.Root, "Halo 3 disc.iso"), other = Path.Combine(temp.Root, "ODST disc.iso");
        Fixtures.Image(first, DiscKind.Halo3);
        Fixtures.Image(other, DiscKind.Campaign);
        var drop = window.UseFiles([other, first]);
        WaitFor("HALO 3 Selected");
        Check(drop.IsCompletedSuccessfully && !store.Current.Odst.Beta && Button("OK") == null, "keep the disc this Mac can use");
        Press("Cancel");
        Press("Menu");
        Press("Games");
        Press("Manage games");
        Check(Button("Install ODST") == null && Button("Use existing ODST") == null &&
            Button("Use existing Halo 3") != null, "Mac management only lists Halo 3");
        fake.BetaOnly = true;
        Press("Install Halo 3");
        Press("Channel   ·   Beta");
        Press("Stable");
        Press("INSTALL");
        WaitFor("Install Mac beta");
        Press("Wait for a stable release");
        Check(!store.Current.Halo3.Beta && fake.Downloads == 0, "declining the beta keeps the selection private");
        Press("INSTALL");
        WaitFor("Install Mac beta");
        Press("Install Mac beta");
        WaitFor("PLAY");
        Check(store.Current.Halo3.Beta && fake.Downloads == 1 && store.Current.Halo3.Install?.Version == fake.Version,
            "accepting installs the offered version without another disc picker");
        Press("Settings");
        Check(Button("Repair game files") != null && Button("Channel   ·   Beta") != null,
            "native Mac game management offers repair and updates");
        window.Close();
        var update = new MountedImage();
        window = new LauncherWindow(new GameLibrary(store, fake, fake), automatic: false, updater: update);
        window.Show();
        Refresh();
        fake.Checks.Clear();
        fake.Version = "v0.21.0-beta.32";
        Press("Check for Halo 3 updates");
        WaitFor("Update Halo 3");
        Check(fake.Checks.SequenceEqual([(Title.Halo3, true)]) && Button("Check for ODST updates") == null,
            "Mac refresh above Play checks only the installed game's beta branch");
        Press("OK");
        Check(Button("Update " + fake.Version) != null, "Mac shows an available beta beside refresh");
        Press("Menu");
        Check(Button("Halo 3 Beta") != null && Button("ODST Beta") == null,
            "only offer supported game branches on Mac");
        Press("Halo 3 Stable");
        Press("Games");
        Check(Button("ODST Stable") == null && Button("Halo 3 Stable") != null, "Mac game tools omit ODST");
        Press("Close Menu");
        Check(fake.Checks.SequenceEqual([(Title.Halo3, true), (Title.Halo3, false)]) &&
            Button("Update " + fake.Version) == null && fake.Downloads == 1 &&
            !new LibraryStore(temp.Root, platform: Target.MacArm64).Current.Halo3.Beta,
            "Mac saves Stable, clears a stale Beta offer and leaves the installed game in place");
        Press("Menu");
        Press("Help");
        Press("Launcher updates");
        Press("Check for launcher updates");
        Check(update.Started.Task.Wait(TimeSpan.FromSeconds(4)), "manual Mac launcher update started");
        window.Close();
        window.Close();
        Check(update.CheckToken.IsCancellationRequested && window.IsVisible && !window.IsEnabled,
            "quit cancels the check and waits for image cleanup, even after a second close");
        update.Detached.SetResult();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (window.IsVisible && timer.Elapsed < TimeSpan.FromSeconds(4))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Check(!window.IsVisible, "quit completes after detaching the update image");
    }
}
