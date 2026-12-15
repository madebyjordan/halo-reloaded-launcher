using Avalonia;
using Avalonia.Controls;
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
        public bool Desktop { get; set; } = DesktopIntegration.Available;
        public bool Both => Sources.ContainsKey(Main.Other.Id);
    }

    private Draft? draft;
    private Border? progressFill;
    private TextBlock? progressText;
    private Action<double>? paintUpdate;
    private bool HasMaps
    {
        get
        {
            var h3 = State.Halo3.Install;
            return (h3 != null || engine.Store.IsMac) && engine.Store.Paths(Games.Halo3, h3).HasMaps;
        }
    }

    internal void BeginSetup(Title title)
    {
        if (!engine.Store.Platform.Supports(title)) return;
        Dismiss();
        page = Page.Library;
        selected = title;
        draft = new Draft(title, State.Root);
        string? folder = State[title].Install?.Disc ?? State[title].LastDisc;
        if (engine.Store.IsMac && !title.ValidDisc(folder)) folder = MacGame.Disc(engine.Store.Paths(title).Data);
        if (folder != null && title.ValidDisc(folder)) draft.Sources[title.Id] = folder;
        Draw();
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
        string firstLabel = chosen ? (h3 ? "HALO 3 Selected" : "DISC 1 Selected") : (h3 ? "Install HALO 3" : "Install DISC 1");
        string secondLabel = plan.Maps != null ? "DISC 2 Selected" : maps ? "DISC 2 Installed" : "Install DISC 2";
        var first = canvas.At(Disc(firstLabel, chosen, h3, () => Run(() => ChooseBase(selected, false))), 388, 219);
        var second = canvas.At(Disc(secondLabel, maps || plan.Maps != null, h3, ChooseMaps), 660, 219);
        ToolTip.SetTip(first, source ?? selected.Media + " ISO. Use Install Options for an extracted folder.");
        ToolTip.SetTip(second, plan.Maps ?? "Optional ODST Disc 2 adds multiplayer maps to Halo 3.");
        canvas.At(Primary("INSTALL", () => Run(InstallSelected), true), 30, 582);
        canvas.At(TextButton("Cancel", CancelSetup, Gray), 985, 613);
        canvas.At(TextButton("Install Options", InstallOptions, Gray), 1092, 613);
        if (engine.Store.IsMac && Installed == null)
            canvas.At(TextButton("Channel   ·   " + State[selected].Branch,
                SelectChannel, Accent, 21), 31, 526);
        if (plan.Both)
            canvas.At(Label("HALO 3   +   ODST", 23, Ice, FontWeight.Bold, 2, 600, TextAlignment.Center), 340, 524);
        else if (!maps && plan.Maps == null)
            canvas.At(Label("Disc 2 adds optional Halo 3 multiplayer maps", 20, Gray, width: 650,
                align: TextAlignment.Center), 315, 523);
    }

    private void DrawProgress()
    {
        var status = work!;
        progressText = canvas.At(Label("", 24, Ice, FontWeight.Bold, 2.4, 598, TextAlignment.Center), 341, 327);
        canvas.At(new Border { Width = 610, Height = 24, BorderBrush = Ink(Ice), BorderThickness = new Thickness(3) }, 335, 375);
        progressFill = canvas.At(new Border { Height = 12, Background = Ink(Ice) }, 341, 381);
        PaintProgress(status);
        canvas.At(Primary("INSTALLING", () => { }, true, false), 30, 582);
        canvas.At(TextButton("Cancel", () => operation?.Cancel(), Gray), 997, 628);
        canvas.At(TextButton("Install Options", () => { }, "#33AEAEAE", enabled: false), 1092, 628);
    }

    private void PaintProgress(Work value)
    {
        work = value;
        if (updating != null) { paintUpdate?.Invoke(value.Fraction); return; }
        if (progressFill == null || progressText == null) return;
        progressText.Text = operation?.IsCancellationRequested == true ? "CANCELLING..." :
            $"INSTALLING... {(int)(value.Fraction * 100)}%";
        progressFill.Width = 598 * value.Fraction;
        ToolTip.SetTip(progressText, value.Detail);
    }

    private Task<string?> Pick(string title, bool folder, bool launcher = false) => pickFile(title, folder, launcher);

    private async Task<string?> NativePick(string title, bool folder, bool launcher)
    {
        if (folder)
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
            return dirs.FirstOrDefault()?.TryGetLocalPath();
        }
        var type = launcher ? new FilePickerFileType("Game launcher")
            { Patterns = engine.Store.IsMac ? ["*.app"] : OperatingSystem.IsWindows() ? ["*.exe"] : ["*.AppImage", "AppRun"],
              AppleUniformTypeIdentifiers = engine.Store.IsMac ? ["com.apple.application-bundle"] : null }
            : new FilePickerFileType("Xbox 360 disc image") { Patterns = ["*.iso", "*.ISO"] };
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            { Title = title, FileTypeFilter = [type], AllowMultiple = false });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task ChooseBase(Title t, bool folder, bool reopen = false)
    {
        if (draft is not { } plan) return;
        string? path = await Pick(t.Media + (folder ? " folder" : " ISO"), folder);
        if (path == null) return;
        var source = folder ? t.RequireDisc(path) : path;
        if (!folder) await Task.Run(() => DiscMedia.Require(source, t));
        if (draft != plan || operation != null || closing) return;
        if (!folder && (source == plan.Maps || plan.Sources.GetValueOrDefault(t.Other.Id) == source))
            throw new InvalidDataException($"Choose a separate image for the {t.Media}.");
        plan.Sources[t.Id] = source;
        Dismiss();
        Draw();
        if (reopen) InstallOptions();
    }

    private void ChooseMaps()
    {
        var plan = draft!;
        bool missingBase = selected == Games.Odst && State.Halo3.Install == null && !plan.Sources.ContainsKey(Game.Halo3);
        var panel = Panel("ODST Disc 2", engine.Store.IsMac
            ? "Disc 2 adds multiplayer maps to Halo 3. ODST Campaign and Firefight are unavailable on Mac."
            : "Disc 2 adds multiplayer maps to Halo 3. ODST Campaign and Firefight only require Disc 1.");
        if (State.Halo3.Install is { Managed: false })
            panel.Children.Add(Row("Manage maps in the linked Halo 3 setup", () => StartSingle(new(Games.Halo3, Operation.Repair))));
        else if (missingBase)
        {
            panel.Children.Add(Info("Include your Halo 3 game disc in this installation to add the maps."));
            panel.Children.Add(Row("Choose Halo 3 ISO", () => Run(() => ChooseBase(Games.Halo3, false))));
            panel.Children.Add(Row("Choose extracted Halo 3 folder", () => Run(() => ChooseBase(Games.Halo3, true))));
        }
        else
        {
            void Choose(bool folder) => Run(async () =>
            {
                var source = await Pick("ODST Disc 2 (Multiplayer / Mythic)", folder);
                if (source == null) return;
                await Task.Run(() => DiscMedia.Require(source, Games.Halo3, true));
                if (draft != plan || operation != null || closing) return;
                if (plan.Sources.Values.Contains(source))
                    throw new InvalidDataException("Choose the separate ODST multiplayer disc.");
                plan.Maps = source;
                Dismiss();
                Draw();
            });
            panel.Children.Add(Row(HasMaps ? "Choose replacement Disc 2 ISO" : "Choose Disc 2 ISO", () => Choose(false)));
            panel.Children.Add(Row("Choose extracted Disc 2 folder", () => Choose(true)));
            if (plan.Maps != null) panel.Children.Add(Row("Clear selection", () => { plan.Maps = null; Dismiss(); Draw(); }));
        }
        ShowModal(panel);
    }

    private void InstallOptions()
    {
        var plan = draft!;
        var t = plan.Main;
        var panel = Panel("Install Options", t.Media);
        if (plan.Sources.TryGetValue(t.Id, out var source)) panel.Children.Add(Info(source));
        panel.Children.Add(Row("Choose ISO", () => Run(() => ChooseBase(t, false))));
        panel.Children.Add(Row("Choose extracted folder", () => Run(() => ChooseBase(t, true))));
        if (State[t].Install == null) panel.Children.Add(Row("Link an existing installation", () => Run(() => BrowseInstall(t))));
        if (State[t].Install == null)
            panel.Children.Add(Row("Update channel   ·   " + State[t].Branch, SelectChannel));
        if (engine.Store.Platform.Supports(t.Other) && State[t.Other].Install == null)
        {
            if (!plan.Both)
            {
                panel.Children.Add(Row("Also install " + t.Other.Name + " from ISO", () => Run(() => ChooseBase(t.Other, false, true))));
                panel.Children.Add(Row("Also install " + t.Other.Name + " from folder", () => Run(() => ChooseBase(t.Other, true, true))));
            }
            else
            {
                panel.Children.Add(Info(t.Other.Name + "   " + plan.Sources[t.Other.Id]));
                panel.Children.Add(Row("Leave " + t.Other.Name + " out", () =>
                {
                    plan.Sources.Remove(t.Other.Id);
                    if (t.Other == Games.Halo3) plan.Maps = null;
                    Draw();
                    InstallOptions();
                }));
            }
        }
        panel.Children.Add(Info("Library   " + plan.Root));
        panel.Children.Add(Row("Change library folder", () => Run(async () =>
        {
            var path = await Pick("Choose a library for new game files", true);
            if (path == null) return;
            plan.Root = path;
            InstallOptions();
        })));
        if (DesktopIntegration.Available && !DesktopIntegration.Installed)
            panel.Children.Add(Row((plan.Desktop ? "✓  " : "") + "Install Halo Reloaded for this user", () =>
            {
                plan.Desktop = !plan.Desktop;
                InstallOptions();
            }));
        panel.Children.Add(Row("Done", () => { Dismiss(); Draw(); }, true));
        ShowModal(panel);
    }

    private async Task InstallSelected()
    {
        if (draft == null || operation != null) return;
        var plan = draft;
        if (State.Offline && (State[plan.Main].Install == null || plan.Both))
        {
            Message("Working offline", "Choose Go online in the menu to download a new game, or link an existing installation in Install Options.");
            return;
        }
        if (!plan.Sources.ContainsKey(plan.Main.Id))
        {
            await ChooseBase(plan.Main, false);
            if (draft != plan || operation != null || !plan.Sources.ContainsKey(plan.Main.Id)) return;
        }
        if (plan.Root != State.Root) engine.Store.Save(State with { Root = plan.Root });
        if (plan.Desktop && !DesktopIntegration.Installed) DesktopIntegration.Install();
        var jobs = new List<Job>();
        foreach (var t in new[] { plan.Main, plan.Main.Other })
        {
            if (!plan.Sources.TryGetValue(t.Id, out var path)) continue;
            string? extra = t == Games.Halo3 ? plan.Maps ?? (engine.Store.IsMac && HasMaps ? null : State[t].LastMythic) : null;
            jobs.Add(new(t, State[t].Install == null ? Operation.Install : Operation.Prepare, path, extra));
        }
        if (plan.Maps != null && !plan.Sources.ContainsKey(Game.Halo3))
            jobs.Add(new(Games.Halo3, Operation.Maps, Mythic: plan.Maps));
        await Execute(jobs);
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

    private async Task Execute(IReadOnlyList<Job> jobs)
    {
        if (operation != null || launching) return;
        page = Page.Library;
        Dismiss();
        checks?.Cancel();
        using var cancel = new CancellationTokenSource();
        operation = cancel;
        int completed = 0;
        string? error = null;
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
                work = new(0, "Starting");
                Draw();
                int lastPercent = -1;
                await engine.Run(job, status =>
                {
                    int percent = (int)(status.Fraction * 100);
                    if (Interlocked.Exchange(ref lastPercent, percent) == percent) return;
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
        catch (Exception ex) { error = Explain(ex); }
        finally
        {
            operation = null;
            work = null;
            updating = null;
            progressFill = null;
            progressText = null;
            paintUpdate = null;
            if (completed > 0 || cancelled)
            {
                draft = null;
                selected = completed > 0 ? first : Games.For(State.Selected);
                if (selected.Id != State.Selected) Safely(() => engine.Store.Save(State with { Selected = selected.Id }));
            }
            else if (draft != null) selected = draft.Main;
            Draw();
            if (automatic && completed > 0) { ReadPlayers(); CheckProfileHealth(); }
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
            Message(next.Name + (cancelled ? " cancelled" : " setup"), status + (error ?? "You can install the other game later."));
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
        string detail = game.Managed ? "Your saves and settings stay in place." :
            "Halo Reloaded will install the updated game in your library and use your existing profile, saves and settings. " +
            "Your original installation stays available.";
        var panel = Panel(switching ? $"Switch {title.Name} to {slot.Branch}?" : "Update " + title.Name,
            $"{game.Version}   →   {release.Version}     ·     {release.Size / 1048576d:0.0} MB\n" +
            (older ? "This will install an older version. " : current == null ? "The installed version is unknown. " : "") + detail);
        panel.Children.Add(Row(switching ? "Switch version" : "Update", () =>
            StartSingle(new(title, Operation.Update, Target: release)), true));
        panel.Children.Add(Row("Later", Dismiss));
        ShowModal(panel);
    }
}
