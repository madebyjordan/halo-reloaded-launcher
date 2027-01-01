using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using static HaloReloaded.Paper;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private const int SettingsPageSize = 3;
    private int firstSetting;

    private void DrawProfileTools()
    {
        var profiles = engine.Profiles;
        scoreLabels.Clear();
        createdLabels.Clear();
        if (linkCode != null)
        {
            foreach (var button in canvas.Children.OfType<Button>()) button.IsEnabled = false;
            Heading("Link " + profiles.Name, 192);
            canvas.At(new PairingQr(linkCode), 480, 269);
            canvas.At(Label("Android  ›  Link profile  ›  Scan QR code", 21, White, width: 405), 751, 277);
            canvas.At(Label("Or enter this code in the launcher", 20, MenuBlue, width: 404), 751, 323);
            canvas.At(Label(linkCode, 46, Ice, FontWeight.Bold, 5), 750, 358);
            canvas.At(Label("Only approve if the numbers match.", 20, MenuBlue, width: 404), 751, 455);
            timeLeft = canvas.At(Label("5:00", 22, Accent), 751, 535);
            MenuButton("Cancel", "Cancel", 1023, 523, 123, () => operation?.Cancel());
            return;
        }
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
            use.Classes.Add("profile-row");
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

        Heading("Your devices", 433);
        DrawDevices();
        MenuButton("Get code", "QR / code", 907, 505, 108, GetCode, tip: "Link Android or another device");
        MenuButton("Enter code", "Enter code", 1023, 505, 123, () => EnterCode(), true);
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
