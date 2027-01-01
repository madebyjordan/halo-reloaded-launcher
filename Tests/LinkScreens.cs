using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    // Two actual launcher windows, two temporary libraries and the stand-in server.
    private static void CheckLinking(string? frames = null)
    {
        using var temp = new Temporary();
        var (server, player, a, b) = Pair(temp, link: false, other: Target.Linux);
        FourAchievements(a);
        foreach (var machine in new[] { a, b })
        {
            Fixtures.Write(machine.Home, "game");
            machine.App.Store.Save(machine.App.State.With(Title.Halo3,
                new Slot(new Installation(Path.Combine(machine.Home, "game"), "v1.0.0", false, LinkedPaths: machine.Player.Paths))));
            machine.App.RefreshProfiles();
        }
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var pc = new LauncherWindow(a.App, automatic: false);
        var linux = new LauncherWindow(b.App, automatic: false);

        static IEnumerable<string> Texts(LauncherWindow w) => w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "");
        static Button? Find(LauncherWindow w, string name) => w.GetVisualDescendants().OfType<Button>()
            .LastOrDefault(x => AutomationProperties.GetName(x) == name); // a dialog comes after the page behind it
        static void Refresh(LauncherWindow w)
        {
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        static void Press(LauncherWindow w, string name)
        {
            var button = Find(w, name) ?? throw new InvalidOperationException("Missing " + name + " in " + string.Join(" | ", Texts(w)));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Refresh(w);
        }
        void Until(LauncherWindow w, Func<bool> done, string why)
        {
            var waited = Stopwatch.StartNew();
            while (true)
            {
                Refresh(w);
                if (done()) { checks++; return; }
                if (waited.Elapsed.TotalSeconds > 10) throw new InvalidOperationException(why + ": " + string.Join(" | ", Texts(w)));
                Thread.Sleep(10);
            }
        }
        static bool Ready(LauncherWindow w, Computer c) => w.IsVisible && Find(w, "PLAY") is { IsEnabled: true } && c.App.Syncing.IsCompleted;
        void Frame(LauncherWindow w, string name)
        {
            if (frames == null) return;
            Directory.CreateDirectory(frames);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Refresh(w);
            using var bitmap = w.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing software frame");
            bitmap.Save(Path.Combine(frames, name + ".png"));
        }

        // First Play in a new library offers both routes without requiring a game to create the player.
        var fresh = new Computer(temp, new StandIn(), "fresh").Open();
        Fixtures.Write(fresh.Home, "game");
        fresh.App.Store.Save(fresh.App.State.With(Title.Halo3,
            new Slot(new Installation(Path.Combine(fresh.Home, "game"), "v1.0.0", false, LinkedPaths: fresh.Player.Paths))));
        fresh.App.RefreshProfiles();
        var welcome = new LauncherWindow(fresh.App, automatic: false);
        welcome.Show();
        Refresh(welcome);
        Press(welcome, "PLAY");
        Check(Find(welcome, "Recover profile") != null && Find(welcome, "Continue as Player 1") != null,
            "recover or continue with the built-in profile");
        Press(welcome, "Cancel");
        fresh.App.SelectProfile(Pilot);
        Press(welcome, "PLAY");
        Check(welcome.GetVisualDescendants().OfType<TextBox>().Single().Text == Pilot &&
            Find(welcome, "Recover profile") != null, "a restored local name without a key is offered recovery before Play");
        Press(welcome, "Sign in or create profile");
        Until(welcome, () => fresh.App.SignIn?.Name == Pilot && Ready(welcome, fresh), "the account is ready in the launcher");
        Check(fresh.Fixtures.Called.Count == 0 && fresh.App.Profiles.Odst.Name == Pilot, "no game started to claim the profile");
        welcome.Close();
        Refresh(welcome);

        foreach (var w in new[] { pc, linux })
        {
            w.Show();
            Refresh(w);
            Press(w, "Menu");
            Press(w, "Profiles");
        }
        Until(pc, () => server.Count("GET /account/v1/devices") == 1, "the machine list is not asked for");
        Refresh(pc);
#if DEBUG
        Check(Texts(pc).Contains($"Launcher v{LauncherRelease.Current}-dev"), "debug launchers show the development suffix");
#endif
        Check(Texts(pc).Contains("Your devices") && !Texts(pc).Any(t => t.Contains("local network") || t == "Windows PC") &&
            Find(pc, "Remove") == null, "one machine: no list and no description");
        Frame(pc, "profiles");
        Press(linux, "Get code");
        Check(Find(linux, "Recover profile") != null, "a new player can use the launcher without a game");
        linux.GetVisualDescendants().OfType<TextBox>().Single().Text = Pilot;
        Press(linux, "Sign in or create profile");
        Until(linux, () => Texts(linux).Any(t => t.Contains("already exists")), "a taken name offers recovery");
        Check(b.App.SignIn == null && b.App.Profiles.Name != Pilot, "no local duplicate");
        Press(linux, "Enter code");
        Check(Find(linux, "Connect") != null, "the player can enter a code immediately");
        Press(linux, "Cancel");

        void Offer()
        {
            string old = server.Code;
            Press(pc, "Get code");
            Until(pc, () => server.Code != old && Texts(pc).Contains(server.Code), "no code on screen");
            Check(pc.GetVisualDescendants().OfType<PairingQr>().Count() == 1, "one QR code alongside manual entry");
        }
        void Enter()
        {
            Press(linux, "Enter code");
            var input = linux.GetVisualDescendants().OfType<TextBox>().Single();
            input.Text = "123";
            int joins = server.Count("POST /account/v1/link/join");
            Press(linux, "Connect");
            Check(Find(linux, "Connect") != null && server.Count("POST /account/v1/link/join") == joins, "an impossible code stays in the form");
            input.Text = server.Code.ToLowerInvariant();
            Press(linux, "Connect");
            foreach (var w in new[] { pc, linux })
                Until(w, () => Texts(w).Any(t => t.Length == 6 && t.StartsWith("0") && t.All(char.IsAsciiDigit)), "no number on screen");
        }
        Offer();
        Check(Texts(pc).Any(t => t is "5:00" or "4:59"), "five minutes to approve");
        Frame(pc, "code");
        Press(pc, "Cancel");
        Until(pc, () => Find(pc, "Get code") != null, "cancel waiting");
        Check(!pc.GetVisualDescendants().OfType<PairingQr>().Any(), "cancel removes the QR code");

        Offer();
        var phone = new AccountServer(server).Join(server.Code, "android",
            AccountSignIn.Hash(AccountSignIn.NewToken()), default);
        Until(pc, () => phone.IsCompleted && Find(pc, "Approve") != null, "Android requests approval");
        Check(Texts(pc).Contains(phone.GetAwaiter().GetResult().Number) &&
            Texts(pc).Contains("Only approve if your Android device shows this number."),
            "Android pairing shows the matching number and approval prompt");
        Press(pc, "Cancel");
        Until(pc, () => Find(pc, "Get code") != null, "decline the Android request");
        Check(player.Devices.Count == 0, "a scanned code alone cannot link a device");

        Offer();
        Enter();
        string Number(LauncherWindow w) => Texts(w).Single(t => t.Length == 6 && t.All(char.IsAsciiDigit));
        Check(Number(pc) == Number(linux) && new[] { pc, linux }.All(w => Texts(w).Contains(Pilot) &&
            Texts(w).Contains("Your progress is kept on our server.")), "the same number, account and line on both");
        Check(Find(pc, "Approve") != null && Find(linux, "Approve") == null, "only the first machine approves");
        Frame(pc, "approve");
        Frame(linux, "number");
        Press(pc, "Cancel");
        Until(pc, () => Find(pc, "Get code") != null, "cancelled on the first machine");
        Until(linux, () => Texts(linux).Contains("Couldn’t link"), "and the new one is told");
        Press(linux, "OK");
        Check(player.Devices.Count == 0 && player.Saves.Count == 0 && b.App.Profiles.Name != Pilot, "nothing was linked or stored");

        Offer();
        Enter();
        server.Most = 1;
        Press(pc, "Approve");
        Until(pc, () => Texts(pc).Any(t => t.StartsWith("Too many devices.")) && Find(pc, "Approve") != null, "too many machines");
        Frame(pc, "too-many");
        server.Most = 10;
        Press(pc, "Approve");
        Until(pc, () => Find(pc, "Remove") != null, "the first machine lists both");
        Until(linux, () => Texts(linux).Contains("Windows PC"), "so does the new one");
        Check(Texts(pc).Contains("Windows PC") && Texts(pc).Contains("Linux PC") && Find(linux, "Remove") == null,
            "named by kind, with Remove only where it is allowed");
        Check(b.App.Profiles.Name == Pilot && b.Look == 1 && Texts(linux).Contains(Pilot), "the account is ready to play on the new machine");
        Until(linux, () => Texts(linux).Count(t => t == "70") >= 2, "70G in both the header and profile list before Play");
        Frame(pc, "devices-first");
        Frame(linux, "devices-new");
        player.Platform = null;
        Press(linux, "General");
        Press(linux, "Profiles");
        Until(linux, () => Texts(linux).Contains("First device"), "a machine of unknown kind still has a name");
        player.Platform = "windows";

        // Play on the PC and crash. The other has it before its game starts.
        Press(pc, "Close Menu");
        Press(linux, "Close Menu");
        a.Fixtures.Exit = 1;
        a.Fixtures.Playing = () => a.Played(2, 0, (40, 1), (41, 1));
        Press(pc, "PLAY");
        Until(pc, () => server.Count("PUT /sync/v1/settings") == 2, "progress is sent after a crash");
        byte seen = 0;
        b.Fixtures.Playing = () => seen = b.Look;
        Press(linux, "PLAY");
        Until(linux, () => seen != 0, "the game started");
        Check(seen == 2 && b.Earned(41) == 1, "the newest progress is there before the game starts");
        Until(linux, () => Ready(linux, b), "back in the launcher");

        // A server that never answers.
        server.Trouble = _ => Fault.Hang;
        seen = 0;
        var clock = Stopwatch.StartNew();
        Press(linux, "PLAY");
        Until(linux, () => seen != 0, "the game starts anyway");
        Check(clock.Elapsed.TotalSeconds is > 4 and < 7, "within 5 seconds");
        Until(linux, () => linux.IsVisible && !b.App.Syncing.IsCompleted, "back in the launcher again");
        bool gone = false;
        linux.Closed += (_, _) => gone = true;
        clock.Restart();
        linux.Close();
        Until(linux, () => gone, "the launcher closes anyway");
        Check(clock.Elapsed.TotalSeconds < 7, "within 5 seconds too");
        server.Trouble = _ => Fault.None;

        // A clean exit, then straight out of the launcher.
        a.Fixtures.Exit = 0;
        a.Fixtures.Playing = () => a.Played(3, 5, (40, 1), (41, 1));
        if (Find(pc, "Close") != null) Press(pc, "Close");
        Until(pc, () => Ready(pc, a), "ready to play");
        Press(pc, "PLAY");
        Until(pc, () => a.Look == 3 && pc.IsVisible, "played");
        bool closed = false;
        pc.Closed += (_, _) => closed = true;
        pc.Close();
        Until(pc, () => closed, "the launcher closes");
        Check(server.Count("PUT /sync/v1/settings") == 3, "after sending the last game");

        // Opening the launcher catches up. Then remove the other machine.
        b.Played(9, 0);
        Task.Run(b.Sync).Wait(); // not on the windows' own thread
        pc = new LauncherWindow(a.App);
        pc.Show();
        Until(pc, () => a.Look == 9 && Ready(pc, a), "the newest progress is there after opening the launcher");

        // A sync that can be neither finished nor undone, because the library can't be written: on opening, then on Play.
        string library = a.App.Store.LibraryFile;
        void Newer(byte look)
        {
            b.Played(look, 0);
            Task.Run(b.Sync).Wait();
            File.Move(library, library + ".away");
            Directory.CreateDirectory(library);
        }
        void Finish(byte look)
        {
            Until(pc, () => Find(pc, "Try again") != null, "the player is told");
            Check(a.App.Recovery.Interrupted && Texts(pc).Contains("Unfinished profile recovery"), "that a recovery is unfinished");
            Directory.Delete(library);
            File.Move(library + ".away", library);
            Press(pc, "Try again");
            Until(pc, () => a.Look == look && Ready(pc, a), "and can finish it without a restart");
        }
        pc.Close();
        Newer(10);
        pc = new LauncherWindow(a.App);
        pc.Show();
        Finish(10);
        Newer(11);
        bool started = false;
        a.Fixtures.Playing = () => started = true;
        Press(pc, "PLAY");
        Finish(11);
        Check(!started, "no game started on half of it");

        Press(pc, "Menu");
        Press(pc, "Profiles");
        Until(pc, () => Find(pc, "Remove") != null, "the list again");
        Press(pc, "Remove");
        Check(Texts(pc).Contains("Remove Linux PC?") && player.Devices.Count == 1, "asked first");
        Frame(pc, "remove");
        Press(pc, "Remove");
        Until(pc, () => player.Devices.Count == 0 && Texts(pc).All(t => t != "Linux PC"), "removed");
        pc.Close();
        Dispatcher.UIThread.RunJobs();
        Check(a.Fixtures.Called.Concat(b.Fixtures.Called).All(c => c.Arguments[0] is "--play" || c.Program.Contains("game")), "no real game was started");
    }
}
