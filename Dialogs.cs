using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
        // An arrow means there is another step. Buttons that only close the dialog have none.
        bool closes = text is "OK" or "Cancel" or "Done" or "Later" or "Skip" or "Exit" or "Keep going" or "Copy details" ||
            text.StartsWith("Back to") || text.StartsWith("Stop");
        row.At(Label(text, 23, accent ? Highlight : White, width: width - (closes ? 28 : 58)), 14, 8);
        if (!closes) row.At(Label("›", 27, Highlight), width - 26, 4);
        var button = Hit(text, row, () => Safely(action));
        button.Classes.Add("action-row");
        return button;
    }

    // Enter presses this button as soon as the dialog opens. Keep it to actions that are safe to press
    // by accident. Never use it where a profile or save is replaced, removed or sent to another device.
    private static Button OnEnter(Button button)
    {
        button.Classes.Add(EnterAction);
        return button;
    }

    private static StackPanel Side(Control left, Control right) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8, Children = { left, right }
    };

    private static TextBlock RowText(Button row) => ((Canvas)row.Content!).Children.OfType<TextBlock>().First();

    // Space groups related rows. The rows name themselves.
    private static Control Gap() => new Border { Height = 9 };

    private StackPanel Panel(string title, string? intro = null, bool closable = true, Action? back = null)
    {
        var panel = new StackPanel { Spacing = 7, Width = 600, Tag = back };
        var head = Surface(600, 52);
        head.At(Label(title, 35, White, FontWeight.Bold, width: closable ? 497 : 590), 0, 1);
        if (closable)
        {
            var leave = head.Within(TextButton(back == null ? "Close" : "Back", Leave, Gray, 21), 546, 8, 600);
            leave.Classes.Add(LeaveAction);
        }
        panel.Children.Add(head);
        if (!string.IsNullOrEmpty(intro)) panel.Children.Add(Info(intro));
        return panel;
    }

    private const string EnterAction = "enter", LeaveAction = "leave";
    private Action? modalBack, keepEdits;
    // A dialog that asks for files accepts them dropped on it. Other questions must be answered first.
    private bool modalTakesFiles;
    private Title? filesFor;

    private void ShowModal(StackPanel panel, bool takesFiles = false)
    {
        Dismiss(replacing: true);
        modalTakesFiles = takesFiles;
        modalBack = panel.Tag as Action;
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
        // The rows join the window on the first layout. Nothing inside can take focus before that.
        UpdateLayout();
        if (panel.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains(EnterAction)) is not { } button ||
            !button.Focus()) modal.Focus();
        RefreshController();
    }

    private void Dismiss() => Dismiss(replacing: false);

    private void Dismiss(bool replacing)
    {
        launcherStatus = null;
        modalBack = null;
        modalTakesFiles = false;
        filesFor = null;
        bool wasOpen = modal != null;
        ClosePadKeyboard();
        if (modal != null) stage.Children.Remove(modal);
        modal = null;
        canvas.IsHitTestVisible = true;
        canvas.Focus();
        KeepEdits();
        if (wasOpen && !replacing) RefreshController();
    }

    // Escape and the top-right button return to the previous dialog when there is one.
    private void Leave()
    {
        var next = modalBack ?? Dismiss;
        Run(() => { next(); return Task.CompletedTask; }, keepEdits == null ? "Something went wrong" : NotSaved);
    }

    private const string NotSaved = "Settings weren’t saved";

    private void KeepEdits()
    {
        var save = keepEdits;
        keepEdits = null;
        save?.Invoke();
    }

    private bool MoveDialogFocus(bool down)
    {
        var stops = modal!.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible && c.IsEffectivelyEnabled &&
            (c is ComboBox or Slider or TextBox || c is Button b && b.Focusable && AutomationProperties.GetName(b) != null)).ToArray();
        if (stops.Length == 0) return false;
        int at = Array.FindIndex(stops, c => c.IsFocused);
        // Close or Back comes first. Start on the first row instead.
        int first = Math.Max(0, Array.FindIndex(stops, c => !c.Classes.Contains(LeaveAction)));
        int next = at < 0 ? (down ? first : stops.Length - 1) : at + (down ? 1 : -1);
        stops[(next + stops.Length) % stops.Length].Focus(NavigationMethod.Tab);
        return true;
    }

    private void Message(string title, string message)
    {
        var panel = Panel(title, message, closable: false);
        panel.Children.Add(OnEnter(Row("OK", Dismiss, true)));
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
            "Keep disc files, settings, player profiles and saves. Your own copies of the games stay installed.");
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

    // "Linked" reads as account linking. Say where the program came from instead.
    private static string Origin(Installation game) => game.Managed ? "Installed here" : "Your own copy";
    private static bool VersionKnown(Installation game) => HaloReloaded.Tag.Parse(game.Version) != null;
    private static string VersionName(Installation game) => VersionKnown(game) ? game.Version : "Unknown version";

    // Only what sets this copy apart. A normal installation needs no description.
    private static string Summary(Installation game) => string.Join("   ·   ",
        new[] { VersionKnown(game) ? game.Version : null, game.Managed ? null : Origin(game) }.OfType<string>());

    private void Manage()
    {
        var panel = Panel("Manage games");
        foreach (var t in engine.Store.Titles)
        {
            if (State[t].Install is { } installation)
            {
                panel.Children.Add(Row(t.Name + " settings", () =>
                {
                    Dismiss();
                    Select(t, false);
                    ShowSettings();
                }));
            }
            else
            {
                panel.Children.Add(Row("Install " + t.Name, () => BeginSetup(t), true));
                panel.Children.Add(Row("Use existing " + t.Name, () => UseExisting(t)));
            }
        }
        ShowModal(panel);
    }

    private void ShowImportedGames()
    {
        var panel = Panel("Welcome to Halo Reloaded",
            "Your settings, profiles and saves stay where they are.", closable: false);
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
        var panel = Panel(candidates.Count == 1 ? candidates[0].title.Name + " is already on this computer" :
            "Your games are already on this computer",
            "Nothing is moved or copied.", closable: false);
        if (candidates.Count > 1) panel.Children.Add(Row("Add both games", () =>
        {
            foreach (var (title, path) in candidates) LinkExisting(title, path);
        }, true));
        foreach (var pair in candidates)
        {
            panel.Children.Add(Row("Add " + pair.title.Name, () => LinkExisting(pair.title, pair.path), candidates.Count == 1));
            panel.Children.Add(Info(pair.path));
        }
        panel.Children.Add(Row("Skip", Dismiss));
        ShowModal(panel);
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

    private static Button SmallButton(string name, string text, Action action) => Hit(name, new Border
    {
        Width = 84, Height = 36, Background = Ink("#1C2528"), BorderBrush = Ink("#3C474C"),
        BorderThickness = new Thickness(1), Child = Label(text, 18, MenuBlue, align: TextAlignment.Center)
    }, action);

    // One line per thing the game reads: what it is, whether it is there, and where.
    private static Control FileCard(string name, string? path, bool good, string? note, params Button[] buttons)
    {
        bool located = !string.IsNullOrEmpty(path);
        double height = located ? 66 : 48;
        var view = Surface(600, height);
        view.At(new Border { Width = 600, Height = height, Background = Ink("#0BABCDEF") }, 0, 0);
        var title = view.At(Label(name, 22), 14, located ? 7 : 10);
        double right = 592;
        foreach (var button in buttons.Reverse())
        {
            view.At(button, right -= Breadth(button), (height - 36) / 2);
            right -= 7;
        }
        double after = 28 + Breadth(title);
        if (good) view.At(Tick("#AFD8BB"), after, located ? 14 : 17);
        else if (note != null)
        {
            bool problem = note is Missing or Incomplete;
            view.At(Label(note, 19, problem ? AttentionColor : "#B3C5D9", width: Math.Max(40, right - after)), after, located ? 9 : 12);
        }
        if (located)
        {
            var location = view.At(Label(path!, 17, "#8095A8", width: right - 14), 14, 36);
            location.TextTrimming = TextTrimming.PathSegmentEllipsis;
            ToolTip.SetTip(location, path);
        }
        AutomationProperties.SetName(view, string.Join(". ", new[] { name, good ? "Found" : note, path }.OfType<string>()));
        return view;
    }

    private const string Missing = "Missing", Incomplete = "Some achievements missing";

    private void Connect(Title t, string folder, bool maps)
    {
        bool overview = filesFor == t;
        engine.Reconnect(t, folder, maps);
        records.Clear();
        profileHealth = null;
        Dismiss();
        Draw();
        ReadPlayers(refreshBehindDialog: true);
        CheckProfileHealth();
        if (overview) GameFolders();
    }

    private void GameFolders()
    {
        if (Installed is not { } game) return;
        var t = selected;
        string? disc = engine.Reclaim(t);
        game = Installed;
        var paths = engine.Store.Paths(t, game);
        var panel = Panel(t.Name + " files", back: ShowSettings);
        bool Current(Control view) => !closing && selected == t && Installed == game && view.Parent == panel;
        Button Open(string name, string path) => SmallButton(name, "Open", () => OpenGameFolder(path));

        var locate = SmallButton("Locate extracted game disc", disc == null ? "Folder" : "Change", () => ChooseFiles(t, true));
        panel.Children.Add(FileCard("Game disc", disc ?? game.Disc, disc != null, Missing, disc != null ? [Open("Open disc folder", disc), locate] :
            game.Managed ? [locate, SmallButton("Choose game disc ISO", "ISO", () => ChooseFiles(t, false))] : [locate]));

        if (t == Games.Halo3)
        {
            Button OpenMaps() => SmallButton("Open DLC folder", "Open", () => OpenGameFolder(paths.Data, dlc: paths.Dlc));
            Button Find(string text) => SmallButton("Locate installed DLC", text, FindMaps);
            void Add() { BeginSetup(t); PickMaps(); }
            var extra = FileCard("Disc 2 maps", paths.Dlc, false, null, OpenMaps(), Find("Change"));
            panel.Children.Add(extra);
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
                    return (found, count, ProfileFiles.Paths.Equals(alternate, paths.Dlc) ? null : alternate);
                });
                if (!Current(extra)) return;
                Button Use(string text) => SmallButton("Use detected Disc 2 maps", text, () => Connect(t, other!, true));
                var card = maps && total != null ? FileCard("Disc 2 maps", paths.Dlc, true, null, OpenMaps(), Find("Change")) :
                    maps ? FileCard("Disc 2 maps", paths.Dlc, false, Incomplete, OpenMaps(), other != null ? Use("Fix") :
                        game.Managed ? SmallButton("Choose Disc 2 ISO", "Fix", Add) : Find("Change")) :
                    other != null ? FileCard("Disc 2 maps", other, false, "Found", Use("Use")) :
                    FileCard("Disc 2 maps", null, false, "Optional", game.Managed
                        ? [Find("Find"), SmallButton("Choose Disc 2 ISO", "Add", Add)] : [Find("Find")]);
                if (maps && total == null) ToolTip.SetTip(card, "4D5307E6.spa is missing. Add the maps again from the complete Disc 2.");
                panel.Children[panel.Children.IndexOf(extra)] = card;
            });
        }
        var player = engine.Profiles[t];
        panel.Children.Add(FileCard("Profile", player.Paths.Profiles, false, player.Name, Open("Open profiles", player.Paths.Profiles),
            SmallButton("Switch profile", "Switch", () => { Dismiss(); SwitchProfile(); })));
        panel.Children.Add(FileCard("Game data", paths.Data, false, null, Open("Open game data", paths.Data)));
        ShowModal(panel, takesFiles: true);
        filesFor = t;

        void FindMaps() => Run(async () =>
        {
            string? path = await Pick("DLC or odst_mythic folder", true);
            if (path == null || closing || selected != t || Installed != game) return;
            // Maps in the installed layout are used where they are. A raw Disc 2 has to be imported.
            if (GamePaths.FindDlc(path) != null || GamePaths.HasMarketplacePackages(path)) Connect(t, path, true);
            else await UseFiles([path]);
        }, "Those aren’t the Disc 2 maps");
    }

    private void ChooseFiles(Title t, bool folder) => Run(async () =>
    {
        string? path = await Pick(t.Media + (folder ? " folder" : " ISO"), folder);
        if (path != null && !closing && selected == t) await UseFiles([path]);
    }, WrongDisc);

    private void DiscMissing(Title t, Action? back = null)
    {
        var panel = Panel(t.Name + " files missing", State[t].Install?.Disc, back: back);
        panel.Children.Add(Row("Choose folder", () => ChooseFiles(t, true), true));
        panel.Children.Add(Row("Choose ISO", () => ChooseFiles(t, false)));
        ShowModal(panel, takesFiles: true);
    }

    private void ShowSettings()
    {
        if (Installed is not { } game) return;
        var t = selected;
        bool halo = t == Games.Halo3;
        var paths = engine.Store.Paths(t, game);
        var panel = Panel(t.Name + " settings", Summary(game));
        void Rows(params (string Text, Action Open)[] rows)
        {
            foreach (var pair in rows.Chunk(2))
                // A long beta version needs the full width.
                if (pair.Length == 2 && pair.All(p => p.Text.Length <= 22))
                    panel.Children.Add(Pair(pair[0].Text, pair[0].Open, pair[1].Text, pair[1].Open));
                else
                    foreach (var (text, open) in pair) panel.Children.Add(Row(text, open));
            panel.Children.Add(Gap());
        }

        Rows(Setting.Load(t, game).GroupBy(f => f.Group).Select(group =>
            (group.Key, (Action)(() => GroupSettings(group.Key, group.ToList(), paths.Config)))).ToArray());

        var updates = new List<(string, Action)>();
        if (!State.Offline) updates.Add(("Check for updates", () => CheckReleases(true, t)));
        updates.Add(("Channel   ·   " + State[t].Branch, () => SelectChannel(ShowSettings)));
        if (State[t].Previous is { } old && File.Exists(old.Entry) && !(old.Managed && game.Managed && old.Version == game.Version))
            updates.Add((old.Managed ? "Return to " + old.Version : "Use original copy", () =>
            {
                var confirm = old.Managed
                    ? Panel("Switch versions?", $"{game.Version}   →   {old.Version}", back: ShowSettings)
                    : Panel("Use original copy?", old.Entry, back: ShowSettings);
                confirm.Children.Add(Row(old.Managed ? "Switch version" : "Use original copy", () =>
                {
                    engine.Rollback(t);
                    offers.Remove(t.Id);
                    Dismiss();
                    Draw();
                    CheckReleases(false);
                }, true));
                ShowModal(confirm);
            }));
        Rows(updates.ToArray());

        var files = new List<(string, Action)>();
        // Mac has no file overview, so it keeps direct routes to the same places.
        if (!engine.Store.IsMac) files.Add(("Game files", GameFolders));
        files.Add((game.Managed ? "Repair game files" : "Open its setup", () => ConfirmRepair(t, game, ShowSettings)));
        if (engine.Store.IsMac) files.Add(("Open data folder", () => OpenGameFolder(paths.Data)));
        if (halo)
        {
            files.Add(("Forge folder", () => OpenGameFolder(paths.Data, forge: true)));
            files.Add(("Marketplace DLC", () =>
            {
                var dlc = Panel("Marketplace DLC", "Close Halo 3, then copy your Marketplace package files here.\n" + paths.Dlc, back: ShowSettings);
                dlc.Children.Add(Row("Open DLC folder", () => OpenGameFolder(paths.Data, dlc: paths.Dlc), true));
                ShowModal(dlc);
            }));
            if (engine.Store.IsMac && game.Managed)
                files.Add(("Disc 2 maps", () => { BeginSetup(t); ChooseMaps(); }));
        }
        Rows(files.ToArray());

        (string, Action) remove = (game.Managed ? "Remove game" : "Remove from launcher", () => ConfirmRemoval(t, game));
        Rows(game.Managed ? [("Use another disc", () => BeginSetup(t)), remove] : [remove]);
        panel.Children.RemoveAt(panel.Children.Count - 1);
        ShowModal(panel);
    }

    private void ConfirmRepair(Title t, Installation game, Action? back = null)
    {
        if (game.Managed && engine.Reclaim(t) == null) { DiscMissing(t, back); return; }
        var confirm = Panel("Repair " + t.Name + "?", game.Managed ? "Your saves and settings are kept." : "This is your own copy. Repair it in its own setup.",
            back: back);
        confirm.Children.Add(Row(game.Managed ? "Repair" : "Open setup", () => StartSingle(new(t, Operation.Repair)), true));
        ShowModal(confirm);
    }

    private void SelectChannel(Action? back = null)
    {
        var t = selected;
        var panel = Panel(t.Name + " channel", back: back);
        foreach (bool beta in new[] { false, true })
            panel.Children.Add(Row(beta ? "Beta" : "Stable", () =>
            {
                SetBranch(t, beta, true);
                // A game that is being set up has no updates to check. Return to its options.
                if (draft != null) back?.Invoke();
            }, State[t].Beta == beta));
        ShowModal(panel);
    }

    private void ConfirmRemoval(Title t, Installation game)
    {
        var panel = Panel(game.Managed ? $"Remove {t.Name}?" : $"Remove {t.Name} from the launcher?",
            game.Managed ? "Your disc files, saves and settings are kept." : "Nothing is deleted.", closable: false, back: ShowSettings);
        panel.Children.Add(Row("Cancel", ShowSettings));
        panel.Children.Add(Row(game.Managed ? "Remove" : "Remove from launcher", () =>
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
        var panel = Panel(selected.Name + "   /   " + group, back: ShowSettings);
        var saved = ((Canvas)panel.Children[0]).At(Label("Saved", 19, "#AFD8BB", width: 70, align: TextAlignment.Right), 450, 10);
        saved.Opacity = 0;
        var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        var fade = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        void SaveNow() => Run(() => { Save(); return Task.CompletedTask; }, NotSaved);
        settle.Tick += (_, _) => SaveNow();
        fade.Tick += (_, _) => { fade.Stop(); saved.Opacity = 0; };
        void Save()
        {
            settle.Stop();
            if (changed.Count == 0) return;
            var edits = changed.ToDictionary();
            // A failed change is reported once. It must not block the way out.
            changed.Clear();
            try { Ini.Apply(config, edits); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw new IOException(e.Message, e);
            }
            saved.Opacity = 1;
            fade.Stop();
            fade.Start();
        }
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
                    // A slider passes through many values. Write the one it stops on.
                    settle.Stop();
                    settle.Start();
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
                    if (combo.SelectedIndex < 0) return;
                    changed[field.Key] = field.Choices[combo.SelectedIndex].Value;
                    SaveNow();
                };
                row.At(combo, 324, 3);
            }
            panel.Children.Add(row);
        }
        ShowModal(panel);
        // Back, Escape and closing the launcher all write a change that is still waiting.
        keepEdits = Save;
    }
}
