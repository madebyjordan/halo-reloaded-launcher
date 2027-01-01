using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using static HaloReloaded.Paper;
using Games = HaloReloaded.Title;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private void SearchDiscs(Draft plan, bool requested)
    {
        if (plan.Searching) return;
        plan.Searching = true;
        Draw();
        var token = lifetime.Token;
        var root = plan.Root;
        Run(async () =>
        {
            var roots = engine.Store.Isolated ? [root] : DiscDiscovery.Locations(root, requested);
            List<DiscMedia.Found> found;
            try { found = await Task.Run(() => DiscDiscovery.Find(roots, token), token); }
            finally { plan.Searching = false; }
            if (draft != plan || closing || operation != null) return;
            plan.Detected = found.Where(d => GameOf(d.Kind) is { } title
                ? title == plan.Main || (engine.Store.Platform.Supports(title) && State[title].Install == null)
                : plan.Main == Games.Halo3 && !HasMaps).ToArray();
            var primary = plan.Detected.Where(d => GameOf(d.Kind) == plan.Main).ToArray();
            if (primary is [var disc] && !plan.Sources.ContainsKey(plan.Main.Id) && modal == null && page == Page.Library)
            {
                plan.Sources.Add(plan.Main.Id, disc.Path);
                plan.Sizes[disc.Path] = disc.Bytes;
                MeasureSpace(plan);
            }
            if (page == Page.Library) Draw();
        }, "Could not search for discs");
    }

    private void DrawDiscovery(Draft plan)
    {
        if (plan.Searching)
        {
            canvas.At(Label("Looking for discs…", 20, Gray, width: 600, align: TextAlignment.Center), 340, 161);
            return;
        }
        var discs = plan.Detected;
        var rescan = TextButton(discs == null ? "Find discs" : "Search again", () => SearchDiscs(plan, true), Ice, 20);
        ToolTip.SetTip(rescan, "Check mounted discs, removable drives, Downloads, Desktop and your game library.");
        if (discs == null) canvas.At(rescan, 640 - Breadth(rescan) / 2, 159);
        else
        {
            Control result = discs.Length == 0 ? Label("No discs found", 20, Gray)
                : TextButton(discs.Length == 1 ? "1 disc found" : $"{discs.Length} discs found",
                    () => DetectedDiscs(plan, 0), Highlight, 20);
            double start = 640 - (Breadth(rescan) + Breadth(result) + 28) / 2;
            canvas.At(result, start, 159);
            canvas.At(rescan, start + Breadth(result) + 28, 159);
        }
    }

    private void DetectedDiscs(Draft plan, int start)
    {
        var list = plan.Detected!;
        var panel = Panel("Detected discs", "Choose a source to add it to this installation.");
        foreach (var disc in list.Skip(start).Take(4))
        {
            string label = (GameOf(disc.Kind)?.Media ?? "ODST Disc 2 maps") + "   ·   " + disc.Path;
            var button = Row(label, () =>
            {
                if (!Path.Exists(disc.Path))
                {
                    Dismiss();
                    SearchDiscs(plan, true);
                    return;
                }
                Place([disc]);
            });
            RowText(button).TextTrimming = TextTrimming.PathSegmentEllipsis;
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, disc.Path);
            panel.Children.Add(button);
        }
        if (start > 0) panel.Children.Add(Row("Previous", () => DetectedDiscs(plan, start - 4)));
        if (start + 4 < list.Length) panel.Children.Add(Row("Next", () => DetectedDiscs(plan, start + 4)));
        ShowModal(panel, takesFiles: true);
    }
}
