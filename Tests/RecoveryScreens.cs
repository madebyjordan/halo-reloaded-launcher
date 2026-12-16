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
    private static void CheckRecoveryUi()
    {
        using var temp = new Temporary();
        var fixtures = new Fixtures();
        var engine = SeedBoth(temp, fixtures);
        var store = engine.Store;
        foreach (var title in Title.All)
        {
            var install = new Installation(Path.Combine(temp.Root, title.Slug), "v1.0", false, LinkedPaths: store.Paths(title));
            store.Change(title, s => s with { Install = install });
        }
        store.Save(store.Current with { Offline = true });
        engine.RefreshProfiles();
        string archive = Path.Combine(temp.Folder("External drive"), "One profile.haloprofile");
        string identity = ProfileFiles.Target(Title.Odst, engine.Profiles.Odst, "identity");
        string progress = ProfileFiles.Target(Title.Odst, engine.Profiles.Odst, "profile/save.dat");
        string sibling = ProfileFiles.Target(Title.Halo3, engine.Profiles.Halo3, "profile/save.dat");
        var source = temp.Folder("Old ODST", "userdata");
        var old = new GameProfile(Pilot, PilotId, new(source, Path.Combine(source, Title.Odst.Ini),
            Path.Combine(source, "profiles"), Path.Combine(source, "dlc")));
        SeedProfile(Title.Odst, old, "earlier progress");
        File.Delete(identity);
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var window = new LauncherWindow(engine, picker: (_, _) => Task.FromResult<string?>(source),
            profilePicker: _ => Task.FromResult<string?>(archive));
        void Refresh()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        bool Has(string text) => window.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text == text);
        IEnumerable<Button> Buttons() => window.GetVisualDescendants().OfType<Button>();
        Button? ButtonFor(string name) => Buttons().FirstOrDefault(b => AutomationProperties.GetName(b) == name);
        void WaitFor(string text)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Refresh();
                if (Has(text)) return;
                Thread.Sleep(5);
            } while (timer.Elapsed < TimeSpan.FromSeconds(5));
            var visible = string.Join(", ", Buttons().Select(AutomationProperties.GetName));
            throw new InvalidOperationException($"Missing {text}. Controls include {visible}");
        }
        void Press(string text)
        {
            if (ButtonFor(text) == null) WaitFor(text);
            var button = ButtonFor(text) ?? throw new InvalidOperationException("Missing button " + text);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Refresh();
        }
        window.Show();
        WaitFor("Recover your profile");
        Check(Has("ODST   ·   Repair available") && !File.Exists(identity), "offer repair before touching files");
        Press("Repair profile");
        WaitFor("Choose your profile");
        Check(ButtonFor("Repair as " + Pilot) != null && !Has("Choose a folder") && !File.Exists(identity),
            "repair searches without asking for a folder or writing the profile");
        Press("Repair as " + Pilot);
        WaitFor("Profile repaired");
        Check(File.Exists(identity) && Has("Undo") && Has("PLAY") && !Has("Close") && !engine.Busy,
            "one account click repairs and returns to the library");
        Press("Undo");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Refresh();
        Check(Has("Undo last recovery?") && File.Exists(identity) && !engine.Busy, "Enter alone never changes a profile");
        Press("Undo recovery");
        WaitFor("Recovery undone");
        Check(!File.Exists(identity), "undo restores the exact pre-repair state");
        Press("View profile");
        WaitFor("Switch profile");
        Check(Has("Healthy") && Has("Repair available") && Has("Automatic backups   ·   On"), "per-game health and backups");
        Press("Repair profile");
        WaitFor("Choose your profile");
        Check(Buttons().Count(b => AutomationProperties.GetName(b) == "Repair as " + Pilot) == 1,
            "live copies and multiple backups share one account button");
        Press("Repair as " + Pilot);
        WaitFor("Profile repaired");
        Press("Player profile");
        Press("Edit Profile");
        WaitFor("Back up now");
        Press("Automatic backups   ·   On");
        WaitFor("Automatic backups   ·   Off");
        Check(!store.Current.AutomaticProfileBackups, "backup toggle in the profile menu");
        Press("Back up now");
        WaitFor("Profile backed up");
        Check(engine.Recovery.List(Pilot).Count(b => !b.Header.Automatic) == 1, "manual backup with automatic copies off");
        Press("View backups");
        WaitFor("Back to profile");
        string manual = Buttons().Select(AutomationProperties.GetName).Single(n => n?.EndsWith("   ·   Manual") == true)!;
        Press(manual);
        Check(Has("Restore both games") && Has("Restore ODST only") && Has("Include control settings   ·   Off"),
            "show a restore preview and preserve global controls by default");
        File.WriteAllText(progress, "replacement");
        File.WriteAllText(sibling, "newer halo progress");
        Press("Restore ODST only");
        WaitFor("Profile restored");
        Check(File.ReadAllText(progress) == "odst" && File.ReadAllText(sibling) == "newer halo progress", "restore one game");
        Press("View profile");
        Press("Export profile");
        WaitFor("Profile exported");
        Check(File.Exists(archive), "export to a chosen file");
        Press("OK");
        File.WriteAllText(progress, "after export");
        Press("Player profile");
        Press("Edit Profile");
        Press("Import profile");
        WaitFor("Import both games");
        Check(File.ReadAllText(progress) == "after export", "import preview cannot alter progress");
        Press("Include control settings   ·   Off");
        Check(Has("Include control settings   ·   On"), "explicit control preference");
        Press("Import both games");
        Check(Has("Local progress differs") && File.ReadAllText(progress) == "after export",
            "full import asks before replacing different progress");
        Press("Back up and replace");
        WaitFor("Profile imported");
        Check(File.ReadAllText(progress) == "odst" && File.ReadAllText(sibling) == "newer halo progress", "import from the picker");
        Press("View profile");
        Press("Trouble signing in?");
        Check(Has("Check my profile") && Has("Switch profile"), "sign-in guidance and return to player selection");
        Press("Check my profile");
        Press("Restore previous backup");
        WaitFor("Back to profile");
        Press(manual);
        Press("Delete backup");
        Check(engine.Recovery.List(Pilot).Any(x => !x.Header.Automatic), "deletion requires confirmation");
        Press("Delete this backup");
        WaitFor("Back to profile");
        Check(!engine.Recovery.List(Pilot).Any(x => !x.Header.Automatic) && File.Exists(archive), "only delete the chosen local copy");
        Press("Find a profile folder");
        Press("Find ODST profile");
        WaitFor("ODST profiles");
        var row = Buttons().Select(AutomationProperties.GetName).Single(n => n?.StartsWith(Pilot + "   ·   ") == true)!;
        Press(row);
        Check(Has("Reconnect profile?") && File.ReadAllText(progress) == "odst", "confirm a previous folder before transferring");
        Press("Reconnect profile");
        WaitFor("Profile reconnected");
        Check(File.ReadAllText(progress) == "earlier progress" && File.ReadAllText(sibling) == "newer halo progress",
            "folder recovery targets one title");
        Press("Return to library");
        var stats = ProfileFiles.Target(Title.Halo3, engine.Profiles.Halo3, "profile/achievements.bin");
        var good = File.ReadAllBytes(stats);
        File.WriteAllText(stats, "malformed");
        Press("Menu");
        Press("Profiles");
        Press("Repair profile");
        WaitFor("Choose your profile");
        Press("Repair as " + Pilot);
        WaitFor("Profile repaired");
        Check(File.ReadAllBytes(stats).SequenceEqual(good) && File.ReadAllText(sibling) == "newer halo progress",
            "direct menu repair finds a backup for only the broken record");
        File.WriteAllText(stats, "malformed");
        Press("Player profile");
        Press("Edit Profile");
        Press("Repair profile");
        WaitFor("Choose your profile");
        Press("Can’t find your profile?");
        Press("More recovery options");
        Press("Use remaining Halo 3 files…");
        Check(File.Exists(stats) && Has("Continue with fewer files?"), "damaged files require explicit confirmation");
        Press("Set aside damaged records");
        WaitFor("Profile reconnected");
        Check(!File.Exists(stats) && File.ReadAllText(sibling) == "newer halo progress", "preserve the readable files from the UI");
        window.Close();
        File.WriteAllText(store.LibraryFile, "damaged");
        var reopened = new GameLibrary(new LibraryStore(temp.Root), fixtures, fixtures);
        window = new LauncherWindow(reopened);
        window.Show();
        WaitFor("Recover your library");
        Check(!Has("Close") && File.ReadAllText(store.LibraryFile) == "damaged", "ask before rebuilding library");
        Press("Recover library");
        Check(!reopened.Store.NeedsLibraryRecovery && reopened.Profiles.Name == Pilot && !reopened.Recovery.Inspect().Attention,
            "startup recovery binds both games to the saved profile");
        window.Close();
        using var fresh = new Temporary();
        var library = new LibraryStore(fresh.Root);
        foreach (var title in Title.All)
        {
            var install = new Installation(Path.Combine(fresh.Root, title.Slug), "v1.0", false, LinkedPaths: library.Paths(title));
            library.Change(title, s => s with { Install = install });
        }
        var first = new GameLibrary(library, fixtures, fixtures);
        first.SelectProfile(PlayerProfiles.Default);
        window = new LauncherWindow(first, automatic: false, picker: (_, _) =>
            throw new InvalidOperationException("Automatic recovery should never need the file picker"));
        window.Show();
        Refresh();
        Press("Menu");
        Press("Profiles");
        Press("Repair profile");
        WaitFor("No profiles found");
        Check(Has("Search again") && Has("Search another folder"), "empty search offers a retry without creating a new player");
        var oldGame = SeparatePlayer(Title.Halo3, fresh.Folder("Games", "Halo 3", "data"), Pilot);
        SeedProfile(Title.Halo3, oldGame, "prior game");
        Press("Search again");
        WaitFor("Choose your profile");
        Check(ButtonFor("Repair as " + Pilot) != null && ButtonFor("Repair as Player 1") == null &&
            first.State.Profile == PlayerProfiles.Default, "find a player on a newly connected drive before selection");
        Press("Close");
        Check(!first.Recovery.HasUndo && !Directory.Exists(library.SharedProfiles), "closing the picker changes no profiles");
        Check(Has("Close Menu") && Has("Sync Profiles") && ButtonFor("Repair profile") != null,
            "cancelling repair returns to the Profiles tab with recovery available");
        Press("Repair profile");
        WaitFor("Choose your profile");
        Press("Repair as " + Pilot);
        WaitFor("Profile repaired");
        Check(first.Profiles.Name == Pilot && first.Profiles.Odst.Xuid == PilotId &&
            ProfileIdentity.Inspect(Title.Odst, first.Profiles.Odst, false).IdentityFile &&
            File.ReadAllText(ProfileFiles.Target(Title.Halo3, first.Profiles.Halo3, "profile/save.dat")) == "prior game" &&
            !first.Recovery.Inspect().Attention && !Has("Close") && Has("PLAY"),
            "choose one player to restore Halo 3 and prepare a new ODST identity with no further steps");
        window.Close();
        Check(fixtures.Called.Count == 0, "profile menus never start a game or setup");
    }
}
