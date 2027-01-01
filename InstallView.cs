using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using static HaloReloaded.Paper;
using Games = HaloReloaded.Title;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    internal sealed class Draft(Title title, string root)
    {
        public Title Main { get; } = title;
        public string Root { get; set; } = root;
        public Dictionary<Game, string> Sources { get; } = new();
        public string? Maps { get; set; }
        public Dictionary<string, long> Sizes { get; } = new();
        public (string Text, bool Enough)? Space { get; set; }
        public bool Desktop { get; set; } = true;
        public bool Both => Sources.ContainsKey(Main.Other.Id);
        public bool Searching { get; set; }
        public DiscMedia.Found[]? Detected { get; set; }
    }

    // Optional desktop registration must never be a prerequisite for game setup.
    internal Func<string?>? InstallDesktop { get; init; } = DesktopIntegration.Available
        ? () => DesktopIntegration.Installed ? null : DesktopIntegration.Install()
        : null;

    private Draft? draft, unfinished;
    private Border? progressFill;
    private TextBlock? progressText, progressStep;
    private DispatcherTimer? installClock;
    private DateTime installStarted, stepStarted;
    private Operation installing;
    private string installQueue = "";
    private Control? cancelPrompt;
    private bool exitAfterCancel;
    private Action<double>? paintUpdate;
    private bool HasMaps
    {
        get
        {
            var h3 = State.Halo3.Install;
            return (h3 != null || engine.Store.IsMac) && engine.Store.Paths(Games.Halo3, h3).HasMaps;
        }
    }

    internal void BeginSetup(Title title, bool discover = true)
    {
        if (!engine.Store.Platform.Supports(title)) return;
        Dismiss();
        page = Page.Library;
        selected = title;
        draft = new Draft(title, State.Root);
        string? folder = engine.Store.ResolveDisc(title);
        if (engine.Store.IsMac && !title.ValidDisc(folder)) folder = MacGame.Disc(engine.Store.Paths(title).Data);
        if (folder != null && title.ValidDisc(folder)) draft.Sources[title.Id] = folder;
        else if (unfinished?.Sources.GetValueOrDefault(title.Id) is { } chosen && Path.Exists(chosen))
        {
            draft.Sources[title.Id] = chosen;
            draft.Sizes[chosen] = unfinished.Sizes.GetValueOrDefault(chosen);
        }
        if (title == Games.Halo3 && !HasMaps && unfinished?.Maps is { } extra && Path.Exists(extra))
        {
            draft.Maps = extra;
            draft.Sizes[extra] = unfinished.Sizes.GetValueOrDefault(extra);
        }
        Draw();
        if (draft.Sources.Count > 0) MeasureSpace(draft);
        else if (discover && automatic && !engine.Store.Isolated) SearchDiscs(draft, false);
    }

    private void CancelSetup()
    {
        page = Page.Library;
        draft = null;
        selected = Games.For(State.Selected);
        if (!engine.Store.IsMac && Installed == null && State[selected.Other].Install != null) selected = selected.Other;
        Draw();
    }

    private void DrawSetup()
    {
        var plan = draft!;
        bool h3 = selected == Games.Halo3;
        bool chosen = plan.Sources.TryGetValue(selected.Id, out var source);
        bool maps = HasMaps;
        DrawDiscovery(plan);
        string firstLabel = chosen ? (h3 ? "HALO 3 Selected" : "DISC 1 Selected") : (h3 ? "Install HALO 3" : "Install DISC 1");
        string secondLabel = plan.Maps != null ? "DISC 2 Selected" : maps ? "DISC 2 Installed" : "Install DISC 2";
        var first = canvas.At(Disc(firstLabel, chosen, h3, () => Run(() => ChooseBase(selected), WrongDisc)), 388, 219);
        var second = canvas.At(Disc(secondLabel, maps || plan.Maps != null, h3, ChooseMaps), 660, 219);
        if (source != null) ToolTip.SetTip(first, source);
        if (plan.Maps != null) ToolTip.SetTip(second, plan.Maps);
        var install = canvas.At(PrimaryWithPrompt("INSTALL", () => Run(InstallSelected), true), 30, 582);
        setupFocus = chosen ? install : first;
        if (!chosen) canvas.Within(TextButton("Use existing files", () => UseExisting(selected), Gray), 790, 613, 940);
        canvas.At(TextButton("Cancel", CancelSetup, Gray), 985, 613);
        canvas.Within(TextButton("Install Options", InstallOptions, Gray), 1092, 613);
        void Chosen(string? path, int x)
        {
            if (path == null) return;
            var name = canvas.At(Label(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), 17, Gray, width: 232,
                align: TextAlignment.Center), x, 507);
            ToolTip.SetTip(name, path);
        }
        Chosen(source, 388);
        Chosen(plan.Maps, 660);
        if (plan.Space is { Enough: false } space)
            canvas.At(Label(space.Text, 20, AttentionColor, width: 650, align: TextAlignment.Center), 315, 561);
        if (engine.Store.IsMac && Installed == null)
            canvas.At(TextButton("Channel   ·   " + State[selected].Branch,
                () => SelectChannel(), Accent, 21), 31, 526);
        if (plan.Both)
            canvas.At(Label("HALO 3   +   ODST", 23, Ice, FontWeight.Bold, 2, 600, TextAlignment.Center), 340, 532);
        else if (!maps && plan.Maps == null)
            canvas.At(Label("Disc 2 adds optional Halo 3 multiplayer maps", 20, Gray, width: 650,
                align: TextAlignment.Center), 315, chosen ? 532 : 523);
    }

    private void DrawProgress()
    {
        var status = work!;
        progressText = canvas.At(Label("", 24, Ice, FontWeight.Bold, 2.4, 598, TextAlignment.Center), 341, 327);
        canvas.At(new Border { Width = 610, Height = 24, BorderBrush = Ink(Ice), BorderThickness = new Thickness(3) }, 335, 375);
        progressFill = canvas.At(new Border { Height = 12, Background = Ink(Ice) }, 341, 381);
        canvas.At(Shimmer(598, 12), 341, 381);
        progressStep = canvas.At(Label("", 21, Accent, width: 700, align: TextAlignment.Center), 290, 416);
        PaintProgress(status);
        // Glide from here on. The first width is where the work already is.
        progressFill.Transitions = [new DoubleTransition { Property = WidthProperty, Duration = TimeSpan.FromSeconds(.6) }];
        canvas.At(Primary(InstallLabel, () => { }, true, false), 30, 582);
        canvas.At(TextButton("Cancel", () => ConfirmCancel(), Gray), 997, 628);
        canvas.Within(TextButton("Install Options", () => { }, "#33AEAEAE", enabled: false), 1092, 628);
    }

    private string InstallLabel => installing switch
    {
        Operation.Update => "UPDATING", Operation.Repair => "REPAIRING", Operation.Prepare => "PREPARING",
        Operation.Maps => "ADDING MAPS", _ => "INSTALLING"
    };

    // A step that takes minutes shows how long it has been going. Short ones do not need a clock.
    internal static string Step(string queue, string detail, TimeSpan time) =>
        queue + detail + (time.TotalMinutes < 1 ? "" : $"   ·   {(int)time.TotalMinutes} min");

    private void PaintClock()
    {
        if (progressStep != null && work != null)
            progressStep.Text = Step(installQueue, work.Detail, DateTime.UtcNow - stepStarted);
    }

    private void ConfirmCancel(bool exit = false)
    {
        if (operation is not { IsCancellationRequested: false } running) return;
        if (modal != null && modal == cancelPrompt && !exit) return;
        string doing = installing switch
        {
            Operation.Update => "updating " + selected.Name, Operation.Repair => "repairing " + selected.Name,
            Operation.Prepare => "preparing " + selected.Name, Operation.Maps => "adding maps", _ => "installing " + selected.Name
        };
        var panel = Panel($"Stop {doing}?", "Progress will be lost.", closable: false);
        panel.Children.Add(OnEnter(Row("Keep going", Dismiss, true)));
        panel.Children.Add(Row(exit ? "Stop and exit" : "Stop", () =>
        {
            exitAfterCancel = exit;
            Dismiss();
            running.Cancel();
            if (work != null) PaintProgress(work);
        }));
        ShowModal(panel);
        cancelPrompt = modal;
    }

    private void PaintProgress(Work value)
    {
        if (work?.Detail != value.Detail) stepStarted = DateTime.UtcNow;
        work = value;
        int percent = (int)(value.Fraction * 100);
        // Readable from the taskbar while the player does something else.
        Title = $"{percent}%   ·   {selected.Name}   ·   Halo Reloaded";
        if (updating != null) { paintUpdate?.Invoke(value.Fraction); return; }
        if (progressFill == null || progressText == null) return;
        progressText.Text = operation?.IsCancellationRequested == true ? "CANCELLING..." :
            $"{InstallLabel}... {percent}%";
        progressFill.Width = 598 * value.Fraction;
        PaintClock();
    }

    private Task<string?> Pick(string title, bool folder) => pickFile(title, folder);

    private async Task<string?> NativePick(string title, bool folder)
    {
        if (folder)
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
            return dirs.FirstOrDefault()?.TryGetLocalPath();
        }
        var type = new FilePickerFileType("Xbox 360 disc image") { Patterns = ["*.iso", "*.ISO"] };
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            { Title = title, FileTypeFilter = [type], AllowMultiple = false });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task ChooseBase(Title t, bool reopen = false)
    {
        if (draft is not { } plan) return;
        string? path = await Pick(t.Media + " ISO", false);
        if (path == null) return;
        var disc = await Task.Run(() =>
        {
            var found = DiscMedia.Inspect(path);
            // Disc 2 chosen on the first card goes in its own slot. Another game's disc needs an explanation.
            if (found.Kind != DiscKind.Mythic && GameOf(found.Kind) != t) DiscMedia.Require(path, t);
            return found;
        });
        if (draft != plan || Occupied) return;
        Place([disc]);
        if (reopen) InstallOptions();
    }

    private void PickMaps() => Run(async () =>
    {
        var plan = draft;
        string? path = await Pick("ODST Disc 2 (Multiplayer / Mythic) ISO", false);
        if (path != null && plan != null && draft == plan) await UseFiles([path]);
    }, WrongDisc);

    // Warn about a full drive before the installation starts. Setup checks again for real.
    private void MeasureSpace(Draft plan) => Run(async () =>
    {
        bool download = plan.Sources.Keys.Any(id => State[Games.For(id)].Install == null);
        long disc = plan.Sources.Values.Sum(path => plan.Sizes.GetValueOrDefault(path)) + (download ? 160L << 20 : 0);
        long data = (plan.Maps == null ? 0 : plan.Sizes.GetValueOrDefault(plan.Maps)) + (256L << 20);
        string saves = engine.Store.Paths(plan.Main, State[plan.Main].Install).Data;
        plan.Space = await Task.Run(() => GameLibrary.DescribeSpace(plan.Root, disc, saves, data));
        if (draft == plan && page == Page.Library && operation == null && !closing) Draw();
    });

    private void ChooseMaps()
    {
        var plan = draft!;
        bool missingBase = selected == Games.Odst && State.Halo3.Install == null && !plan.Sources.ContainsKey(Game.Halo3);
        bool external = State.Halo3.Install is { Managed: false };
        if (!external && !missingBase && !HasMaps && plan.Maps == null)
        {
            PickMaps();
            return;
        }
        var panel = Panel("ODST Disc 2", missingBase ? "It adds maps to Halo 3. Add your Halo 3 disc too." : null);
        if (external)
            panel.Children.Add(Row("Open Halo 3’s own setup", () => StartSingle(new(Games.Halo3, Operation.Repair))));
        else if (missingBase)
            panel.Children.Add(Row("Choose Halo 3 ISO", () => Run(() => ChooseBase(Games.Halo3), WrongDisc), true));
        else
        {
            panel.Children.Add(Row(plan.Maps != null ? "Choose another ISO" : "Replace maps", PickMaps));
            if (plan.Maps != null) panel.Children.Add(Row("Clear selection", () =>
            {
                plan.Maps = null;
                Dismiss();
                Draw();
                MeasureSpace(plan);
            }));
        }
        ShowModal(panel, takesFiles: true);
    }

    private void InstallOptions()
    {
        var plan = draft!;
        var t = plan.Main;
        var panel = Panel("Install Options");
        panel.Children.Add(Pair("Choose ISO", () => Run(() => ChooseBase(t), WrongDisc), "Use existing files", () => UseExisting(t)));
        if (engine.Store.Platform.Supports(t.Other) && State[t.Other].Install == null)
            panel.Children.Add(!plan.Both
                ? Row("Also install " + t.Other.Name, () => Run(() => ChooseBase(t.Other, true), WrongDisc))
                : Row("Leave out " + t.Other.Name, () =>
                {
                    plan.Sources.Remove(t.Other.Id);
                    if (t.Other == Games.Halo3) plan.Maps = null;
                    Draw();
                    MeasureSpace(plan);
                    InstallOptions();
                }));
        // The Mac setup screen already shows the channel.
        if (State[t].Install == null && !engine.Store.IsMac)
            panel.Children.Add(Row("Channel   ·   " + State[t].Branch, () => SelectChannel(InstallOptions)));
        var library = Row("Library   ·   " + plan.Root, () => Run(async () =>
        {
            var path = await Pick("Choose a library for new game files", true);
            if (path == null || draft != plan) return;
            plan.Root = path;
            MeasureSpace(plan);
            InstallOptions();
        }));
        RowText(library).TextTrimming = TextTrimming.PathSegmentEllipsis;
        ToolTip.SetTip(library, plan.Root);
        AutomationProperties.SetName(library, "Change library folder");
        panel.Children.Add(library);
        if (DesktopIntegration.Available && !DesktopIntegration.Installed)
            panel.Children.Add(Row((plan.Desktop ? "✓  " : "") + "Install Halo Reloaded for this user", () =>
            {
                plan.Desktop = !plan.Desktop;
                InstallOptions();
            }));
        ShowModal(panel, takesFiles: true);
    }

    private async Task InstallSelected()
    {
        if (draft == null || operation != null) return;
        var plan = draft;
        if (State.Offline && (State[plan.Main].Install == null || plan.Both))
        {
            Message("Working offline", "Choose Go online in Menu > Help to download the game.");
            return;
        }
        if (!plan.Sources.ContainsKey(plan.Main.Id))
        {
            await ChooseBase(plan.Main);
            if (draft != plan || operation != null || !plan.Sources.ContainsKey(plan.Main.Id)) return;
        }
        if (plan.Root != State.Root) engine.Store.Save(State with { Root = plan.Root });
        var jobs = new List<Job>();
        foreach (var t in new[] { plan.Main, plan.Main.Other })
        {
            if (!plan.Sources.TryGetValue(t.Id, out var path)) continue;
            string? extra = t == Games.Halo3 ? plan.Maps ?? (HasMaps ? null : State[t].LastMythic) : null;
            jobs.Add(new(t, State[t].Install == null ? Operation.Install : Operation.Prepare, path, extra));
        }
        if (plan.Maps != null && !plan.Sources.ContainsKey(Game.Halo3))
            jobs.Add(new(Games.Halo3, Operation.Maps, Mythic: plan.Maps));
        await Execute(jobs, installDesktop: plan.Desktop);
    }

    private void StartSingle(Job job)
    {
        if (job.Mode == Operation.Repair && State[job.Title].Install is { Managed: false })
            Run(() => LinkedSetup(job));
        else Run(() => Execute([job]));
    }

    private async Task LinkedSetup(Job job)
    {
        if (operation != null || launching) return;
        page = Page.Library;
        Dismiss();
        launching = true;
        checks?.Cancel();
        try
        {
            Hide();
            await engine.Run(job, _ => { }, CancellationToken.None);
        }
        finally
        {
            launching = false;
            Show();
            Activate();
            Draw();
            ReadPlayers();
            CheckProfileHealth();
        }
    }

    private async Task Execute(IReadOnlyList<Job> jobs, bool installDesktop = false)
    {
        if (operation != null || launching) return;
        page = Page.Library;
        Dismiss();
        checks?.Cancel();
        using var cancel = new CancellationTokenSource();
        operation = cancel;
        int completed = 0;
        string? error = null, failedLogs = null;
        installStarted = DateTime.UtcNow;
        installClock = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => PaintClock());
        installClock.Start();
        Release? preview = null;
        bool cancelled = false;
        Title first = jobs[0].Title;
        try
        {
            foreach (var job in jobs)
            {
                cancel.Token.ThrowIfCancellationRequested();
                int position = completed;
                selected = job.Title;
                updating = job.Mode == Operation.Update ? job.Target : null;
                installing = job.Mode;
                installQueue = jobs.Count > 1 ? $"{job.Title.Name}, {position + 1} of {jobs.Count}   ·   " : "";
                work = new(0, "Starting");
                stepStarted = DateTime.UtcNow;
                Draw();
                var shown = (Step: -1, Detail: "");
                await engine.Run(job, status =>
                {
                    // Finer than the percentage, so the bar moves through a long step.
                    var next = ((int)(status.Fraction * 1000), status.Detail);
                    if (shown == next) return;
                    shown = next;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (operation == cancel && position == completed) PaintProgress(status);
                    });
                }, cancel.Token);
                offers.Remove(job.Title.Id);
                completed++;
            }
        }
        catch (MacBetaAvailable available) { preview = available.Release; }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { cancelled = true; }
        catch (Exception ex)
        {
            error = Explain(ex);
            string data = engine.Profiles[jobs[completed].Title].Paths.Data;
            string log = Path.Combine(data, "last-failed-setup.log");
            if (File.Exists(log) && File.GetLastWriteTimeUtc(log) >= installStarted) failedLogs = data;
        }
        finally
        {
            operation = null;
            work = null;
            updating = null;
            progressFill = null;
            progressText = progressStep = null;
            paintUpdate = null;
            installClock.Stop();
            installClock = null;
            Title = "Halo Reloaded";
            if (cancelPrompt != null && modal == cancelPrompt) Dismiss();
            cancelPrompt = null;
            // Stopping returns to the setup screen with the same discs. After the first of two games, the other
            // one keeps its disc for later.
            if (completed < jobs.Count && draft != null) unfinished = draft;
            if (completed > 0 || (cancelled && draft == null))
            {
                draft = null;
                selected = completed > 0 ? first : Games.For(State.Selected);
                if (selected.Id != State.Selected) Safely(() => engine.Store.Save(State with { Selected = selected.Id }));
            }
            else if (draft != null) selected = draft.Main;
            Draw();
            if (automatic && completed > 0) { ReadPlayers(); CheckProfileHealth(); }
        }
        if (exitAfterCancel)
        {
            exitAfterCancel = false;
            Close();
            return;
        }
        if (preview != null)
        {
            var panel = Panel("Try the Halo 3 Mac beta?",
                $"The stable release doesn’t include a Mac installer yet. {preview.Version} is available for this Mac. " +
                "You can switch back to Stable in Settings when a stable version is available.");
            panel.Children.Add(Row("Install Mac beta", () =>
            {
                engine.Store.Change(first, slot => slot with { Beta = true });
                Run(() => Execute([jobs[0] with { Target = preview }]));
            }, true));
            panel.Children.Add(Row("Wait for a stable release", Dismiss));
            ShowModal(panel);
        }
        else if (error != null || (cancelled && completed > 0))
        {
            var next = jobs[Math.Min(completed, jobs.Count - 1)].Title;
            string status = completed > 0 ? first.Name + " is installed and ready.\n\n" : "";
            string title = next.Name + (cancelled ? " cancelled" : State[next].Install == null ? " wasn’t installed" : " wasn’t changed");
            // Only a failure inside the game's own setup leaves a log worth reporting.
            if (failedLogs != null)
            {
                var panel = Panel(title, status + error, closable: false);
                AddSupport(panel, title + "\n" + error, failedLogs, null);
                panel.Children.Add(OnEnter(Row("OK", Dismiss, true)));
                ShowModal(panel);
            }
            else Message(title, (status + error).Trim());
        }
        else if (installDesktop && completed == jobs.Count && InstallDesktop != null && !closing)
        {
            string? warning;
            try { warning = InstallDesktop(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception)
            {
                warning = Explain(ex);
            }
            if (!string.IsNullOrWhiteSpace(warning))
                Message("Game setup complete", "You can play now. The launcher or its shortcuts need attention.\n\n" + warning);
        }
    }

    private void ConfirmUpdate(Release release)
    {
        var title = release.Title;
        var slot = State[title];
        if (State.Offline || slot.Install is not { } game || !release.OfferedFor(slot))
        {
            Message("Game updates", "Check for updates again before installing.");
            return;
        }
        var current = HaloReloaded.Tag.Parse(game.Version);
        bool switching = release.SwitchesBranch(slot);
        bool older = current is { } installed && HaloReloaded.Tag.Parse(release.Version) is { } target &&
            target.CompareTo(installed) < 0;
        var facts = new List<string> { $"{VersionName(game)}   →   {release.Version}   ·   {release.Size / 1048576d:0.0} MB" };
        if (older) facts.Add("This is an older version.");
        if (!game.Managed) facts.Add("Your original copy stays as it is.");
        var panel = Panel(switching ? $"Switch {title.Name} to {slot.Branch}?" : "Update " + title.Name + "?",
            string.Join("\n", facts), closable: false);
        panel.Children.Add(Row(switching ? "Switch version" : "Update", () =>
            StartSingle(new(title, Operation.Update, Target: release)), true));
        panel.Children.Add(Row("Later", Dismiss));
        string notes = ReleaseNotes.Summary(release.Notes);
        if (notes.Length > 0)
        {
            var more = TextButton("What’s new", () => { }, Gray, 19);
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.Margin = new Thickness(0, 5, 0, 0);
            more.Click += (_, _) =>
            {
                int at = panel.Children.IndexOf(more);
                panel.Children.RemoveAt(at);
                panel.Children.Insert(at, Info(notes));
                var page = TextButton("Full release notes", () => OpenPage(new Uri(release.Page), "Release notes"), Gray, 19);
                page.HorizontalAlignment = HorizontalAlignment.Left;
                panel.Children.Insert(at + 1, page);
                page.Focus();
            };
            panel.Children.Add(more);
        }
        ShowModal(panel);
    }
}
