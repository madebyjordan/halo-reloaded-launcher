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
    private static void CheckMenuUi()
    {
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Folder("state"), platform: Target.Windows);
        var fixtures = new Fixtures();
        var engine = new GameLibrary(store, fixtures, fixtures);
        engine.SelectProfile("Copper");
        string root = store.Current.Root;
        string? newRoot = null;
        Uri? opened = null;
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var window = new LauncherWindow(engine, automatic: false, picker: (_, folder, _) =>
        {
            Check(folder, "install location asks for a folder");
            return Task.FromResult(newRoot);
        }, openUri: url => { opened = url; return Task.FromResult(true); });
        window.Show();
        void Refresh()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        Button? ButtonFor(string name) => window.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => AutomationProperties.GetName(b) == name);
        void Press(string name)
        {
            var button = ButtonFor(name) ?? throw new InvalidOperationException("No menu action " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Refresh();
        }
        void Click(double x, double y)
        {
            var p = new Point(x, y);
            window.MouseMove(p);
            window.MouseDown(p, MouseButton.Left);
            window.MouseUp(p, MouseButton.Left);
            Refresh();
        }
        void Escape()
        {
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Refresh();
        }
        Refresh();
        Click(1192, 84);
        Check(ButtonFor("Close Menu") != null && ButtonFor("Halo 3 Stable") != null &&
            ButtonFor("GitHub") != null && ButtonFor("PLAY") == null, "full-screen General page");
        Click(1115, 293);
        Check(store.Current.Halo3.Beta && !store.Current.Odst.Beta, "select Beta for just Halo 3 before installation");
        Click(1118, 369);
        Check(!new LibraryStore(store.State).Current.AutomaticLauncherUpdates, "automatic updates off persists");
        Click(1064, 369);
        Check(store.Current.AutomaticLauncherUpdates, "automatic updates on");
        Click(1100, 526);
        Check(store.Current.Root == root, "cancelling library selection leaves the root untouched");
        newRoot = temp.Folder("My games");
        Press("Change install location");
        Check(new LibraryStore(store.State).Current.Root == newRoot, "save the folder chosen for future installs");
        Click(53, 634);
        Check(opened?.AbsoluteUri == LauncherRelease.Project, "GitHub opens the launcher repository");
        Click(80, 676);
        Check(ButtonFor("View releases") != null, "version links to launcher updates in a portable copy");
        Press("Credits and license");
        Check(window.GetVisualDescendants().OfType<TextBlock>().Any(t =>
            t.Text?.Contains("Copyright (c) 2026 Jordan") == true), "embedded license is available offline");
        Press("Back to launcher updates");
        Press("View releases");
        Check(opened?.AbsoluteUri == LauncherRelease.Project + "/releases", "release downloads use the launcher repo");
        Press("OK");
        Click(78, 394);
        Press("ODST Beta");
        Check(store.Current.Odst.Beta && store.Current.Halo3.Beta, "independent Games tab controls");
        Click(64, 473);
        Press("About & verification");
        Press("Game releases and public checksums");
        Check(opened?.AbsoluteUri == "https://github.com/madebyjordan/halo-3-reloaded/releases", "game release verification link");
        Press("Done");
        Press("Troubleshooting");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (ButtonFor("Repair profile") == null && DateTime.UtcNow < deadline)
        {
            Refresh();
            Thread.Sleep(5);
        }
        Check(ButtonFor("Repair profile") != null && ButtonFor("Check for game updates") != null,
            "local checks lead directly to profile recovery and update actions");
        Press("Done");
        Press("Report an issue");
        Check(opened?.AbsoluteUri == LauncherRelease.Project + "/issues", "help links to launcher issues");
        Press("Work offline");
        Press("Go online");
        Click(65, 312);
        Check(ButtonFor("Edit Copper") != null && ButtonFor("Edit Player 1") != null &&
            ButtonFor("Get code") != null && ButtonFor("Enter code") != null, "per-player actions and both sides of sync");
        Press("Edit Player 1");
        Press("Cancel");
        Check(engine.Profiles.Name == "Copper", "opening another profile never silently switches players");
        Press("Enter code");
        window.GetVisualDescendants().OfType<TextBox>().Single().Text = "123";
        Press("Connect");
        Check(ButtonFor("Connect") != null && engine.Profiles.Name == "Copper", "invalid code stays in the form");
        Press("Cancel");
        Check(ButtonFor("Repair profile") != null && ButtonFor("Restore previous backup") != null,
            "profile recovery is available directly from the Profiles page");
        Press("Switch profile");
        Check(ButtonFor("Use profile Copper") != null && ButtonFor("Create Profile") != null, "profile cards");
        Escape();
        Check(ButtonFor("Switch profile") != null, "Escape returns to Profiles");
        Press("Create Profile");
        var input = window.GetVisualDescendants().OfType<TextBox>().Single();
        input.Text = "copper";
        Press("Use profile");
        Check(engine.Profiles.Name == "Copper" && ButtonFor("Cancel") != null, "duplicate name needs correction");
        input.Text = "Silver";
        Press("Use profile");
        Check(engine.Profiles.Name == "Silver" && ButtonFor("Menu") != null, "creation selects the new account");
        Click(102, 79);
        Press("Use profile Copper");
        Check(engine.Profiles.Name == "Copper" && new LibraryStore(store.State).Current.Profile == "Copper",
            "header switches and remembers profiles");
        foreach (string player in new[] { "Green", "Red", "Blue", "Purple", "White" })
            engine.SelectProfile(player);
        Press("Menu");
        Press("Profiles");
        Press("Next");
        Check(ButtonFor("Previous") != null && ButtonFor("Edit Silver") != null, "settings paginate past three players");
        Press("Previous");
        Press("Close Menu");
        Press("Player profile");
        Check(ButtonFor("Use profile White") != null && ButtonFor("Previous") != null, "show page of active user");
        Press("Previous");
        Check(ButtonFor("Use profile Blue") != null && ButtonFor("Next") != null, "previous profile page");
        ButtonFor("Use profile Blue")!.Focus(NavigationMethod.Tab);
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Refresh();
        Check(ButtonFor("Use profile Blue") is { IsFocused: false } && ButtonFor("Next") != null,
            "arrow keys move between accounts on the visible page");
        Press("Next");
        Check(ButtonFor("Use profile White") != null, "Next always turns a page even with card focus");
        Press("Use profile White");
        Press("INSTALL HALO 3");
        Press("Menu");
        Press("Games");
        Check(ButtonFor("Install Options") != null, "setup actions also work inside the menu");
        Escape();
        Check(ButtonFor("INSTALL") != null, "closing the menu returns to the setup in progress");
        window.Close();
        Check(fixtures.Called.Count == 0 && fixtures.Lookups.Count == 0, "menu did not launch or install either game");

        void CheckFolders(Target target, Title title, bool linked = false, bool updated = false)
        {
            var library = new LibraryStore(temp.Folder($"folders-{target}-{title.Key}-{linked}-{updated}"), platform: target);
            string root = library.State;
            Fixtures.Write(root, "game");
            string original = Path.Combine(root, "Original data");
            var paths = new GamePaths(original, Path.Combine(original, title.Ini),
                Path.Combine(original, "profiles"), Path.Combine(original, "dlc"));
            var game = new Installation(Path.Combine(root, "game"), "v1.0.0", !linked || updated,
                Disc: root, LinkedPaths: linked ? paths : null);
            library.Save(library.Current.With(title, new Slot(game)) with { Selected = title.Id, Offline = true });
            var app = new GameLibrary(library, fixtures, fixtures);
            string data = app.Profiles[title].Paths.Data;
            string forge = Path.Combine(data, "forge");
            Directory.CreateDirectory(data);
            string? openedFolder = null;
            bool success = true;
            window = new LauncherWindow(app, automatic: false, openFolder: folder =>
            {
                openedFolder = folder.FullName;
                return Task.FromResult(success);
            });
            window.Show();
            Refresh();
            Press("Settings");
            if (!library.IsMac)
            {
                Press("Game folders");
                Check(ButtonFor("Locate extracted game disc") != null &&
                    (ButtonFor("Locate installed DLC") != null) == (title == Title.Halo3), "reconnect only applicable files");
                Press("Open game data");
                Check(openedFolder == data, "folder hub opens active player data");
                Press("Done");
                Press("Settings");
            }
            Press("Open data folder");
            Check(openedFolder == data && (!linked || data == original) && !Directory.Exists(forge),
                "offline settings open the game's active data folder without creating Forge");
            if (title == Title.Halo3)
            {
                Press("Marketplace DLC");
                Press("Open DLC folder");
                var dlc = library.Paths(title, game).Dlc;
                Check(openedFolder == dlc && Directory.Exists(dlc) &&
                    dlc == Path.Combine(data, linked || library.IsMac ? "dlc" : "launcher-dlc"),
                    "Marketplace folder follows the program's active DLC path");
                Press("Back to settings");
                Press("Open Forge folder");
                Check(openedFolder == forge && Directory.Exists(forge), "create and open the shared Forge folder");
                Fixtures.Write(forge, "map.blf");
                success = false;
                Press("Open Forge folder");
                Check(File.ReadAllText(Path.Combine(forge, "map.blf")) == "sample" &&
                    window.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text?.Contains(forge) == true),
                    "a failed folder launch shows the full path and preserves existing maps");
            }
            else Check(ButtonFor("Open Forge folder") == null && ButtonFor("Marketplace DLC") == null,
                "ODST only exposes its data folder");
            window.Close();
        }
        CheckFolders(Target.Windows, Title.Halo3);
        CheckFolders(Target.Windows, Title.Halo3, linked: true);
        CheckFolders(Target.Windows, Title.Halo3, linked: true, updated: true);
        CheckFolders(Target.Windows, Title.Odst);
        CheckFolders(Target.Linux, Title.Halo3);
        CheckFolders(Target.MacArm64, Title.Halo3);
    }
}
