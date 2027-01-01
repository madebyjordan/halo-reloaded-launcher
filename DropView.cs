using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using static HaloReloaded.Paper;
using Games = HaloReloaded.Title;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private const string WrongDisc = "That can’t be used here";
    private readonly Border dropFrame = new()
    {
        BorderThickness = new Thickness(4), Background = Ink("#1A4AA6E2"), IsHitTestVisible = false, IsVisible = false, ZIndex = 1
    };

    private bool Occupied => operation != null || launching || recoveryRequired || closing;
    private bool CanDrop => !Occupied && page == Page.Library && (modal == null || modalTakesFiles);

    private void AcceptDrops()
    {
        stage.Children.Add(dropFrame);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            bool useful = CanDrop && e.DataTransfer.Contains(DataFormat.File);
            e.DragEffects = useful ? DragDropEffects.Copy : DragDropEffects.None;
            dropFrame.BorderBrush = Ink(Highlight);
            dropFrame.IsVisible = useful;
        });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => dropFrame.IsVisible = false);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            dropFrame.IsVisible = false;
            var paths = (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
            if (paths.Length > 0 && CanDrop) Run(() => UseFiles(paths), WrongDisc);
        });
    }

    private void UseExisting(Title t) => Run(async () =>
    {
        string? path = await Pick($"Choose the folder with your {t.Name} files", true);
        if (path != null) await UseFiles([path]);
    }, WrongDisc);

    // Work out what each file is, so players never need to say whether a folder is a game or a disc,
    // or which disc goes in which slot.
    internal async Task UseFiles(IReadOnlyList<string> paths)
    {
        if (Occupied) return;
        var (before, dialog) = (draft, modal);
        FileSearch.Result found;
        Cursor = new Cursor(StandardCursorType.Wait);
        try { found = await Task.Run(() => FileSearch.Look(engine.Store, paths)); }
        finally { Cursor = Cursor.Default; }
        if (Occupied || draft != before || modal != dialog) return;

        var games = found.Games.Where(g => State[g.Title].Install == null).ToList();
        var discs = found.Discs.Where(d => GameOf(d.Kind) is not { } t || games.All(g => g.Title != t)).ToList();
        // Another copy of a game that is already here can still supply its disc.
        foreach (var (t, path) in found.Games.Where(g => State[g.Title].Install != null))
            if (discs.All(d => GameOf(d.Kind) != t) && GamePaths.FindDisc(t, Path.GetDirectoryName(path)) is { } disc)
                discs.Add(new(disc, t == Games.Halo3 ? DiscKind.Halo3 : DiscKind.Campaign, 0));
        if (engine.Store.IsMac && discs.RemoveAll(d => d.Kind == DiscKind.Campaign) > 0 && discs.Count + games.Count == 0)
            throw new InvalidDataException("ODST is coming to Mac later.");
        if (found.Games.Count + discs.Count == 0)
            throw new InvalidDataException("Choose a Halo 3 or ODST disc image (.iso), an extracted disc, or an installed game.");
        // An extracted disc is ready to use. Its image would only be extracted again.
        foreach (var kind in discs.Where(d => Directory.Exists(d.Path)).Select(d => d.Kind).Distinct().ToArray())
            discs.RemoveAll(d => d.Kind == kind && !Directory.Exists(d.Path));

        // Several copies of the same thing. Only the player knows which one they want.
        var choices = games.Select(g => (Name: g.Title.Name, g.Path))
            .Concat(discs.Select(d => (Name: d.Kind == DiscKind.Mythic ? "Disc 2" : GameOf(d.Kind)!.Media, d.Path))).ToArray();
        if (choices.GroupBy(c => c.Name).FirstOrDefault(g => g.Count() > 1) is { } same)
        {
            var panel = Panel($"Which {same.Key}?");
            foreach (var (_, path) in same)
            {
                var row = Row(path, () =>
                {
                    Dismiss();
                    Run(() => UseFiles(choices.Where(c => c.Name != same.Key).Select(c => c.Path).Append(path).ToArray()), WrongDisc);
                });
                RowText(row).TextTrimming = TextTrimming.PathSegmentEllipsis;
                ToolTip.SetTip(row, path);
                panel.Children.Add(row);
            }
            ShowModal(panel);
            return;
        }
        foreach (var (title, path) in games)
        {
            var plan = draft;
            LinkExisting(title, path);
            if (plan == null || plan.Main == title) continue;
            // Adding the other game does not end the setup in progress.
            plan.Sources.Remove(title.Id);
            (draft, selected) = (plan, plan.Main);
        }
        if (discs.Count > 0) Place(discs);
        else if (games.Count > 0) Draw();
        else AlreadyInstalled(found.Games.Select(g => g.Title));
    }

    private static Title? GameOf(DiscKind kind) => kind switch
    {
        DiscKind.Halo3 => Games.Halo3, DiscKind.Campaign => Games.Odst, _ => null
    };

    private void AlreadyInstalled(IEnumerable<Title> titles)
    {
        var names = titles.Select(t => t.Name).Distinct().ToArray();
        Message(string.Join(" and ", names) + (names.Length > 1 ? " are" : " is") + " already installed",
            "To set it up from another disc, open Settings.");
    }

    // Put each disc in its slot on the setup screen. Open that screen when it is needed.
    private void Place(IReadOnlyList<DiscMedia.Found> discs)
    {
        var bases = discs.Where(d => GameOf(d.Kind) != null).ToDictionary(d => GameOf(d.Kind)!);
        var maps = discs.FirstOrDefault(d => d.Kind == DiscKind.Mythic);
        if (draft == null)
        {
            foreach (var (t, disc) in bases.Where(b => State[b.Key].Install != null).ToArray())
            {
                // The file overview asks for this disc by name, and a lost disc needs any copy of it.
                bool wanted = filesFor == t || engine.Store.ResolveDisc(t) == null;
                if (wanted && Directory.Exists(disc.Path) && !engine.Store.IsMac)
                {
                    Connect(t, disc.Path, false);
                    bases.Remove(t);
                    if (bases.Count == 0 && maps.Path == null) return;
                }
                else if (!wanted || !State[t].Install!.Managed) bases.Remove(t);
            }
            if (bases.Count == 0 && maps.Path == null)
            {
                AlreadyInstalled(discs.Select(d => GameOf(d.Kind)!));
                return;
            }
            BeginSetup(bases.Keys.FirstOrDefault() ?? Games.Halo3, discover: false);
        }
        var plan = draft!;
        int used = 0;
        foreach (var (t, disc) in bases)
        {
            if (t != plan.Main && State[t].Install != null) continue;
            plan.Sources[t.Id] = disc.Path;
            plan.Sizes[disc.Path] = disc.Bytes;
            used++;
        }
        string? problem = null;
        if (maps.Path != null)
        {
            if (State.Halo3.Install is { Managed: false }) problem = "Add it in Halo 3’s own setup.";
            else if (State.Halo3.Install == null && plan.Main != Games.Halo3 && !plan.Sources.ContainsKey(Game.Halo3))
                problem = "It adds maps to Halo 3. Add your Halo 3 disc too.";
            else
            {
                plan.Maps = maps.Path;
                plan.Sizes[maps.Path] = maps.Bytes;
            }
        }
        page = Page.Library;
        Dismiss();
        Draw();
        MeasureSpace(plan);
        if (problem != null) Message("That’s ODST Disc 2", problem);
        else if (used == 0 && maps.Path == null) AlreadyInstalled(bases.Keys);
    }
}
