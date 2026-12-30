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
        if (page is Page.Players or Page.Profiles)
        {
            ++scoreRequest;
            scoreLabels.Clear();
            createdLabels.Clear();
            cards.Clear();
        }
        if (next == Page.Profiles)
        {
            engine.RefreshProfiles();
            profileScores.Clear();
            profileDates.Clear();
            firstSetting = 0;
        }
        page = next;
        menuNotice = null;
        Draw();
        if (next == Page.Profiles) ReadDevices();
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
            canvas.At(Hit(title, band, () => OpenPage(item)), 0, 206 + i * 78).Tag = item;
        }

        canvas.At(TextButton("GitHub", () => OpenProject(), Accent), 30, 621);
        var version = TextButton($"Launcher v{LauncherRelease.Display}", ShowLauncherUpdates, Accent);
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

    private void OpenProject(string path = "") => OpenPage(new Uri(LauncherRelease.Project + path), "GitHub");

    private void OpenPage(Uri url, string title) => Run(async () =>
    {
        if (State.Offline || !await openUri(url)) Message(title, url.GetLeftPart(UriPartial.Path));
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

    private void DrawGameTools()
    {
        Heading("Games", 201);
        int y = 270;
        foreach (var game in engine.Store.Titles)
        {
            var install = State[game].Install;
            string state = install == null ? "Not installed" : Summary(install);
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

    private void CheckInstallation()
    {
        ProfileHealth? report = null;
        ProfileWork("Checking installation", (recovery, profiles, token) =>
        {
            token.ThrowIfCancellationRequested();
            report = recovery.Inspect(profiles);
        }, () =>
        {
            string mode = State.Offline ? "Offline" : "Online mode";
            var panel = Panel("Troubleshooting", $"Halo Reloaded v{LauncherRelease.Display}   ·   {engine.Store.Platform}   ·   {mode}");
            var summary = new List<string>();
            foreach (var title in engine.Store.Titles)
            {
                var slot = State[title];
                if (slot.Install is not { } game)
                {
                    summary.Add($"{title.Name}   ·   Not installed");
                    continue;
                }
                string status = !File.Exists(game.Entry) ? "Program missing" :
                    !game.Managed ? Origin(game) : !title.ValidDisc(game.Disc) ? "Disc folder missing" :
                    game.NeedsSetup ? "Setup needed" : "Program and disc found";
                string profile = report!.ChoosePlayer ? "Choose a player" :
                    report[title].Attention ? "Profile needs attention" : "Profile checked";
                string version = HaloReloaded.Tag.Parse(game.Version) == null ? "Version unknown" : game.Version;
                summary.Add($"{title.Name}   ·   {version}   ·   {slot.Branch}\n{status}   ·   {profile}");
            }
            panel.Children.Add(Info(string.Join("\n\n", summary)));
            panel.Children.Add(Info(State.AutomaticProfileBackups ? "Automatic profile backups on" : "Automatic profile backups off"));
            panel.Children.Add(Row("Repair profile", SearchForProfiles, report!.Attention));
            foreach (var title in engine.Store.Titles)
                if (State[title].Install is { } game)
                    panel.Children.Add(Row(game.Managed ? "Repair " + title.Name : "Open " + title.Name + " setup",
                        () => ConfirmRepair(title, game)));
            if (!State.Offline) panel.Children.Add(Row("Check for game updates", () => CheckReleases(true)));
            panel.Children.Add(CopyDetails());
            panel.Children.Add(Row("Done", Dismiss));
            ShowModal(panel);
        }, refresh: false, failed: RepairFailed);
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
        Item("Troubleshooting", CheckInstallation);
        Item("About & verification", ShowVerification);
        Item("Report an issue", () => OpenProject("/issues"));
        Item("Launcher updates", ShowLauncherUpdates);
        Item(State.Offline ? "Go online" : "Work offline", ToggleOffline);
        if (DesktopIntegration.Available)
        {
            if (!DesktopIntegration.Installed || !DesktopIntegration.RunningInstalled)
                Item(DesktopIntegration.Installed ? "Update launcher and shortcuts" : "Install launcher for this user", () =>
                {
                    var warning = DesktopIntegration.Install(LauncherUpdates.CheckPackage);
                    Message("Halo Reloaded", warning ?? (OperatingSystem.IsWindows()
                        ? "Open Halo Reloaded from your desktop or Start menu."
                        : "The launcher is available from your applications menu."));
                });
            else if (OperatingSystem.IsWindows())
                Item("Repair desktop shortcut", () => Message("Halo Reloaded",
                    DesktopIntegration.Current.RepairDesktop() ?? "The Halo Reloaded shortcut is on your desktop."));
            if (DesktopIntegration.Installed) Item("Uninstall Halo Reloaded", ConfirmUninstall);
        }
        Item("Exit", Close);
    }
}
