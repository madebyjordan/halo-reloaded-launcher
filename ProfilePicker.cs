using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static HaloReloaded.Paper;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private const int ProfilesPerPage = 4;
    private readonly Dictionary<string, long?> profileScores = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset?> profileDates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> createdLabels = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Button> cards = [];
    private int firstPlayer, scoreRequest;

    private void SwitchProfile()
    {
        if (engine.Busy || operation != null || recoveryRequired) return;
        engine.RefreshProfiles();
        if (page != Page.Players) pickerReturn = page;
        profileScores.Clear();
        var profiles = engine.Profiles;
        int active = Array.FindIndex(profiles.Names, n => n.Equals(profiles.Name, StringComparison.OrdinalIgnoreCase));
        firstPlayer = Math.Max(0, active) / ProfilesPerPage * ProfilesPerPage;
        OpenPage(Page.Players);
        ReadCardScores();
    }

    private void ReadCardScores()
    {
        var snapshot = State;
        var store = engine.Store;
        int request = ++scoreRequest;
        string[] names = scoreLabels.Keys.Where(name => !profileScores.ContainsKey(name)).ToArray();
        if (names.Length == 0) return;
        Run(async () =>
        {
            var scores = await Task.Run(() =>
            {
                var totals = new Dictionary<string, (long? Score, DateTimeOffset? Created)>();
                // Read the local achievement table at most once per title for the visible cards.
                var tables = new Dictionary<string, Dictionary<int, int>?>();
                foreach (var name in names)
                {
                    if (Volatile.Read(ref scoreRequest) != request) break;
                    var profile = PlayerProfiles.Discover(store, snapshot with { Profile = name });
                    var total = Gamerscore.Read(store, snapshot, profile, tables).Total;
                    DateTimeOffset? created = snapshot.ProfileCreated?.TryGetValue(name, out var date) == true ? date : null;
                    if (created == null)
                        foreach (var title in store.Titles)
                        {
                            var folder = new DirectoryInfo(Path.Combine(profile[title].Paths.Profiles, profile[title].Xuid));
                            if (folder.Exists && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                                folder.CreationTimeUtc.Year > 1970 && (created == null || folder.CreationTimeUtc < created))
                                created = folder.CreationTimeUtc;
                        }
                    totals[name] = (total, created);
                }
                return totals;
            });
            if (closing || page is not (Page.Players or Page.Profiles) || scoreRequest != request) return;
            foreach (var (name, entry) in scores)
            {
                profileScores[name] = entry.Score;
                profileDates[name] = entry.Created;
            }
            UpdateCardScores();
        });
    }

    private readonly Dictionary<string, TextBlock> scoreLabels = new(StringComparer.OrdinalIgnoreCase);

    private void UpdateCardScores()
    {
        foreach (var (name, label) in scoreLabels)
            label.Text = profileScores.GetValueOrDefault(name)?.ToString() ?? "—";
        foreach (var (name, label) in createdLabels)
            if (profileDates.GetValueOrDefault(name) is { } date)
                label.Text = "Created " + date.ToLocalTime().ToString("dd'/'MM'/'yy");
    }

    private void MoveProfileFocus(int step)
    {
        int focused = cards.FindIndex(c => c.IsFocused);
        if (focused >= 0 && focused + step >= 0 && focused + step < cards.Count)
        {
            cards[focused + step].Focus(NavigationMethod.Tab);
            return;
        }
        if (focused < 0 && cards.Count > 0)
            cards[step > 0 ? 0 : cards.Count - 1].Focus(NavigationMethod.Tab);
        else PageProfiles(step);
    }

    private void PageProfiles(int step)
    {
        int next = firstPlayer + step * ProfilesPerPage;
        if (next >= 0 && next < engine.Profiles.Names.Length)
        {
            firstPlayer = next;
            Draw();
            ReadCardScores();
            var card = cards[step > 0 ? 0 : cards.Count - 1];
            if (usingPad) FocusPad(card);
            else card.Focus(NavigationMethod.Tab);
        }
    }

    private void DrawProfiles()
    {
        var profiles = engine.Profiles;
        canvas.At(Label("PROFILES", 28, "#9EC2F0", tracking: 2.8, width: 1280, align: TextAlignment.Center), 0, 212);
        firstPlayer = Math.Min(firstPlayer, Math.Max(0, profiles.Names.Length - 1) / ProfilesPerPage * ProfilesPerPage);
        var visible = profiles.Names.Skip(firstPlayer).Take(ProfilesPerPage).ToArray();
        int x = (1280 - (visible.Length + 1) * 192) / 2;
        cards.Clear();
        scoreLabels.Clear();
        if (firstPlayer > 0)
            canvas.At(TextButton("Previous", () => PageProfiles(-1), Accent, 21), x - 100, 368);
        foreach (string name in visible)
        {
            var card = Surface(174, 185);
            bool active = name.Equals(profiles.Name, StringComparison.OrdinalIgnoreCase);
            if (active) card.At(new Border { Width = 174, Height = 185, Background = Ink("#00182B") }, 0, 0);
            card.At(Graphic("profile", 64, 64), 55, 31);
            var tag = Label(name, 24, "#B3FFFFFF");
            card.At(new Viewbox { Width = 158, Height = 31, StretchDirection = StretchDirection.DownOnly,
                Child = tag }, 8, 102);
            card.At(new Border
            {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(7),
                Background = Ink("#B3FFFFFF"), Child = Label("G", 13, "#0B0F14", FontWeight.Bold, align: TextAlignment.Center)
            }, 67, 138);
            scoreLabels[name] = card.At(Label("—", 16, "#E6FFFFFF", width: 64), 85, 135);
            var button = Hit("Use profile " + name, card, () => Safely(() => ActivateProfile(name)));
            ToolTip.SetTip(button, active ? name + " · Current profile" : "Use " + name);
            cards.Add(canvas.At(button, x, 293));
            x += 192;
        }
        UpdateCardScores();
        var create = Surface(192, 185);
        create.At(new Border { Background = Ink("#202F3B"), Width = 64, Height = 64 }, 64, 40);
        create.At(new Border { Background = Ink("#DDDDDD"), Width = 31, Height = 2 }, 80.5, 71);
        create.At(new Border { Background = Ink("#DDDDDD"), Width = 2, Height = 31 }, 95, 56.5);
        create.At(Label("Create Profile", 24, "#B3FFFFFF", width: 192, align: TextAlignment.Center), 0, 118);
        cards.Add(canvas.At(Hit("Create Profile", create, CreateProfile), x, 293));
        if (firstPlayer + visible.Length < profiles.Names.Length)
            canvas.At(TextButton("Next", () => PageProfiles(1), Accent, 21), x + 215, 368);
        var edit = Surface(200, 48);
        edit.At(Label("Edit Profile", 20, "#B385CBF9", width: 200, align: TextAlignment.Center), 0, 12);
        canvas.At(Hit("Edit Profile", edit, () => Safely(ProfileDialog)), 540, 636);
    }

    private void CreateProfile() => SetUpProfile();

    // An explicit local choice applies to this player for this session, never to a different player.
    private string? localPlayer;

    private void SetUpProfile(string? current = null, bool firstPlay = false)
    {
        bool online = engine.Accounts != null && !State.Offline;
        var panel = Panel(online ? "Your Halo Reloaded profile" : "Create Profile", online
            ? "One gamertag signs you in to Halo 3 and ODST. Already play on another device? Recover your profile with a code."
            : "Choose a local gamertag for this device.");
        var input = new TextBox { MaxLength = 15, FontSize = 22, Watermark = "Gamertag", Text = current };
        var feedback = Info("Start with a letter. Use up to 15 letters, digits and single spaces.");
        panel.Children.Add(input);
        panel.Children.Add(feedback);
        void Create(bool local)
        {
            string name = input.Text?.Trim() ?? "";
            if (!PlayerProfiles.ValidName(name) || name.Equals(PlayerProfiles.Default, StringComparison.OrdinalIgnoreCase) ||
                local && engine.Profiles.Names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                feedback.Text = PlayerProfiles.ValidName(name) ? "That profile is already here. Select it under Switch profile." :
                    "Start with a letter. Use up to 15 letters, digits and single spaces.";
                feedback.Foreground = Ink(AttentionColor);
                input.Focus();
                return;
            }
            if (local)
            {
                localPlayer = name;
                ActivateProfile(name);
            }
            else UseOnlineProfile(name);
        }
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Safely(() => Create(!online));
        };
        if (online)
        {
            panel.Children.Add(Row("Sign in or create profile", () => Create(false), true));
            panel.Children.Add(Row("Recover profile", () => EnterCode()));
        }
        if (firstPlay)
            panel.Children.Add(Row("Continue as " + engine.Profiles.Name, () =>
            {
                localPlayer = engine.Profiles.Name;
                engine.SelectProfile(localPlayer);
                Dismiss();
                Run(Play, selected.Name + " couldn’t start");
            }));
        else if (current == null)
            panel.Children.Add(Row(online ? "Create local profile" : "Use profile", () => Create(true), !online));
        panel.Children.Add(Row("Cancel", Dismiss));
        ShowModal(panel);
        input.Focus();
    }

    private void ActivateProfile(string name)
    {
        engine.SelectProfile(name);
        repairedPlayer = null;
        profileHealth = null;
        records.Clear();
        OpenPage(Page.Library);
        ReadPlayers();
        CheckProfileHealth();
        SyncProfile();
    }
}
