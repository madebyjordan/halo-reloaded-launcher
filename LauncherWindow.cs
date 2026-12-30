using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using static HaloReloaded.Paper;

namespace HaloReloaded;

internal sealed partial class LauncherWindow : Window
{
    private readonly GameLibrary engine;
    private Library State => engine.State;
    private readonly Grid stage = new() { Width = 1280, Height = 720, ClipToBounds = true };
    private readonly Canvas canvas = Surface(1280, 720);
    private readonly Dictionary<Game, Release> offers = new();
    private readonly Dictionary<Game, PlayerRecord> records = new();
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? checks;
    private CancellationTokenSource? operation;
    private Control? modal;
    private Title selected;
    private Installation? Installed => State[selected].Install;
    private Work? work;
    private Release? updating;
    private bool launching;
    private bool closing;
    private string Accent => selected.Id == Game.Halo3 ? Blue : Gold;
    private string Highlight => selected.Id == Game.Halo3 ? Ice : "#E5CD7C";
    private readonly bool automatic;
    private readonly ILauncherUpdates? updater;
    internal delegate Task<string?> FilePicker(string title, bool folder);
    private readonly FilePicker pickFile;
    private readonly Func<bool, Task<string?>> pickProfileFile;
    private readonly Func<Uri, Task<bool>> openUri;
    private readonly Func<DirectoryInfo, Task<bool>> openFolder;

