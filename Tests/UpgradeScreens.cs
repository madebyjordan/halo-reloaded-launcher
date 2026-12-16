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
    private sealed class LauncherFeed : ILauncherUpdates
    {
        public int Checks;
        public bool? Restart;
        public Task<LauncherRelease?> Check(Action<double> report, CancellationToken token)
        {
            Interlocked.Increment(ref Checks);
            token.ThrowIfCancellationRequested();
            report(.5);
            return Task.FromResult<LauncherRelease?>(new(new Version(9, 1, 0), 1234, new string('a', 64)));
        }

        public void OnExit(LauncherRelease release, bool restart)
        {
            Tests.Check(release.Version == new Version(9, 1, 0), "hand off the verified launcher release");
            Restart = restart;
        }
    }

    private static void CheckUpgradeUi()
    {
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var temp = new Temporary();
        var fresh = new LibraryStore(temp.Root);
        var jobs = new Fixtures();
        foreach (var t in Title.All)
        {
            string root = temp.Folder(t.Slug);
            foreach (var (name, value) in Fixtures.Files(t, "v1.2.3", OperatingSystem.IsWindows()))
                Fixtures.Write(root, name, value);
            string entry = Path.Combine(root, t.EntryName(OperatingSystem.IsWindows()));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(entry, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Fixtures.Write(root, "portable.txt");
            fresh.Change(t, slot => slot with { Install = fresh.Link(t, entry) });
        }
        var pair = new GameLibrary(fresh, jobs, jobs);
        pair.SelectProfile("Grey Pilot");
        LauncherWindow window = null!;
        void Refresh()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        bool Has(string label) => window.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text == label);
        Button? ButtonFor(string label) => window.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => AutomationProperties.GetName(b) == label);
        void PumpUntil(Func<bool> condition, string? target = null)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Refresh();
                if (condition()) return;
                Thread.Sleep(5);
            } while (timer.Elapsed < TimeSpan.FromSeconds(3));
            string names = string.Join(", ", window.GetVisualDescendants().OfType<Button>().Select(AutomationProperties.GetName));
            throw new InvalidOperationException($"Missing {target ?? "update state"}. Available controls include {names}");
        }
        void Press(string label)
        {
            PumpUntil(() => ButtonFor(label) != null, label);
            ButtonFor(label)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (window.IsVisible) Refresh();
        }
        void Click(string label)
        {
            PumpUntil(() => ButtonFor(label) != null, label);
            var button = ButtonFor(label)!;
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Refresh();
        }

        // Exercise actual menu and close events. The fake launcher feed never
        // contacts a service, replaces a program or launches a subprocess.
        var feed = new LauncherFeed();
        window = new LauncherWindow(pair, startup: "--upgraded", updater: feed);
        window.Show();
        PumpUntil(() => Has("Welcome to Halo Reloaded") && Has("Update ready"));
        Check(Has("Continue as " + pair.Profiles.Name) && feed.Checks == 1, "show the imported shared profile");
        Press("Continue as " + pair.Profiles.Name);
        jobs.Version = "v1.2.3";
        jobs.Lookups.Clear();
        Click("Check for Halo 3 updates");
        PumpUntil(() => Has("Game updates"));
        Check(jobs.Lookups is [(Game.Halo3, false, null)] && Has("Halo 3   ·   Stable   ·   Installed v1.2.3\nUp to date   ·   Latest v1.2.3"),
            "check button works without an outstanding offer and names the branch");
        Press("OK");
        jobs.Version = "v1.2.2";
        Click("Check for Halo 3 updates");
        PumpUntil(() => Has("Game updates"));
        Check(Has("Halo 3   ·   Stable   ·   Installed v1.2.3\nAhead of the latest published version (v1.2.2)"),
            "a private candidate is identified without offering a downgrade");
        Press("OK");
        jobs.Version = "v1.2.3";
        Press("ODST");
        jobs.Lookups.Clear();
        Check(ButtonFor("Check for Halo 3 updates") == null, "the update button follows selection");
        Click("Check for ODST updates");
        PumpUntil(() => Has("Game updates"));
        Check(jobs.Lookups is [(Game.Odst, false, null)] && feed.Checks == 1, "check ODST only and leave the launcher alone");
        Press("OK");
        Press("HALO 3");
        jobs.Version = "v1.2.4";
        Press("Menu");
        Press("Games");
        Press("Check for game updates");
        PumpUntil(() => Has("Game updates"));
        Check(Has("Update Halo 3") && Has("Update ODST"), "both linked games get actionable update results");
        Press("Update ODST");
        Press("Later");
        Press("Close Menu");
        Check(!pair.State.Odst.Install!.Managed, "declining leaves the existing link alone");
        Press("Settings");
        Check(Has("Channel   ·   Stable"), "linked game has update controls");
        Press("Check for updates");
        PumpUntil(() => Has("Game updates"));
        Check(Has("Update Halo 3") && !Has("Update ODST"), "settings checks only the selected title");
        Press("Update Halo 3");
        Press("Update");
        PumpUntil(() => !pair.Busy && Has("v1.2.4"));
        Check(pair.State.Halo3.Install!.Managed && !pair.State.Odst.Install!.Managed && jobs.Called.Count == 0,
            "update a linked game from Reloaded without executing a game");
        Press("Settings");
        Press("Use original copy");
        Check(Has("Use original copy?"), "confirm before changing copies");
        Press("Use original copy");
        Check(!pair.State.Halo3.Install!.Managed && Has("v1.2.3"), "UI can return to the original installation");
        // Hold a Stable response until after the user has changed to Beta.
        var delayed = jobs.DelayedLookup = new TaskCompletionSource<Release>();
        Click("Check for Halo 3 updates");
        PumpUntil(() => Has("Checking for updates…"));
        Press("Close");
        jobs.BetaVersion = "v1.2.2-beta.11";
        jobs.Lookups.Clear();
        Press("Menu");
        Check(ButtonFor("Halo 3 Stable") != null && ButtonFor("ODST Beta") == null, "General uses the selected title");
        Click("Halo 3 Beta");
        Check(pair.State.Halo3.Beta && !pair.State.Odst.Beta, "branch switches are independent");
        Press("Games");
        Check(ButtonFor("ODST Stable") != null && ButtonFor("Halo 3 Stable") != null, "Games lists both branches");
        Press("Close Menu");
        delayed.SetResult(new(Title.Halo3, "v1.3.5", "old-feed", 1024, null));
        Refresh();
        var saved = new LibraryStore(temp.Root).Current;
        Check(saved.Halo3.Beta && !saved.Odst.Beta && jobs.Lookups is [(Game.Halo3, true, null)] &&
            !Has("UPDATE V1.2.4") && !Has("UPDATE V1.3.5") && Has("SWITCH TO V1.2.2-BETA.11"),
            "save, recheck and ignore a delayed response from the old branch");
        Click("Switch to v1.2.2-beta.11");
        Check(Has("Switch Halo 3 to Beta?") && window.GetVisualDescendants().OfType<TextBlock>()
            .Any(b => b.Text?.Contains("older version") == true), "warn before a downgrade");
        Press("Later");
        Check(!pair.State.Halo3.Install!.Managed && pair.State.Halo3.Install.Version == "v1.2.3",
            "changing branch does not install the offered build");
        jobs.Lookups.Clear();
        Click("Check for Halo 3 updates");
        PumpUntil(() => Has("Game updates"));
        Check(jobs.Lookups is [(Game.Halo3, true, null)], "icon checks the selected Beta branch");
        Press("OK");
        Press("Settings");
        Press("Channel   ·   Beta");
        Press("Stable");
        PumpUntil(() => Has("Game updates"));
        Check(Has("UPDATE V1.2.4") && !Has("SWITCH TO V1.2.2-BETA.11") && !pair.State.Halo3.Beta,
            "game settings change the same branch and offer");
        Press("OK");
        Press("Update ready");
        Check(Has("Automatic updates   ·   On") && Has("Restart and update now"), "offer automatic update actions");
        Check(Has("Version 9.1.0 is ready to install on exit."), "identify the pending version");
        Press("Install when I exit");
        Check(feed.Restart == null, "do not interrupt the session");
        window.Close();
        Check(feed.Restart == false, "apply on normal exit without reopening");

        feed = new LauncherFeed();
        fresh.Save(fresh.Current with { AutomaticLauncherUpdates = false });
        window = new LauncherWindow(pair, updater: feed);
        window.Show();
        Press("Menu");
        Press("Help");
        Press("Launcher updates");
        Check(Has("Automatic updates   ·   Off") && feed.Checks == 0, "honor the saved automatic update setting");
        Press("Check for launcher updates");
        PumpUntil(() => Has("Restart and update now"));
        Press("Restart and update now");
        Check(feed.Restart == true && feed.Checks == 1, "manual download and explicit restart");

        feed = new LauncherFeed();
        fresh.Save(fresh.Current with { AutomaticLauncherUpdates = true });
        window = new LauncherWindow(pair, updater: feed);
        window.Show();
        PumpUntil(() => Has("Update ready"));
        Press("Menu");
        Press("Help");
        Press("Launcher updates");
        Press("Automatic updates   ·   On");
        Check(!fresh.Current.AutomaticLauncherUpdates && !Has("Update ready"), "turning automatic updates off unschedules the update");
        Press("Close");
        Press("Work offline");
        jobs.Lookups.Clear();
        Press("Close Menu");
        Check(ButtonFor("Check for Halo 3 updates") is { IsEnabled: false }, "disable the refresh button offline");
        Press("Menu");
        Press("Games");
        Click("ODST Beta");
        Check(pair.State.Odst.Beta && jobs.Lookups.Count == 0, "save a branch offline without a network request");
        Press("Help");
        Press("Launcher updates");
        Check(!Has("Check for launcher updates") && fresh.Current.Offline, "no launcher network action while offline");
        window.Close();
        Check(feed.Restart == null, "offline exit keeps the current launcher");
        Check(jobs.Called.Count == 0, "no game process during upgrades");
    }
}
