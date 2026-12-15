using System.Net;
using System.Net.Sockets;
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
    // Two actual launcher windows, two temporary libraries, one loopback-only network.
    private static void CheckProfileSync(string? frames = null)
    {
        using var temp = new Temporary();
        var fixtures = new Fixtures();
        var pc = new GameLibrary(new LibraryStore(temp.Folder("PC"), platform: Target.Windows), fixtures, fixtures);
        var mac = new GameLibrary(new LibraryStore(temp.Folder("Mac"), platform: Target.MacArm64), fixtures, fixtures);
        pc.SelectProfile(Pilot);
        foreach (var title in Title.All) SeedProfile(title, pc.Profiles[title], "from " + title.Key);
        SeedScore(pc.Profiles.Halo3, 200);
        SeedScore(pc.Profiles.Odst, 5);
        pc.SelectProfile("Other");
        mac.SelectProfile(Pilot);
        SeedProfile(Title.Halo3, mac.Profiles.Halo3, "Mac original");
        SeedScore(mac.Profiles.Halo3, 200);
        string achievements = ProfileFiles.Target(Title.Halo3, mac.Profiles.Halo3, "profile/achievements.bin");
        var originalAchievements = File.ReadAllBytes(achievements);
        string save = ProfileFiles.Target(Title.Halo3, mac.Profiles.Halo3, "profile/save.dat");
        string account = Path.Combine(mac.Profiles.Halo3.Paths.Data, "live_account.json");
        File.WriteAllText(account, "keep local sign-in");
        mac.SelectProfile(PlayerProfiles.Default);
        using var reserve = new TcpListener(IPAddress.Loopback, 0);
        reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        reserve.Stop();
        ProfileNetwork Network() => new(port);
        Check(!Network().Local(IPAddress.Parse("192.168.0.1")), "fixture accepts loopback only");
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var source = new LauncherWindow(pc, automatic: false) { SyncNetwork = Network };
        var target = new LauncherWindow(mac, automatic: false) { SyncNetwork = Network };
        void Frame(string name)
        {
            if (frames == null) return;
            Directory.CreateDirectory(frames);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Refresh(source);
            using var bitmap = source.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing software frame");
            bitmap.Save(Path.Combine(frames, name + ".png"));
        }
        static IEnumerable<string> Texts(LauncherWindow w) =>
            w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "");
        static Button? Find(LauncherWindow w, string name) => w.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => AutomationProperties.GetName(b) == name);
        static void Refresh(LauncherWindow w)
        {
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        static void Press(LauncherWindow w, string name)
        {
            var button = Find(w, name) ?? throw new InvalidOperationException("Missing sync control " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Refresh(w);
        }
        void Until(LauncherWindow w, Func<bool> done, string why)
        {
            while (true)
            {
                Refresh(w);
                if (done()) return;
                if (timeout.IsCancellationRequested || Texts(w).Contains("Couldn’t sync profile"))
                    throw new InvalidOperationException(why + " " + string.Join(" | ", Texts(w).TakeLast(6)));
                Thread.Sleep(15);
            }
        }
        foreach (var w in new[] { source, target })
        {
            w.Show();
            Refresh(w);
            Press(w, "Menu");
            Press(w, "Profiles");
        }
        bool Staged(GameLibrary library) => Directory.Exists(library.Store.RecoveryFolder) &&
            Directory.EnumerateFiles(library.Store.RecoveryFolder, "sync-*.haloprofile").Any();
        string Offer()
        {
            Press(source, "Get code");
            Press(source, "Send " + Pilot);
            Until(source, () => Texts(source).Any(ProfileSync.Valid), "no access code");
            return Texts(source).Single(ProfileSync.Valid);
        }
        void Connect(string pin)
        {
            Press(target, "Enter code");
            target.GetVisualDescendants().OfType<TextBox>().Single().Text = pin.ToLowerInvariant();
            Press(target, "Connect");
        }
        void Match(string pin)
        {
            Connect(pin);
            Until(source, () => Find(source, "Decline") != null, "no verification prompt");
            string match = Texts(source).Single(s => s.Length == 6 && s.All(char.IsAsciiDigit));
            Until(target, () => Texts(target).Any(t => t.EndsWith("  " + match)), "unmatched approval number");
            Check(!Staged(pc) && !Staged(mac), "approval precedes export and receipt");
        }
        void Review()
        {
            Match(Offer());
            Press(source, "Numbers match · Send profile");
            Until(target, () => Find(target, "Import Halo 3 only") != null, "no import preview");
            Until(source, () => Find(source, "Get code") != null, "source did not finish");
            var archive = ProfileArchive.Read(Directory.GetFiles(mac.Store.RecoveryFolder, "sync-*.haloprofile").Single(), true);
            Check(archive.Header.Name == Pilot && archive.Header.Games.Single().Game == Game.Halo3 &&
                archive.Header.Files.All(f => !f.Name.Contains("live_account")), "Mac receives selected Halo 3 data only");
            Check(archive.Header.Scores?.Total == 205 && Texts(target).Any(t => t.Contains("205G") && t.Contains("ODST  5G")),
                "matching achievement IDs in different titles are shown separately");
            Check(pc.Profiles.Name == "Other" && mac.Profiles.Name == PlayerProfiles.Default &&
                File.ReadAllText(save) == "Mac original" && !Staged(pc), "preview leaves both devices unchanged");
        }

        Frame("menu-profiles");
        var first = Offer();
        Frame("sync-code");
        Check(Texts(source).Any(t => t is "5:00" or "4:59"), "five minutes to approve");
        Press(source, "Cancel");
        Until(source, () => Find(source, "Get code") != null, "cancel waiting");
        string next = Offer();
        Check(first != next, "each offer gets a new certificate and code");
        Connect(first);
        Until(target, () => Texts(target).Contains("Couldn’t sync profile"), "stale code not rejected");
        Press(target, "OK");
        Check(Find(source, "Decline") == null && !Staged(pc), "incorrect pin cannot trigger a transfer");
        Match(next);
        Press(source, "Decline");
        Until(source, () => Find(source, "Get code") != null, "declined offer");
        Until(target, () => Texts(target).Contains("Couldn’t sync profile"), "decline result missing");
        Press(target, "OK");
        Check(!Staged(pc) && !Staged(mac), "declined pairing shares nothing");
        Review();
        Press(target, "Include control settings   ·   Off");
        Press(target, "Cancel");
        Check(!Staged(mac) && File.ReadAllText(save) == "Mac original", "cancel discards verified file");
        Check(mac.State.Score(Pilot).Total == null, "preview and cancel never import a score");
        Review();
        Press(target, "Update gamerscore only");
        Until(target, () => Texts(target).Contains("Gamerscore updated"), "no score-only confirmation");
        Check(mac.Profiles.Name == PlayerProfiles.Default && mac.State.Score(PlayerProfiles.Default).Total == null &&
            mac.State.Score(Pilot).Total == 205 && File.ReadAllText(save) == "Mac original" &&
            originalAchievements.SequenceEqual(File.ReadAllBytes(achievements)) && !mac.Recovery.HasUndo && !Staged(mac),
            "score-only sync leaves selected profile, native files and recovery state alone");
        Press(target, "OK");
        Until(target, () => Texts(target).Contains("205"), "synced score missing on Profiles page");
        Review();
        Press(target, "Import Halo 3 only");
        Check(Find(target, "Keep local progress") != null && File.ReadAllText(save) == "Mac original",
            "differing progress is never silently overwritten");
        Press(target, "Review import");
        Press(target, "Import Halo 3 only");
        Press(target, "Back up and replace");
        Until(target, () => Texts(target).Contains("Profile imported"), "import did not complete");
        Check(mac.Profiles.Name == Pilot && mac.Profiles.Halo3.Xuid == PilotId &&
            File.ReadAllText(save) == "from halo3", "Mac selects transferred PC identity and progress");
        Check(File.ReadAllText(account) == "keep local sign-in" && !Directory.Exists(mac.Store.SharedProfiles),
            "Mac sign-in and unsupported title stay untouched");
        Check(!Staged(mac) && mac.Recovery.HasUndo && mac.Recovery.List(Pilot).Any(x => x.Header.Reason == BackupReason.BeforeImport),
            "cleanup and safety backup on success");
        Check(new LibraryStore(mac.Store.State, platform: Target.MacArm64).LoadProfiles().Name == Pilot,
            "Mac selection survives restart");
        Press(target, "Return to library");
        Until(target, () => Texts(target).Contains("205"), "library score missing after repeat import");
        Press(target, "Player profile");
        Until(target, () => Find(target, "Use profile " + Pilot)!.GetVisualDescendants()
            .OfType<TextBlock>().Any(t => t.Text == "205"), "picker score incorrect");
        Check(mac.State.Score(Pilot).Total == 205, "repeat import counts each unlock once");
        source.Close();
        target.Close();
        Check(fixtures.Called.Count == 0, "sync started no games");
    }
}
