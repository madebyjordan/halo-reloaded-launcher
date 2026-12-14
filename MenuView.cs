using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using static HaloReloaded.Paper;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private enum Page { Library, General, Profiles, Games, Help, Players }
    private static readonly Page[] MenuPages = [Page.General, Page.Profiles, Page.Games, Page.Help];
    private const string MenuBlue = "#A8C1E1";
    private Page page, pickerReturn;
    private string? menuNotice;
    private bool choosingRoot;

    private void ShowMenu() => OpenPage(Page.General);

    private void OpenPage(Page next)
    {
        if (work != null || operation != null || launching || recoveryRequired) return;
        Dismiss();
        if (page == Page.Players && next != Page.Players)
        {
            ++scoreRequest;
            scoreLabels.Clear();
            cards.Clear();
        }
        page = next;
        menuNotice = null;
        Draw();
    }

    private void CloseMenu() => OpenPage(page == Page.Players ? pickerReturn : Page.Library);

    private void ReturnToLibrary()
    {
        if (draft != null) { Dismiss(); CancelSetup(); }
        else OpenPage(Page.Library);
    }

    private void HandleMenuKeys(KeyEventArgs e)
    {
        if (page == Page.Players)
        {
            if (e.Key is Key.Left or Key.Right)
            {
                e.Handled = true;
                MoveProfileFocus(e.Key == Key.Left ? -1 : 1);
            }
            return;
        }
        if (e.Key is not (Key.Up or Key.Down)) return;
        e.Handled = true;
        int index = Array.IndexOf(MenuPages, page) + (e.Key == Key.Up ? -1 : 1);
        OpenPage(MenuPages[(index + MenuPages.Length) % MenuPages.Length]);
    }

    private void DrawMenu()
    {
        for (int i = 0; i < MenuPages.Length; ++i)
        {
            var item = MenuPages[i];
            var band = Surface(474, 71);
            if (page == item) band.At(SelectedRow(), 0, 0);
            string title = item.ToString();
            band.At(Label(title.ToUpperInvariant(), 42, page == item ? White : Accent), 30, 14);
            canvas.At(Hit(title, band, () => OpenPage(item)), 0, 206 + i * 78);
        }

        canvas.At(TextButton("GitHub", () => OpenProject(), Accent), 30, 621);
        var version = TextButton($"Launcher v{LauncherRelease.Current}", ShowLauncherUpdates, Accent);
        ToolTip.SetTip(version, "Launcher updates");
        canvas.At(version, 30, 663);
        switch (page)
        {
            case Page.General: DrawGeneral(); break;
            case Page.Profiles: DrawProfileTools(); break;
            case Page.Games: DrawGameTools(); break;
            case Page.Help: DrawHelp(); break;
        }
        if (menuNotice != null)
        {
            var notice = Label(menuNotice, 20, Highlight, width: 666);
            notice.TextWrapping = TextWrapping.Wrap;
            notice.MaxLines = 2;
            ToolTip.SetTip(notice, menuNotice);
            canvas.At(notice, 480, 645);
        }
    }

    private void OpenProject(string path = "") => Run(async () =>
    {
        var url = new Uri(LauncherRelease.Project + path);
        if (State.Offline || !await openUri(url)) Message("GitHub", url.ToString());
    });

    private void Heading(string text, int y) => canvas.At(Label(text, 42, White, width: 666), 480, y + 6);

    private void MenuButton(string name, string text, int x, int y, int width, Action action,
        bool active = false, string? tip = null)
    {
        var box = Surface(width, 50);
        bool halo = selected == HaloReloaded.Title.Halo3;
        box.At(new Border
        {
            Width = width, Height = 50, BorderBrush = Ink("#2E3639"), BorderThickness = new Thickness(1),
            Background = Ink(active ? (halo ? "#275D85" : "#72612B") : "#1C2528"),
            Child = Label(text, 20, active ? (halo ? "#D4E7FF" : "#FFF2C0") : Accent, align: TextAlignment.Center)
        }, 0, 0);
        var button = Hit(name, box, () => Safely(action));
        if (tip != null) ToolTip.SetTip(button, tip);
        AutomationProperties.SetHelpText(button, (active ? "Selected. " : "") + tip);
        canvas.At(button, x, y);
    }

    private void BranchRow(Title game, int y, string label)
    {
        var slot = State[game];
        canvas.At(Label(label, 20, MenuBlue, width: 495), 480, y + 14);
        MenuButton(game.Name + " Stable", "Stable", 999, y, 80, () => SetBranch(game, false), !slot.Beta,
            $"Offer only stable releases of {game.Name}");
        MenuButton(game.Name + " Beta", "Beta", 1079, y, 67, () => SetBranch(game, true), slot.Beta,
            $"Offer only beta builds of {game.Name}");
    }

    private void DrawGeneral()
    {
        Heading("Releases", 201);
        BranchRow(selected, 270, $"Select the update branch for {selected.Name}");
        const string tip = "Check for game updates and download launcher updates automatically. Game installs require confirmation.";
        var automatic = canvas.At(Label("Automatic Updates", 20, MenuBlue), 480, 358);
        ToolTip.SetTip(automatic, tip);
        MenuButton("Automatic updates on", "On", 1039, 344, 53, () => SetAutomatic(true),
            State.AutomaticLauncherUpdates, tip);
        MenuButton("Automatic updates off", "Off", 1092, 344, 54, () => SetAutomatic(false),
            !State.AutomaticLauncherUpdates, tip);

        Heading("Installation", 435);
        canvas.At(Label("Change install location", 20, MenuBlue), 480, 518);
        string path = draft?.Root ?? State.Root;
        var folder = Label(path, 20, MenuBlue, width: 334, align: TextAlignment.Right);
        folder.TextTrimming = TextTrimming.PathSegmentEllipsis;
        ToolTip.SetTip(folder, path);
        canvas.At(folder, 701, 518);
        MenuButton("Change install location", "Change", 1056, 504, 90, () => Run(ChangeLibrary),
            tip: "Choose where to install new game files. Existing games and saves stay in place.");
    }

    private async Task ChangeLibrary()
    {
        if (choosingRoot) return;
        choosingRoot = true;
        try
        {
            var path = await Pick("Choose a library for new game files", true);
            if (path == null || closing || page != Page.General) return;
            if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
                throw new IOException("Choose an existing installation folder.");
            path = Path.TrimEndingDirectorySeparator(path);
            engine.Store.Save(State with { Root = path });
            if (draft != null) draft.Root = path;
            menuNotice = "Install location saved. Existing games and saves stay in place.";
            Draw();
        }
        finally { choosingRoot = false; }
    }

    private void SetBranch(Title game, bool beta, bool fromDialog = false)
    {
        if (State[game].Beta == beta)
        {
            if (fromDialog) Dismiss();
            return;
        }
        engine.Store.Change(game, slot => slot with { Beta = beta });
        checks?.Cancel();
        offers.Remove(game.Id);
        if (fromDialog) Dismiss();
        bool check = !State.Offline && State[game].Install != null;
        menuNotice = check ? $"Checking {game.Name} updates…" : $"{game.Name}   ·   {State[game].Branch} saved";
        Draw();
        if (check) CheckReleases(fromDialog, game, branchChange: true);
    }

    private void SetAutomatic(bool enabled)
    {
        if (State.AutomaticLauncherUpdates == enabled) return;
        engine.Store.Save(State with { AutomaticLauncherUpdates = enabled });
        if (!enabled)
        {
            checks?.Cancel();
            CancelLauncherUpdate();
        }
        else
        {
            CheckReleases(false);
            CheckLauncher(false);
        }
        menuNotice = enabled ? "Automatic updates on" : "Automatic updates off. You can still check manually.";
        Draw();
    }

    private void ToggleOffline()
    {
        engine.Store.Save(State with { Offline = !State.Offline });
        checks?.Cancel();
        offers.Clear();
        if (State.Offline) CancelLauncherUpdate();
        menuNotice = State.Offline ? "Working offline" : "Back online";
        Draw();
        if (!State.Offline) { CheckReleases(false); CheckLauncher(false); }
    }

    private void MenuRow(string title, Action action, int y, bool accent = false) =>
        canvas.At(Row(title, action, accent, 666), 480, y);

    private void DrawProfileTools()
    {
        Heading("Profiles", 201);
        MenuRow("Switch profile", SwitchProfile, 270, true);
        MenuRow("Edit Profile", ProfileDialog, 321);
        MenuRow("Create Profile", CreateProfile, 372);
        Heading("Recovery", 435);
        MenuRow("Repair profile", SearchForProfiles, 500, profileHealth?.Attention == true);
        MenuRow("Back up now", BackUpNow, 551);
        MenuRow("Restore previous backup", BrowseBackups, 602);
    }

    private void DrawGameTools()
    {
        Heading("Games", 201);
        int y = 270;
        foreach (var game in engine.Store.Titles)
        {
            var install = State[game].Install;
            string state = install == null ? "Not installed" : install.Version + (install.Managed ? "" : "   ·   Linked");
            BranchRow(game, y, $"{game.Name}   ·   {state}");
            y += 64;
        }
        if (draft != null)
        {
            MenuRow("Install Options", InstallOptions, y, true);
            MenuRow("Return to library", CancelSetup, y + 51);
            return;
        }
        MenuRow("Manage games", Manage, y, true);
        if (!State.Offline) MenuRow("Check for game updates", () => CheckReleases(true), y + 51);
        if (Installed != null) MenuRow(selected.Name + " settings", ShowSettings, y + 102);
    }

    private void DrawHelp()
    {
        Heading("Help", 201);
        int y = 270;
        void Item(string label, Action action)
        {
            MenuRow(label, action, y);
            y += 50;
        }
        Item("Trouble signing in?", SignInHelp);
        Item("Report an issue", () => OpenProject("/issues"));
        Item("Launcher updates", ShowLauncherUpdates);
        Item(State.Offline ? "Go online" : "Work offline", ToggleOffline);
        if (DesktopIntegration.Available)
        {
            if (!DesktopIntegration.Installed || !DesktopIntegration.RunningInstalled)
                Item(DesktopIntegration.Installed ? "Update launcher shortcut and app" : "Install launcher for this user", () =>
                {
                    DesktopIntegration.Install(LauncherUpdates.CheckPackage);
                    Message("Halo Reloaded", "The launcher is available from your applications menu.");
                });
            if (DesktopIntegration.Installed) Item("Uninstall Halo Reloaded", ConfirmUninstall);
        }
        Item("Exit", Close);
    }
}