    internal LauncherWindow(GameLibrary engine, bool uninstall = false, bool automatic = true, FilePicker? picker = null,
        string? startup = null, ILauncherUpdates? updater = null, Func<bool, Task<string?>>? profilePicker = null,
        Func<Uri, Task<bool>>? openUri = null, Func<DirectoryInfo, Task<bool>>? openFolder = null)
    {
        this.engine = engine;
        this.updater = updater;
        this.automatic = automatic;
        pickFile = (title, folder) => WithPicker(() => (picker ?? NativePick)(title, folder));
        pickProfileFile = save => WithPicker(() => (profilePicker ?? NativeProfileFile)(save));
        this.openUri = openUri ?? (uri => Launcher.LaunchUriAsync(uri));
        this.openFolder = openFolder ?? (folder => Launcher.LaunchDirectoryInfoAsync(folder));
        selected = HaloReloaded.Title.For(State.Selected);
        Title = "Halo Reloaded";
        Icon = Paper.WindowIcon();
        Width = 1280; Height = 720; MinWidth = 800; MinHeight = 450;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ink("#070A0E");
        stage.Children.Add(canvas);
        stage.Children.Add(padHints);
        Content = new Viewbox { Stretch = Stretch.Uniform, Child = stage };
        AddHandler(PointerPressedEvent, (_, _) => LeaveController(), RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, _) => LeaveController(), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, _) => LeaveController(), RoutingStrategies.Tunnel);
        KeyDown += HandleKeys;
        AcceptDrops();
        // Holding Enter must not run through the main action of the next dialog.
        bool enterHeld = false;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled |= enterHeld;
            enterHeld = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => enterHeld &= e.Key != Key.Enter, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => enterHeld = false;
        Closing += (_, e) =>
        {
            try { KeepEdits(); }
            catch (IOException error)
            {
                e.Cancel = true;
                Message(NotSaved, Explain(error));
                return;
            }
            if (engine.Busy && engine.Syncing.IsCompleted || launching || operation != null)
            {
                e.Cancel = true;
                if (launching) return;
                if (profileJob || e.CloseReason == WindowCloseReason.OSShutdown) operation?.Cancel();
                else ConfirmCancel(exit: true);
            }
            else if (!engine.Syncing.IsCompleted && e.CloseReason != WindowCloseReason.OSShutdown)
            {
                // Send the last game's progress before leaving, so it is there on the next machine.
                e.Cancel = true;
                Hide();
                Run(async () =>
                {
                    await Task.WhenAny(engine.Syncing, Task.Delay(SyncLimit));
                    lifetime.Cancel();
                    await engine.Syncing;
                    Close();
                });
            }
            else if (!e.Cancel && !FinishLauncherUpdate()) e.Cancel = true;
        };
        Closed += (_, _) => { closing = true; checks?.Cancel(); lifetime.Cancel(); };
        bool firstOpen = true;
        Opened += (_, _) =>
        {
            if (!automatic || !firstOpen) return;
            firstOpen = false;
            if (Screens.ScreenFromWindow(this) is { } screen)
            {
                Width = Math.Min(1280, Math.Min(screen.WorkingArea.Width, (screen.WorkingArea.Height - 64) * 16.0 / 9) / screen.Scaling);
                Height = Width * 9 / 16;
            }
            OpenLibrary(startup, uninstall);
        };
        Draw();
    }

    private async void Run(Func<Task> action, string trouble = "Something went wrong")
    {
        try { await action(); }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception e) { if (!closing) Message(trouble, Explain(e)); }
    }

    private static string Explain(Exception e) => e switch
    {
        OperationCanceledException => "The service did not respond in time. Try again when you are online.",
        UnauthorizedAccessException => "The selected folder is not writable. Choose a folder you own.",
        HttpRequestException ex => "Unable to download the release. Check your connection and try again.\n" + ex.Message,
        _ => e.Message
    };

    private void Safely(Action action) => Run(() => { action(); return Task.CompletedTask; });

    private void Back()
    {
        if (profileJob) operation?.Cancel();
        else if (recoveryRequired) return;
        else if (modal != null) Leave();
        else if (operation != null) ConfirmCancel();
        else if (page != Page.Library) CloseMenu();
        else if (draft != null) CancelSetup();
        else ShowMenu();
    }

    private void HandleKeys(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            e.Handled = true;
            ToggleFullscreen();
            return;
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Back();
            return;
        }
        if (modal != null)
        {
            if (e.Key is Key.Up or Key.Down && e.KeyModifiers == KeyModifiers.None)
                e.Handled = MoveDialogFocus(e.Key == Key.Down);
            return;
        }
        if (launching || operation != null) return;
        if (page != Page.Library)
        {
            HandleMenuKeys(e);
            return;
        }
        if (draft == null && !engine.Store.IsMac && e.Key is Key.Up or Key.Down)
        {
            e.Handled = true;
            Select(selected.Other, false);
        }
        else if (e.Key == Key.Enter && e.Source is not Button)
        {
            e.Handled = true;
            if (draft == null) PrimaryAction();
            else Run(InstallSelected);
        }
    }

    private void Select(Title title, bool openSetup)
    {
        if (operation != null || launching || !engine.Store.Platform.Supports(title)) return;
        selected = title;
        if (State.Selected != title.Id) Safely(() => engine.Store.Save(State with { Selected = title.Id }));
        if (openSetup && Installed == null) BeginSetup(title);
        else Draw();
    }

    private void ReadPlayers(bool refreshBehindDialog = false)
    {
        var snapshot = State;
        var profiles = engine.Profiles;
        var display = snapshot.Accounts.ContainsKey(profiles.Name) ? snapshot.Score(profiles.Name) : null;
        Run(async () =>
        {
            var results = await Task.Run(() => engine.Store.Titles.ToDictionary(
                t => t.Id, t => PlayerRecord.Read(t, profiles[t], display: display)));
            if (closing || !ReferenceEquals(profiles, engine.Profiles) ||
                !snapshot.Score(profiles.Name).Same(State.Score(profiles.Name))) return;
            foreach (var t in engine.Store.Titles)
                if (State[t].Install == snapshot[t].Install) records[t.Id] = results[t.Id];
            if (operation == null && (modal == null || refreshBehindDialog) && !launching) Draw();
        });
    }

    private void CheckReleases(bool requested, Title? only = null, bool branchChange = false)
    {
        if (State.Offline || closing || (!requested && !branchChange && !State.AutomaticLauncherUpdates)) return;
        checks?.Cancel();
        if (requested) ShowModal(Panel("Checking for updates…",
            only == null ? "Looking for game releases." : $"{only.Name}   ·   {State[only].Branch}"));
        var checking = requested ? modal : null;
        Run(async () =>
        {
            using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            checks = current;
            try { await Query(current.Token); }
            finally { if (checks == current) checks = null; }
        });

        async Task Query(CancellationToken token)
        {
            var results = new List<string>();
            var available = new List<Release>();
            foreach (var t in engine.Store.Titles)
            {
                var slot = State[t];
                if ((only != null && t != only) || slot.Install is not { } game) continue;
                string installed = HaloReloaded.Tag.Parse(game.Version) == null ? "Version unknown" : "Installed " + game.Version;
                string heading = $"{t.Name}   ·   {slot.Branch}   ·   {installed}";
                try
                {
                    var release = await engine.Latest(t, token);
                    if (token.IsCancellationRequested) return;
                    if (State[t] != slot) continue;
                    string status = HaloReloaded.Tag.Parse(game.Version) == null ? "Check the installed version or repair the game." :
                        HaloReloaded.Tag.Parse(release.Version) is { } latest && HaloReloaded.Tag.Parse(game.Version) is { } current &&
                        current.CompareTo(latest) > 0 ? $"Ahead of the latest published version ({release.Version})" :
                        $"Up to date   ·   Latest {release.Version}";
                    if (release.OfferedFor(slot))
                    {
                        offers[t.Id] = release;
                        available.Add(release);
                        status = release.SwitchesBranch(slot) ? $"Switch to {release.Version}" : $"{release.Version} available";
                    }
                    else offers.Remove(t.Id);
                    results.Add($"{heading}\n{status}");
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    if (State[t] != slot) continue;
                    offers.Remove(t.Id);
                    results.Add($"{heading}\n{Explain(ex)}");
                }
                catch (Exception) when (token.IsCancellationRequested) { return; }
            }
            if (closing || token.IsCancellationRequested || operation != null) return;
            if (branchChange && only != null && page is Page.General or Page.Games)
                menuNotice = results.FirstOrDefault()?.Replace("\n", "   ·   ");
            if (draft == null || page != Page.Library) Draw();
            if (checking == null || modal != checking) return;
            var panel = Panel("Game updates", results.Count == 0
                ? "Install a game or add one you already have to check for updates."
                : string.Join("\n\n", results));
            foreach (var release in available)
            {
                var slot = State[release.Title];
                string action = release.SwitchesBranch(slot) ? $"Switch {release.Title.Name} to {slot.Branch}" :
                    "Update " + release.Title.Name;
                panel.Children.Add(Row(action, () => ConfirmUpdate(release), true));
            }
            var ok = Row("OK", Dismiss, available.Count == 0);
            panel.Children.Add(available.Count == 0 ? OnEnter(ok) : ok);
            ShowModal(panel);
        }
    }

    internal void Draw()
    {
        primaryGlyph = null;
        primaryButton = null;
        setupFocus = null;
        canvas.Children.Clear();
        bool setup = draft != null;
        bool progress = work != null && updating == null;
        bool menu = page is Page.General or Page.Profiles or Page.Games or Page.Help;
        if (page == Page.Players) canvas.At(ProfileBackdrop(), 0, 0);
        else canvas.At(Backdrop(selected, !menu && (setup || progress)), 0, 0);
        canvas.At(Graphic(selected.Key + "-brand", selected.Id == Game.Halo3 ? 319 : 321, 64), 480, 54);
        var player = records.GetValueOrDefault(selected.Id) ?? new PlayerRecord(engine.Profiles.Name);
        var header = Surface(326, 62);
        header.At(Graphic("profile", 48, 48), 0, 3);
        header.At(Label(engine.Profiles.Name, 24, Accent, width: 250), 72, 0);
        var score = header.At(new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = Ink("#B3FFFFFF"),
            Child = Label("G", 13, "#0B0F14", FontWeight.Bold, align: TextAlignment.Center)
        }, 72, 35);
        score.IsHitTestVisible = false;
        var points = Gamerscore.FromRecords(State, engine.Profiles.Name, records);
        header.At(Label(points.Total?.ToString() ?? "—", 16, "#E6FFFFFF", FontWeight.Light), 90, 33);
        var profile = canvas.At(Hit("Player profile", header, () => Safely(SwitchProfile), work == null), 32, 59);
        if (points.Total.HasValue) ToolTip.SetTip(profile, points.Breakdown);
        if (page == Page.Library && profileHealth is { Attention: true } && !setup && !progress)
            canvas.At(TextButton("Profile needs attention", SearchForProfiles, "#F2B74D", 18, enabled: work == null), 104, 117);
        else if (page == Page.Library && repairedPlayer == engine.Profiles.Name && !setup && work == null)
        {
            canvas.At(Label("Profile repaired", 19, "#AFD8BB"), 104, 117);
            canvas.At(TextButton("Undo", () => Safely(ConfirmUndo), Highlight, 19), 239, 117);
        }
        if (menu) canvas.Within(TextButton("Close Menu", CloseMenu, White), 1146, 71);
        else canvas.At(TextButton("Menu", ShowMenu, selected.Id == Game.Halo3 || setup ? Accent : "#B3ADBEAF",
            enabled: work == null), 1169, 71);
        if (State.Offline) canvas.At(Label("OFFLINE", 17, Gray), 1169, 104);
        else if (pendingLauncher != null && work == null)
            canvas.Within(TextButton("Update ready", ShowLauncherUpdates, Highlight, 18), 1118, 104);
        if (menu) DrawMenu();
        else if (page == Page.Players) DrawProfiles();
        else if (progress) DrawProgress();
        else if (setup) DrawSetup();
        else DrawLibrary(player);
        canvas.IsHitTestVisible = modal == null;
        if (modal == null) RefreshController();
    }

    private void DrawLibrary(PlayerRecord player)
    {
        bool halo = selected.Id == Game.Halo3;
        foreach (var t in HaloReloaded.Title.All)
        {
            bool active = selected == t;
            var game = State[t].Install;
            int y = (halo ? 251 : 210) + (t.Id == Game.Halo3 ? 0 : 79);
            var band = Surface(474, 71);
            if (!engine.Store.Platform.Supports(t))
            {
                band.At(Label("ODST", 42, "#637182"), 30, 9);
                band.At(Label("Coming to Mac later", 21, Gray, width: 220), 174, 23);
                canvas.At(band, 0, y);
                continue;
            }
            if (active) band.At(SelectedRow(), 0, 0);
            string gameName = (game == null ? "INSTALL " : "") + t.Name.ToUpperInvariant();
            band.At(Label(gameName, 42, active ? White : Accent, width: game == null ? 444 : 221), 30, active ? 11 : 9);
            canvas.At(Hit(gameName, band, () => Select(t, true), work == null), 0, y).Tag = t;
            if (!active || game == null) continue;
            double next = 258;
            if (VersionKnown(game))
            {
                string version = game.Version;
                var label = Label(version, version.Length > 11 ? 21 : 24, Accent);
                label.Width = Math.Clamp(Breadth(label), Math.Clamp(version.Length * 10.4, 40, 135), 180);
                next = Math.Clamp(334 - label.Width, 220, next);
                canvas.At(label, next, y + 21);
                ToolTip.SetTip(label, version);
                next += label.Width + 25;
            }
            canvas.At(TextButton("Settings", () => Safely(ShowSettings), Accent, enabled: work == null), next, y + 21);
        }
        if (updating != null)
        {
            canvas.At(Update(updating.Version, () => { }, set => paintUpdate = set), 30, 477);
            paintUpdate?.Invoke(work?.Fraction ?? 0);
            canvas.At(TextButton("Cancel", () => ConfirmCancel(), Gray), 339, 490);
        }
        else if (Installed != null)
        {
            var game = selected;
            var slot = State[game];
            if (!State.Offline && offers.TryGetValue(game.Id, out var next) && next.OfferedFor(slot))
                canvas.At(Update(next.Version, () => ConfirmUpdate(next), switching: next.SwitchesBranch(slot)), 30, 475);
            canvas.At(CheckGameUpdates(game, slot, () => CheckReleases(true, game), State.Offline), 296, 479);
        }
        string action = Installed == null ? "INSTALL" : Installed.NeedsSetup ? "SET UP" : "PLAY";
        canvas.At(PrimaryWithPrompt(action, PrimaryAction, false, work == null && !launching), 30, 546);
        canvas.At(Graphic(selected.Key + "-emblem", 208, 94), 1014, 476);
        string elapsed = State[selected].Seconds switch
        {
            0 => "—", < 60 => "<1 MIN", < 3600 => State[selected].Seconds / 60 + " MIN",
            var seconds => seconds / 3600 + (seconds / 3600 == 1 ? " HOUR" : " HOURS")
        };
        void Metric(int x, string value, string name, int width)
        {
            canvas.At(Label(value, value.Length > 9 ? 27 : 34, halo ? Blue : "#B3E6CC50", FontWeight.Light, width: width), x, 610);
            canvas.At(Label(name, 19, halo ? "#B3748CAB" : Gold, width: width), x, 650);
        }
        Metric(785, elapsed, "PLAYTIME", 179);
        Metric(969, player.Achievements, "ACHIEVEMENTS", 162);
        Metric(1134, player.Completion, "COMPLETION", 144);
    }

    private void PrimaryAction()
    {
        if (launching || work != null) return;
        if (Installed == null) BeginSetup(selected);
        else if (Installed.NeedsSetup) SetupRequired();
        else Run(Play, selected.Name + " couldn’t start");
    }

    private async Task Play()
    {
        if (State.Profile == null && engine.Profiles.Name == PlayerProfiles.Default && engine.Profiles.Names.Length > 2)
        {
            SwitchProfile();
            return;
        }
        string player = engine.Profiles.Name;
        if (engine.Accounts != null && !State.Offline && localPlayer != player &&
            (State.Profile == null || player != PlayerProfiles.Default) && engine.SignIn == null)
        {
            // A restored save or a name brought over from another PC has no proof of online ownership.
            SetUpProfile(player == PlayerProfiles.Default ? null : player, firstPlay: true);
            return;
        }
        repairedPlayer = null;
        launching = true;
        checks?.Cancel();
        ProfileHealth? blocked = null;
        RunResult? crashed = null;
        bool damaged = false;
        string? warning = null;
        ProgressBar? shaders = null;
        bool finished = false;
        void Progress(double fraction) => Dispatcher.UIThread.Post(() =>
        {
            if (finished || !launching) return;
            if (fraction >= 1)
            {
                finished = true;
                if (shaders != null) { Dismiss(); Hide(); shaders = null; }
                return;
            }
            if (shaders == null)
            {
                var panel = Panel("Preparing compatible shaders",
                    "Halo 3 needs a different shader format for this graphics device. The game will start automatically.", false);
                shaders = new ProgressBar { Maximum = 1, Height = 18 };
                panel.Children.Add(shaders);
                ShowModal(panel);
                Show();
            }
            shaders.Value = fraction;
        });
        try
        {
            Draw();
            canvas.IsHitTestVisible = false;
            await engine.Sync(lifetime.Token, SyncLimit);
            Hide();
            var result = await engine.Play(selected, Progress);
            if (result.ExitCode == 78) SetupRequired();
            else if (result.ExitCode != 0)
            {
                crashed = result;
                var (t, game) = (selected, Installed!);
                damaged = game.Managed && (result.Message.StartsWith("Failed to start", StringComparison.Ordinal) ||
                    await Task.Run(() => InstallTransaction.Damaged(t, game)));
            }
            else warning = engine.Recovery.Warning;
        }
        catch (ProfileAttentionException e) { blocked = e.Health; }
        catch (AccountException e) when (e.Status == System.Net.HttpStatusCode.Unauthorized)
        {
            RecoverProfile(engine.Profiles.Name);
            return;
        }
        catch (IOException) when (Recovery.Interrupted) { }
        catch (FileNotFoundException e) when (Installed is { Managed: true } game && !File.Exists(game.Entry))
        {
            crashed = new(1, e.Message);
            damaged = true;
        }
        finally
        {
            finished = true;
            if (shaders != null) Dismiss();
            launching = false;
            Show();
            Activate();
            Draw();
            ReadPlayers();
        }
        if (Unfinished()) return;
        if (blocked != null) RecoveryPrompt(blocked, selected);
        else
        {
            if (damaged) GameDamaged(selected, crashed!);
            else if (crashed != null) GameClosed(selected, crashed);
            else if (warning != null) BackupWarning(warning);
            CheckProfileHealth();
        }
        SyncProfile();
    }

    private void SetupRequired()
    {
        var t = selected;
        var game = Installed!;
        string? disc = engine.Reclaim(t);
        if (disc == null && game.Managed) { DiscMissing(t); return; }
        var panel = Panel(t.Name + " needs setup");
        // ODST can prepare a disc folder for a copy installed elsewhere. Halo 3 does that in its own setup.
        bool prepare = disc != null && (game.Managed || t.Id == Game.Odst);
        panel.Children.Add(Row("Set up", () => StartSingle(new(t, prepare ? Operation.Prepare : Operation.Repair, prepare ? disc : null)), true));
        if (game.Managed) panel.Children.Add(Row("Use other files", () => BeginSetup(t)));
        else if (!engine.Store.IsMac) panel.Children.Add(Row("Game files", GameFolders));
        ShowModal(panel, takesFiles: true);
    }
}
