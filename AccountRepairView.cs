using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using static HaloReloaded.Paper;
using Games = HaloReloaded.Title;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private string? repairedPlayer;

    private void SearchForProfiles() => SearchForProfiles(null);

    private void SearchAnotherFolder() => Run(async () =>
    {
        string? folder = await Pick("Search a folder for Halo Reloaded profiles", true);
        if (folder != null && !closing) SearchForProfiles(folder);
    });

    private void SearchForProfiles(string? folder)
    {
        RepairAccount[] accounts = [];
        ProfileWork("Searching for profiles", (recovery, _, token) => accounts = recovery.SearchAccounts(token, folder),
            () => ChooseRepairAccount(accounts), refresh: false,
            detail: folder == null
                ? "Looking for players in game folders, previous installations and local backups…"
                : "Looking for profiles and backups in the selected folder…",
            failed: RepairFailed);
    }

    private void ChooseRepairAccount(RepairAccount[] accounts)
    {
        if (accounts.Length == 0)
        {
            var empty = Panel("No profiles found",
                "Reconnect any drive you used to play on and search again. You can also choose a folder or import a backup.");
            empty.Children.Add(Row("Search again", SearchForProfiles, true));
            empty.Children.Add(Row("Search another folder", SearchAnotherFolder));
            empty.Children.Add(Row("Import profile", ImportProfile));
            empty.Children.Add(Row("Enter a gamertag", CreateProfile));
            ShowModal(empty);
            return;
        }
        var panel = Panel("Choose your profile",
            engine.Store.IsMac ? "Select your gamertag. We’ll back up your files and restore your Halo 3 profile." :
            "Select your gamertag. We’ll back up your files, recover missing progress and reconnect both games.");
        foreach (var account in accounts) panel.Children.Add(AccountButton(account));
        panel.Children.Add(TextButton("Can’t find your profile?", MoreRepairOptions, Highlight, 20));
        ShowModal(panel);
    }

    private Button AccountButton(RepairAccount account)
    {
        bool current = account.Name == engine.Profiles.Name;
        var row = Surface(600, 78);
        row.At(new Border
        {
            Width = 600, Height = 78, Background = Ink(current ? "#284C7794" : "#12ABCDEF"),
            BorderBrush = Ink(Highlight), BorderThickness = new Thickness(current ? 3 : 0, 0, 0, 0)
        }, 0, 0);
        row.At(new Border
        {
            Width = 46, Height = 46, Background = Ink(current ? "#285F8EAA" : "#243D536B"),
            Child = Label(account.Name[..1].ToUpperInvariant(), 29, Highlight, FontWeight.Bold, align: TextAlignment.Center)
        }, 15, 16);
        row.At(Label(account.Name, 25, White, FontWeight.Bold, width: 375), 78, 9);
        if (current) row.At(Label("Current", 18, Highlight, width: 100, align: TextAlignment.Right), 451, 13);
        string games = string.Join(" + ", engine.Store.Titles.Where(account.HasProgress).Select(t => t.Name));
        var details = new List<string>();
        if (games.Length > 0) details.Add(games);
        if (account.Copies.All(c => !c.HasProgress) && account.Backups.Length > 0) details.Add("Local backup");
        if (details.Count == 0) details.Add("Saved gamertag");
        if (account.LastActive is { } last) details.Add(last.ToLocalTime().ToString("dd MMM yyyy"));
        row.At(Label(string.Join("   ·   ", details), 19, "#B3C5D9", width: 480), 78, 41);
        row.At(Label("›", 32, Highlight), 570, 17);
        var button = Hit("Repair as " + account.Name, row, () => ProfileWork("Repairing " + account.Name,
            (r, _, token) => r.RepairAccount(account, token),
            () =>
            {
                page = Page.Library;
                repairedPlayer = engine.Profiles.Name;
                Draw();
            },
            detail: "Backing up your progress and checking your profile. Keep the game closed until repair finishes.",
            failed: RepairFailed));
        button.Classes.Add("action-row");
        return button;
    }

    private void MoreRepairOptions()
    {
        var panel = Panel("Find another profile",
            "If your previous installation is on a different drive, connect it and search again.");
        panel.Children.Add(Row("Search again", SearchForProfiles, true));
        panel.Children.Add(Row("Search another folder", SearchAnotherFolder));
        panel.Children.Add(Row("Import profile", ImportProfile));
        panel.Children.Add(Row("Enter a gamertag", CreateProfile));
        panel.Children.Add(Row("More recovery options", () => RecoveryOptions(Recovery.Inspect(engine.Profiles))));
        ShowModal(panel);
    }

    private void RepairFailed(Exception error)
    {
        var panel = Panel("Couldn’t finish repair", Explain(error));
        panel.Children.Add(Row("Search again", SearchForProfiles, true));
        panel.Children.Add(Row("Search another folder", SearchAnotherFolder));
        panel.Children.Add(Row("Restore previous backup", BrowseBackups));
        panel.Children.Add(Row("More recovery options", () => RecoveryOptions(Recovery.Inspect(engine.Profiles))));
        panel.Children.Add(Row("Back to profile", ProfileDialog));
        ShowModal(panel);
    }
}
