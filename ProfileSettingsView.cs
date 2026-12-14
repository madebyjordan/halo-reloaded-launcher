using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using static HaloReloaded.Paper;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private const int SettingsPageSize = 3;
    private int firstSetting;
    private string? syncCode;
    private TextBlock? timeLeft;

    private void DrawProfileTools()
    {
        var profiles = engine.Profiles;
        scoreLabels.Clear();
        createdLabels.Clear();
        firstSetting = Math.Min(firstSetting, (profiles.Names.Length - 1) / SettingsPageSize * SettingsPageSize);
        int y = 206;
        foreach (var name in profiles.Names.Skip(firstSetting).Take(SettingsPageSize))
        {
            var row = Surface(620, 48);
            row.At(Graphic("profile", 48, 48), 0, 0);
            row.At(Label(name, 24, Accent, width: 330), 68, -2);
            row.At(new Border
            {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = Ink("#B3FFFFFF"),
                Child = Label("G", 13, "#0B0F14", FontWeight.Bold, align: TextAlignment.Center)
            }, 68, 33);
            scoreLabels[name] = row.At(Label("—", 16, "#E6FFFFFF"), 86, 30);
            createdLabels[name] = row.At(Label("", 20, Accent, width: 200, align: TextAlignment.Right), 418, 11);
            var use = Hit("Use profile " + name, row, () => Safely(() => ActivateProfile(name)));
            ToolTip.SetTip(use, name == profiles.Name ? name + " · Current profile" : "Use " + name);
            canvas.At(use, 480, y);
            var edit = Surface(48, 48);
            edit.At(Label("Edit", 20, MenuBlue), 10, 11);
            canvas.At(Hit("Edit " + name, edit, () => Safely(() => EditPlayer(name))), 1108, y);
            y += 71;
        }
        UpdateCardScores();
        ReadCardScores();
        if (firstSetting > 0)
            canvas.At(TextButton("Previous", () => { firstSetting -= SettingsPageSize; Draw(); }, MenuBlue, 19), 1010, 411);
        if (firstSetting + SettingsPageSize < profiles.Names.Length)
            canvas.At(TextButton("Next", () => { firstSetting += SettingsPageSize; Draw(); }, MenuBlue, 19), 1108, 411);

        Heading("Sync Profiles", 433);
        var description = Label(syncCode == null
            ? "Copy a profile once between two devices\non the same local network."
            : "Enter this code on your new device,\nthen confirm the matching number here.", 20, MenuBlue, width: 415);
        description.MaxLines = 2;
        canvas.At(description, 480, 505);
        if (syncCode != null)
        {
            foreach (var button in canvas.Children.OfType<Button>()) button.IsEnabled = false;
            canvas.At(new Border
            {
                Width = 96, Height = 52, BorderThickness = new Thickness(2), BorderBrush = Ink("#62BDFD"),
                Child = Label(syncCode, 20, "#62BDFD", align: TextAlignment.Center)
            }, 907, 504);
            var stop = Surface(123, 50);
            stop.At(new Border
            {
                Width = 123, Height = 50, BorderThickness = new Thickness(1),
                BorderBrush = Ink("#2E3639"), Background = Ink("#16212C")
            }, 0, 0);
            timeLeft = stop.At(Label("5:00", 20, Accent), 13, 12);
            stop.At(Label("Cancel", 20, MenuBlue), 56, 12);
            canvas.At(Hit("Cancel", stop, () => operation?.Cancel()), 1023, 505);
            return;
        }
        MenuButton("Get code", "Get code", 907, 505, 108, ChooseSyncProfile);
        MenuButton("Enter code", "Enter code", 1023, 505, 123, EnterSyncCode, true);
        canvas.At(TextButton("Switch profile", () => Safely(SwitchProfile), Accent, 18), 480, 601);
        canvas.At(TextButton("Create Profile", CreateProfile, Accent, 18), 612, 601);
        canvas.At(TextButton("Repair profile", () => Safely(SearchForProfiles), profileHealth?.Attention == true ? Highlight : Accent, 18), 744, 601);
        canvas.At(TextButton("Back up now", BackUpNow, Accent, 18), 870, 601);
        canvas.At(TextButton("Restore previous backup", () => Safely(BrowseBackups), Accent, 18), 986, 601);
    }

    private void EditPlayer(string name)
    {
        if (name == engine.Profiles.Name) { ProfileDialog(); return; }
        var panel = Panel("Edit " + name, "Switch to " + name + " to manage this profile and its backups.");
        panel.Children.Add(Row("Switch and edit", () =>
        {
            engine.SelectProfile(name);
            repairedPlayer = null;
            profileHealth = null;
            records.Clear();
            Draw();
            ReadPlayers();
            ProfileDialog();
        }, true));
        panel.Children.Add(Row("Cancel", Dismiss));
        ShowModal(panel);
    }
}
