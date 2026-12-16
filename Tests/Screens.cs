using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private static void CheckProfilePicker(LibraryStore store, PlayerProfiles profiles)
    {
        // Open only the header picker. Do not select a game, save a choice, capture
        // a screenshot, start an update check or invoke any installed executable.
        var fixtures = new Fixtures();
        var engine = new GameLibrary(store, fixtures, fixtures);
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var window = new LauncherWindow(engine, automatic: false);
        window.Show();
        try
        {
            void Verify()
            {
                Dispatcher.UIThread.RunJobs();
                var header = window.GetVisualDescendants().OfType<Button>()
                    .Single(b => AutomationProperties.GetName(b) == "Player profile");
                Check(header.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text == profiles.Name),
                    "library header uses the shared name");
                header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var rows = window.GetVisualDescendants().OfType<Button>().Select(AutomationProperties.GetName).ToArray();
                Check(rows.Contains("Use profile " + profiles.Name), "picker shows the active account in the header");
                Check(rows.Contains("Create Profile") && rows.Contains("Edit Profile"),
                    "picker offers profile creation and editing");
            }
            Verify();
            foreach (var title in Title.All)
            {
                window.BeginSetup(title);
                Verify();
            }
            Check(fixtures.Called.Count == 0, "read-only profile check started no game process");
            Console.WriteLine("Profile picker verified in the saved library and both install views.");
        }
        finally { window.Close(); }
    }

    // Name a font to see the layout on a PC without Conduit.
    private static void Screens(string path, string? font = null)
    {
        Directory.CreateDirectory(path);
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Root);
        var fixtures = new Fixtures();
        var engine = new GameLibrary(store, fixtures, fixtures);
        var h3 = Title.Halo3;
        var odst = Title.Odst;
        var folder = Fixtures.Disc(temp.Folder("Halo 3 game"), h3);
        var odstFolder = Fixtures.Disc(temp.Folder("ODST campaign"), odst);
        string extra = Path.Combine(temp.Root, "Disc 2.iso");
        Fixtures.Image(extra, DiscKind.Mythic);
        engine.Run(new(h3, Operation.Install, folder, extra), _ => { }, default).GetAwaiter().GetResult();
        store.Change(h3, s => s with { Seconds = 41 * 3600 });
        engine.SelectProfile("Player One");
        // Seed the fixture before Avalonia installs the UI synchronization context.
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).SetupWithoutStarting();
        if (font != null) Paper.Font = new(font);
        var window = new LauncherWindow(engine, automatic: false);
        window.Show();

        void Frame(string name)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing software frame");
            bitmap.Save(Path.Combine(path, name + ".png"));
            Console.WriteLine("Rendered " + name);
            Check(bitmap.PixelSize == new PixelSize(1280, 720), name + " canvas");
        }
        void Click(double x, double y)
        {
            window.MouseMove(new Point(x, y));
            window.MouseDown(new Point(x, y), MouseButton.Left);
            window.MouseUp(new Point(x, y), MouseButton.Left);
            window.MouseMove(new Point(700, 120));
            Dispatcher.UIThread.RunJobs();
        }
        bool Has(string text) => window.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == text);
        void Press(string label)
        {
            var text = window.GetVisualDescendants().OfType<TextBlock>().First(x => x.Text == label);
            var button = text.GetVisualAncestors().OfType<Button>().First();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        Frame("up-to-date");
        fixtures.BetaVersion = "v0.21.0-beta.31";
        Press("Settings");
        Press("Channel   ·   Stable");
        Press("Beta");
        PumpUntil(() => Has("Game updates"));
        Press("OK");
        Frame("switch-branch");
        Check(Has("SWITCH TO V0.21.0-BETA.31"), "a long version and refresh fit in one row");
        fixtures.Version = "v1.0.1";
        Click(1192, 84);
        Frame("menu-general");
        Click(90, 312);
        Frame("menu-profiles");
        Click(90, 393);
        Frame("menu-games");
        Click(90, 471);
        Frame("menu-help");
        Press("Close Menu");
        Press("Settings");
        Press("Channel   ·   Beta");
        Press("Stable");
        PumpUntil(() => Has("Game updates"));
        Press("OK");
        Click(320, 503);
        PumpUntil(() => Has("Game updates"));
        Press("OK");
        Frame("library");
        Check(Has("INSTALL ODST") && Has("UPDATE V1.0.1"), "missing title entry and release offer");
        fixtures.PauseUpdate = true;
        Click(116, 505);
        Press("Update");
        PumpUntil(() => Has("52%"));
        Frame("updating");
        fixtures.ResumeDownload.SetResult(true);
        PumpUntil(() => Has("v1.0.1") && !engine.Busy);
        fixtures.PauseUpdate = false;
        fixtures.Version = "v0.3.3";
        Click(120, 363);
        Frame("install");
        Check(Has("Player One"), "ODST install shows the active Halo 3 profile");
        Check(Has("Install DISC 1") && Has("DISC 2 Installed") && Has("Install Options"), "ODST sees already installed maps");
        Click(1155, 628);
        Frame("options");
        Check(Has("Choose ISO") && Has("Use existing files"), "install options picker");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        store.Change(odst, s => s with { LastDisc = odstFolder });
        window.BeginSetup(odst);
        Frame("selected");
        fixtures.Pause = true;
        Click(110, 623);
        void PumpUntil(Func<bool> condition)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!condition())
            {
                limit.Token.ThrowIfCancellationRequested();
                Dispatcher.UIThread.RunJobs();
                Thread.Yield();
            }
        }
        PumpUntil(() => Has("INSTALLING... 53%"));
        Frame("installing");
        fixtures.Continue.TrySetResult(true);
        PumpUntil(() => Has("ODST") && Has("PLAY") && !engine.Busy);
        Frame("odst");
        Click(382, 321);
        Frame("settings");
        Check(Has("Repair game files"), "settings menu");
        Press("Close");
        const string copiedId = "E0000000000003CC";
        Identity(store.SharedProfiles, copiedId, "Pilot");
        EarnAchievement(odst, store.Paths(odst), copiedId);
        Click(110, 78);
        Press("Edit Profile");
        PumpUntil(() => Has("Switch profile"));
        Frame("profile-recovery");
        Press("Repair profile");
        PumpUntil(() => Has("Choose your profile"));
        var repairButtons = window.GetVisualDescendants().OfType<Button>().Select(AutomationProperties.GetName);
        Check(repairButtons.Contains("Repair as Pilot") && !repairButtons.Contains("Repair as Player 1") &&
            Has("Can’t find your profile?"), "show real account options after a search");
        Frame("repair-accounts");
        Press("Close");
        Click(110, 78);
        PumpUntil(() => Has("20"));
        Check(Has("Pilot") && Has("Player 1") && Has("PROFILES"), "ODST can discover profiles created after startup");
        Frame("profiles");
        Press("Pilot");
        PumpUntil(() => Has("Pilot") && Has("20") && Has("1 of 2"));
        Check(engine.Profiles.Odst.Xuid == copiedId, "ODST reads the copied identity's own achievements");
        Frame("shared-odst");
        Click(109, 241);
        Check(Has("Pilot") && Has("20") && !Has("1 of 2"), "shared header with separate title records");
        Frame("shared-halo3");
        Click(116, 77);
        Press("Player One");
        Click(114, 363);
        Check(Has("Player One") && !Has("20") && !Has("1 of 2"), "switching back clears stale points and achievements");
        window.Close();

        // Exercise a first-run install through the real controls. Only native file pickers,
        // the release service and the two game tools have deterministic stand-ins.
        var fresh = new LibraryStore(temp.Folder("New library"));
        var jobs = new Fixtures { Pause = true, PauseOnly = odst };
        var pair = new GameLibrary(fresh, jobs, jobs);
        var baseImage = Path.Combine(temp.Root, "Halo 3.iso");
        var campaign = Path.Combine(temp.Root, "Disc 1.iso");
        Fixtures.Image(baseImage, DiscKind.Halo3);
        Fixtures.Image(campaign, DiscKind.Campaign);
        var files = new Queue<string>([baseImage, extra, odstFolder, campaign]);
        window = new LauncherWindow(pair, automatic: false,
            picker: (_, _) => Task.FromResult<string?>(files.Dequeue()));
        window.Show();
        Frame("first-run");
        Click(120, 285);
        Check(Has("Install HALO 3") && Has("Install DISC 2"), "new Halo 3 disc picker");
        Click(480, 312);
        PumpUntil(() => Has("HALO 3 Selected"));
        Click(762, 314);
        PumpUntil(() => Has("DISC 2 Selected"));
        Click(1150, 627);
        Press("Also install ODST");
        PumpUntil(() => Has("HALO 3   +   ODST") && Has("Leave out ODST"));
        Press("Close");
        Frame("both");
        Click(117, 620);
        PumpUntil(() => fresh.Current.Halo3.Install != null && Has("INSTALLING... 53%"));
        var complete = fresh.Current.Halo3;
        Click(1021, 644);
        Check(Has("Stop installing ODST?") && pair.Busy, "Cancel asks before discarding the work");
        Press("Keep going");
        Check(Has("INSTALLING... 53%") && Has("ODST, 2 of 2   ·   Preparing") && pair.Busy, "a mistaken Cancel loses nothing");
        Click(1021, 644);
        Frame("confirm-cancel");
        Press("Stop");
        PumpUntil(() => !pair.Busy && Has("ODST cancelled"));
        Check(fresh.Paths(h3).HasMaps && fresh.Current.Odst.Install == null &&
            fresh.Current.Halo3 == complete && File.Exists(complete.Install!.Entry), "cancel second title retains first and DLC");
        Press("OK");
        Check(Has("INSTALL ODST") && Has("PLAY"), "library remains usable after cancellation");
        jobs.Pause = false;
        Click(120, 365);
        Check(Has("DISC 1 Selected") && Has(Path.GetFileName(odstFolder)), "the disc chosen before is still there");
        Click(496, 307);
        PumpUntil(() => Has("DISC 1 Selected"));
        Click(109, 625);
        PumpUntil(() => !pair.Busy && Has("ODST") && Has("PLAY"));
        Check(files.Count == 0 && fresh.Current.Odst.Install != null && fresh.Current.Halo3 == complete,
            "finish ODST later without reinstalling Halo 3");
        window.Close();
    }
}
