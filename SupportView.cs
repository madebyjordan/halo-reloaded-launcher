using System.Text;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    // Support text that is safe to paste in public. Logs stay out because they can hold player names.
    internal static string Redact(string text, string home) => home.Length < 4 ? text : text.Replace(home, "~",
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private string SupportDetails(string? problem = null)
    {
        var text = new StringBuilder($"Halo Reloaded v{LauncherRelease.Display} ({engine.Store.Platform})\n");
        foreach (var t in engine.Store.Titles)
        {
            var slot = State[t];
            if (slot.Install is not { } game) { text.Append($"{t.Name}: not installed\n"); continue; }
            text.Append($"{t.Name}: {VersionName(game)}, {slot.Branch}, {Origin(game).ToLowerInvariant()}, " +
                $"game disc {(engine.Store.ResolveDisc(t) == null ? "not found" : "found")}");
            if (t == HaloReloaded.Title.Halo3) text.Append(HasMaps ? ", Disc 2 maps installed" : ", no Disc 2 maps");
            text.Append('\n');
        }
        if (SignInRecord.Read(engine.Profiles.Halo3) is { } signIn) text.Append(signIn.Support).Append('\n');
        if (!string.IsNullOrWhiteSpace(problem)) text.Append('\n').Append(problem.Trim()).Append('\n');
        return Redact(text.ToString(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    private Button CopyDetails(string? problem = null, double width = 600)
    {
        Button row = null!;
        return row = Row("Copy details", () => Run(async () =>
        {
            string details = SupportDetails(problem);
            if (Clipboard is not { } clipboard) { Message("Details", details); return; }
            await clipboard.SetTextAsync(details);
            RowText(row).Text = "Copied";
            DispatcherTimer.RunOnce(() => RowText(row).Text = "Copy details", TimeSpan.FromSeconds(2));
        }), width: width);
    }

    // The games have a report form. Fill in what the launcher knows, so nothing has to be copied across.
    internal static Uri ReportPage(Title? game, string? version, string details) => new(game == null
        ? LauncherRelease.Project + "/issues/new?body=" + Uri.EscapeDataString(details)
        : $"https://github.com/{game.Repo}/issues/new?template=bug_report.yml&version={Uri.EscapeDataString(version ?? "")}" +
            "&logs=" + Uri.EscapeDataString(details));

    private void AddSupport(StackPanel panel, string problem, string logs, Title? game)
    {
        string details = SupportDetails(problem);
        panel.Children.Add(Side(CopyDetails(problem, 296), Row("Open log folder", () => OpenGameFolder(logs), width: 296)));
        panel.Children.Add(Row("Report an issue", () => OpenPage(
            ReportPage(game, game == null ? null : State[game].Install?.Version, details), "Report an issue")));
    }

    // Playing again cannot help when the program is broken. Repairing it can.
    private void GameDamaged(Title t, RunResult result)
    {
        var panel = Panel(t.Name + " is damaged", "Your saves and settings are kept.");
        panel.Children.Add(Row(State.Offline ? "Go online and repair" : "Repair", () =>
        {
            Dismiss();
            if (Installed is not { } game || selected != t) return;
            if (State.Offline) ToggleOffline();
            if (engine.Reclaim(t) == null) DiscMissing(t);
            else StartSingle(new(t, Operation.Repair));
        }, true));
        panel.Children.Add(CopyDetails($"{t.Name} is damaged\n{result.Message}\nExit code {result.ExitCode}"));
        ShowModal(panel);
    }

    private void GameClosed(Title t, RunResult result)
    {
        string data = engine.Profiles[t].Paths.Data;
        string problem = $"{result.Message}\nExit code {result.ExitCode}".Trim();
        var panel = Panel(t.Name + " closed unexpectedly", problem);
        panel.Children.Add(Row("Play again", () =>
        {
            Dismiss();
            if (selected == t) PrimaryAction();
        }, true));
        AddSupport(panel, result.PlayFailure(t, data) + "\n" + problem, data, t);
        ShowModal(panel);
    }
}
