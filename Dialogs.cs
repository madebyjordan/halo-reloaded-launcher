using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static HaloReloaded.Paper;
using Games = HaloReloaded.Title;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private static TextBlock Info(string text)
    {
        var block = Label(text, 21, "#B3C5D9");
        block.TextWrapping = TextWrapping.Wrap;
        block.Margin = new Thickness(0, 1, 0, 9);
        return block;
    }

    private Button Row(string text, Action action, bool accent = false, double width = 600)
    {
        var row = Surface(width, 44);
        row.At(new Border
        {
            Width = width, Height = 44, Background = Ink(accent ? "#284C7794" : "#0BABCDEF"),
            BorderBrush = Ink(accent ? Highlight : "#29475C73"), BorderThickness = new Thickness(accent ? 2 : 0, 0, 0, 0)
        }, 0, 0);
        row.At(Label(text, 23, accent ? Highlight : White, width: width - 58), 14, 8);
        row.At(Label("›", 27, Highlight), width - 26, 4);
        return Hit(text, row, () => Safely(action));
    }

    private StackPanel Panel(string title, string? intro = null, bool closable = true)
    {
        var panel = new StackPanel { Spacing = 7, Width = 600 };
        var head = Surface(600, 52);
        head.At(Label(title, 35, White, FontWeight.Bold, width: 530), 0, 1);
        if (closable) head.At(TextButton("Close", Dismiss, Gray, 21), 546, 8);
        panel.Children.Add(head);
        if (!string.IsNullOrEmpty(intro)) panel.Children.Add(Info(intro));
        return panel;
    }

    private void ShowModal(StackPanel panel)
    {
        Dismiss();
        var box = new Border
        {
            Background = Ink("#FC0E161F"), BorderBrush = Ink(Highlight), BorderThickness = new Thickness(0, 3, 0, 0),
            Padding = new Thickness(30, 24), MaxHeight = 648,
            Child = new ScrollViewer { Content = panel, Width = 620, HorizontalContentAlignment = HorizontalAlignment.Left },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        modal = new Border { Background = Ink("#BE020508"), Child = box, Focusable = true };
        canvas.IsHitTestVisible = false;
        KeyboardNavigation.SetTabNavigation(modal, KeyboardNavigationMode.Cycle);
        stage.Children.Add(modal);
        modal.Focus();
    }

    private void Dismiss()
    {
        ClearSyncPreview();
        launcherStatus = null;
        if (modal != null) stage.Children.Remove(modal);
        modal = null;
        canvas.IsHitTestVisible = true;
        canvas.Focus();
    }

    private void Message(string title, string message)
    {
        var panel = Panel(title, message);
        panel.Children.Add(Row("OK", Dismiss, true));
        ShowModal(panel);
    }

    private void ConfirmUninstall()
    {
        if (!DesktopIntegration.Available || !DesktopIntegration.Installed)
        {
            Message("Halo Reloaded", "There is no registered launcher to uninstall for this user.");
            return;
        }
        var panel = Panel("Uninstall Halo Reloaded?",
            "Remove the launcher, its shortcuts and managed game programs. " +
            (OperatingSystem.IsWindows() ? "Restore saved desktop shortcuts. " : "") +
            "Keep disc files, settings, player profiles and saves. Linked games stay installed.");
        panel.Children.Add(Row("Cancel", Dismiss));
        panel.Children.Add(Row("Uninstall", () =>
        {
            checks?.Cancel();
            CancelLauncherUpdate();
            DesktopIntegration.Uninstall();
            foreach (var t in engine.Store.Titles) engine.Remove(t);
            Close();
        }));
        ShowModal(panel);
    }

    private void Manage()
    {
        var panel = Panel("Manage games");
        foreach (var t in engine.Store.Titles)
        {
            if (State[t].Install is { } installation)
            {
                panel.Children.Add(Info(t.Name + "  ·  " + (installation.Managed ? "Installed" : "Linked") + "\n" + installation.Entry));
                panel.Children.Add(Row(t.Name + " settings and maintenance", () =>
                {
                    Dismiss();
                    Select(t, false);
                    ShowSettings();
                }));
            }
            else
            {
                panel.Children.Add(Row("Install " + t.Name, () => BeginSetup(t), true));
                panel.Children.Add(Row("Link existing " + t.Name, () => Run(() => BrowseInstall(t))));
            }
        }
        ShowModal(panel);
    }

    private void ShowImportedGames()
    {
        var panel = Panel("Welcome to Halo Reloaded",
            "You can now update linked games here. Settings, profiles and saves stay in their existing locations.");
        foreach (var t in engine.Store.Titles)
            if (State[t].Install is { } game)
                panel.Children.Add(Info(t.Name + (game.Managed ? "   ·   Installed" : "   ·   Linked") + "\n" + game.Entry));
        panel.Children.Add(Row("Continue as " + engine.Profiles.Name, Dismiss, true));
        panel.Children.Add(Row("Manage games", Manage));
        ShowModal(panel);
    }

    private void OfferExisting()
    {
        var candidates = new List<(Title title, string path)>();
        foreach (var t in engine.Store.Titles)
        {
            if (State[t].Install != null) continue;
            foreach (var path in engine.Store.Candidates(t).Distinct())
            {
                if (!File.Exists(path)) continue;
                try { engine.Store.Link(t, path); candidates.Add((t, path)); break; }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            }
        }
        if (candidates.Count == 0) return;
        var panel = Panel("Existing games found", "Link these games to play and update them here. Your original installations and saves stay in place.");
        foreach (var pair in candidates)
        {
            panel.Children.Add(Info(pair.path));
            panel.Children.Add(Row("Link " + pair.title.Name, () => LinkExisting(pair.title, pair.path), true));
        }
        if (candidates.Count > 1) panel.Children.Add(Row("Link both", () =>
        {
            foreach (var (title, path) in candidates) LinkExisting(title, path);
        }));
        panel.Children.Add(Row("Skip", Dismiss));
        ShowModal(panel);
    }

    private async Task BrowseInstall(Title title)
    {
        string? path = await Pick("Choose " + title.Name + (engine.Store.IsMac ? ".app" :
            OperatingSystem.IsWindows() ? " launcher" : " AppImage or AppRun"), false, true);
        if (path != null) LinkExisting(title, path);
    }

    private void LinkExisting(Title title, string path)
    {
        engine.Link(title, path);
        page = Page.Library;
        draft = null;
        selected = title;
        Dismiss();
        Draw();
        CheckReleases(false);
        ReadPlayers();
        CheckProfileHealth();
    }

    private void OpenGameFolder(string data, bool forge = false, string? dlc = null) => Run(async () =>
    {
        string path = dlc ?? (forge ? Path.Combine(data, "forge") : data);
        string title = dlc != null ? "Marketplace DLC" : forge ? "Forge folder" : "Data folder";
        // A linked install may live on a disconnected drive. Never recreate its data root.
        if (!Directory.Exists(data))
        {
            Message(title, "The game data folder is unavailable. Check the installation or reconnect its drive.\n" + data);
            return;
        }
        try
        {
            // A custom DLC path can point at a disconnected volume. Only create the
            // standard child folder under the existing data root.
            if (dlc != null && !Directory.Exists(path) &&
                path != Path.Combine(data, "dlc") && path != Path.Combine(data, "launcher-dlc"))
            {
                Message(title, "Reconnect your custom DLC folder and try again.\n" + path);
                return;
            }
            var folder = forge || dlc != null ? Directory.CreateDirectory(path) : new DirectoryInfo(data);
            if (await openFolder(folder)) return;
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e) || e is System.ComponentModel.Win32Exception)
        {
            Message(title, Explain(e) + "\n" + path);
            return;
        }
        Message(title, "Open this path in your file manager.\n" + path);
    });

    private void GameFolders()
    {
        if (Installed is not { } game) return;
        var t = selected;
        var paths = engine.Store.Paths(t, game);
        string? disc = engine.Store.ResolveDisc(t);
        var panel = Panel(t.Name + " folders", "Use existing files where they are. No ISO is needed if the extracted disc is complete.");
        void Open(string label, string path) => panel.Children.Add(Row(label, () => OpenGameFolder(path)));
        void Connect(string folder, bool maps)
        {
            engine.Reconnect(t, folder, maps);
            records.Clear();
            profileHealth = null;
            Draw();
            ReadPlayers(refreshBehindDialog: true);
            CheckProfileHealth();
            GameFolders();
        }
        void Browse(bool maps) => Run(async () =>
        {
            string? path = await Pick(maps ? "DLC or odst_mythic folder" : "Game disc, maps or data folder", true);
            if (path != null && !closing && selected == t && Installed == game) Connect(path, maps);
        });
        var player = engine.Profiles[t];
        panel.Children.Add(Info($"Local profile ? {player.Name}\n{player.Paths.Profiles}\nGame data\n{paths.Data}"));
        panel.Children.Add(Row("Switch profile", () => { Dismiss(); SwitchProfile(); }));
        panel.Children.Add(Info("Game disc\n" + (disc ?? "Not found. Select the folder containing default.xex and maps.")));
        if (disc != null)
        {
            if (disc != game.Disc) panel.Children.Add(Row("Use detected game disc", () => Connect(disc, false), true));
            Open("Open disc folder", disc);
        }
        panel.Children.Add(Row("Locate extracted game disc", () => Browse(false)));
        if (t == Games.Halo3)
        {
            var status = Info("Checking Disc 2 files?\n" + paths.Dlc);
            var recovery = new StackPanel { Spacing = 7 };
            panel.Children.Add(status);
            panel.Children.Add(recovery);
            Run(async () =>
            {
                var legacy = Path.Combine(engine.Store.UserData, t.UnixName);
                var (maps, total, other) = await Task.Run(() =>
                {
                    bool found = paths.HasMaps;
                    int? count = PlayerRecord.DiscTwoTotal(paths.Dlc);
                    string? alternate = null;
                    if (!found || count is not > 49)
                        alternate = GamePaths.FindDlc(paths.Data, true) ?? GamePaths.FindDlc(legacy, true)
                            ?? (found ? null : GamePaths.FindDlc(legacy));
                    return (found, count, alternate);
                });
                if (closing || selected != t || Installed != game || status.Parent != panel) return;
                status.Text = (maps ? "Disc 2 maps installed" : "Disc 2 maps not found") + "\n" + paths.Dlc +
                    (total != null ? $"\nDLC catalogue ? {total} achievements" :
                        maps ? "\nMissing or unreadable 4D5307E6.spa. Locate the complete Disc 2 folder to restore the expanded list." : "");
                if (other != null && !ProfileFiles.Paths.Equals(other, paths.Dlc))
                {
                    recovery.Children.Add(Info("Other Disc 2 folder found\n" + other));
                    recovery.Children.Add(Row("Use detected Disc 2 maps", () => Connect(other, true)));
                }
            });
            panel.Children.Add(Row("Locate installed DLC", () => Browse(true)));
            panel.Children.Add(Row("Open DLC folder", () => OpenGameFolder(paths.Data, dlc: paths.Dlc)));
        }
        Open("Open game data", paths.Data);
        Open("Open profiles", engine.Profiles[t].Paths.Profiles);
        Open("Open library", State.Root);
        panel.Children.Add(Row("Done", Dismiss));
        ShowModal(panel);
    }

    private void ShowSettings()
    {
        if (Installed is not { } game) return;
        var t = selected;
        var paths = engine.Store.Paths(t, game);
        var panel = Panel(t.Name + " settings", game.Version + (game.Managed ? "" : "  ·  Linked") +
            "  ·  " + State[t].Branch);
        var folders = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        folders.Children.Add(Row("Open data folder", () => OpenGameFolder(paths.Data), width: t == Games.Halo3 ? 296 : 600));
        if (t == Games.Halo3)
            folders.Children.Add(Row("Open Forge folder", () => OpenGameFolder(paths.Data, forge: true), width: 296));
        panel.Children.Add(folders);
        if (!engine.Store.IsMac) panel.Children.Add(Row("Game folders", GameFolders));
        if (t == Games.Halo3)
            panel.Children.Add(Row("Marketplace DLC", () =>
            {
                var dlc = Panel("Marketplace DLC", "Close Halo 3 and copy your original Halo 3 Marketplace package files (STFS) directly into this folder. Keep the files intact and restart the game.\n\n" +
                    paths.Dlc + "\n\nFor the ODST Disc 2 ISO, use the separate Disc 2 setup option.");
                dlc.Children.Add(Row("Open DLC folder", () => OpenGameFolder(paths.Data, dlc: paths.Dlc), true));
                dlc.Children.Add(Row("Back to settings", ShowSettings));
                ShowModal(dlc);
            }));
        var fields = Setting.Load(t, game);
        foreach (var group in fields.GroupBy(f => f.Group))
            panel.Children.Add(Row(group.Key, () => GroupSettings(group.Key, group.ToList(), paths.Config)));
        if (!State.Offline)
            panel.Children.Add(Row("Check for game updates", () => CheckReleases(true, t)));
        panel.Children.Add(Row("Update channel   ·   " + State[t].Branch, SelectChannel));
        if (State[t].Previous is { } old && File.Exists(old.Entry))
            panel.Children.Add(Row(old.Managed ? "Switch back to " + old.Version : "Use original game installation", () =>
            {
                var confirm = old.Managed
                    ? Panel("Switch versions?", $"Switch {t.Name} from {game.Version} to {old.Version}. Keep your current data and settings.")
                    : Panel("Use original installation?", $"Launch {t.Name} from the folder you linked instead of {game.Version}. Your account, profile and update channel stay the same.\n\n{old.Entry}");
                confirm.Children.Add(Row(old.Managed ? "Switch version" : "Use original installation", () =>
                {
                    engine.Rollback(t);
                    offers.Remove(t.Id);
                    Dismiss();
                    Draw();
                    CheckReleases(false);
                }, true));
                ShowModal(confirm);
            }));
        if (game.Managed)
        {
            if (t == Games.Halo3)
                panel.Children.Add(Row(HasMaps ? "Manage ODST Disc 2 maps" : "Add ODST Disc 2 maps", () => { BeginSetup(t); ChooseMaps(); }));
            panel.Children.Add(Row("Choose new disc source", () => BeginSetup(t)));
        }
        panel.Children.Add(Row(game.Managed ? "Repair game files" : "Open existing setup", () => ConfirmRepair(t, game)));
        panel.Children.Add(Row(game.Managed ? "Remove game" : "Unlink game", () => ConfirmRemoval(t, game)));
        ShowModal(panel);
    }

    private void ConfirmRepair(Title t, Installation game)
    {
        if (game.Managed && !t.ValidDisc(game.Disc)) { BeginSetup(t); return; }
        var confirm = Panel("Repair " + t.Name, !game.Managed ? "Use the original setup and repair tools for this linked game." :
            State.Offline ? "Rebuild prepared data with your installed tools and local disc folder." :
            "Verify a fresh copy of this version and rebuild game data. Your profiles, settings and saves stay in place.");
        confirm.Children.Add(Row(game.Managed ? "Repair" : "Open setup", () => StartSingle(new(t, Operation.Repair)), true));
        ShowModal(confirm);
    }

    private void SelectChannel()
    {
        var panel = Panel("Update channel", draft != null && engine.Store.IsMac
            ? "Choose Beta to try the latest Mac builds, including versions released before the first stable Mac installer."
            : "Choose the releases to offer for " + selected.Name + ". Installing a different version is a separate step.");
        foreach (bool beta in new[] { false, true })
            panel.Children.Add(Row(beta ? "Beta" : "Stable", () => SetBranch(selected, beta, true),
                State[selected].Beta == beta));
        ShowModal(panel);
    }

    private void ConfirmRemoval(Title t, Installation game)
    {
        string verb = game.Managed ? "Remove" : "Unlink";
        var panel = Panel($"{verb} {t.Name}?", game.Managed ?
            "Remove managed program files only. Your disc files, saves, profiles and settings stay in place."
            : "The original installation and all player data will stay where they are.");
        panel.Children.Add(Row("Cancel", Dismiss));
        panel.Children.Add(Row(verb, () =>
        {
            engine.Remove(t);
            records.Remove(t.Id);
            offers.Remove(t.Id);
            Dismiss();
            Draw();
        }));
        ShowModal(panel);
    }

    private void GroupSettings(string group, List<Setting> fields, string config)
    {
        var values = Ini.Read(config);
        var changed = new Dictionary<string, string>();
        var panel = Panel(selected.Name + "   /   " + group);
        foreach (var field in fields)
        {
            var value = values.GetValueOrDefault(field.Key, field.Default);
            var row = Surface(590, 48);
            row.At(Label(field.Label, 22, White, width: 315), 0, 10);
            ToolTip.SetTip(row, field.Help);
            if (field.Range is { } range)
            {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var initial)) initial = range.Min;
                var slider = new Slider { Minimum = range.Min, Maximum = range.Max, TickFrequency = range.Step,
                    IsSnapToTickEnabled = true, Value = initial, Width = 190, Height = 40 };
                var current = row.At(Label(value, 21, Ice, width: 75, align: TextAlignment.Right), 509, 10);
                slider.ValueChanged += (_, e) =>
                {
                    string text = e.NewValue.ToString("0.##", CultureInfo.InvariantCulture);
                    changed[field.Key] = text;
                    current.Text = text;
                };
                row.At(slider, 316, 3);
            }
            else
            {
                var combo = new ComboBox
                {
                    ItemsSource = field.Choices.Select(c => c.Label).ToList(), Width = 260,
                    SelectedIndex = Array.FindIndex(field.Choices, c => c.Value == value),
                    FontSize = 18, PlaceholderText = "Custom"
                };
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedIndex >= 0) changed[field.Key] = field.Choices[combo.SelectedIndex].Value;
                };
                row.At(combo, 324, 3);
            }
            panel.Children.Add(row);
        }
        panel.Children.Add(Row("Save changes", () => { Ini.Apply(config, changed); ShowSettings(); }, true));
        panel.Children.Add(Row("Back", ShowSettings));
        ShowModal(panel);
    }
}
