using System.Diagnostics;

namespace HaloReloaded;

internal sealed class ProfileAttentionException(ProfileHealth health, Title title) : IOException(
    health.ChoosePlayer ? "Choose your player before starting a game." : health[title].Detail)
{
    public ProfileHealth Health { get; } = health;
}

internal sealed partial class ProfileRecovery
{
    public bool HasUndo => ProfileTransaction.HasUndo(Store);
    public bool Interrupted => ProfileTransaction.Interrupted(Store);
    public string? Warning { get; private set; }

    internal void EnsureIdle()
    {
        if (Store.Isolated) return;
        foreach (var name in new[] { "Halo3", "Halo3ODST", "halo3", "halo3-odst", "halo3-launcher", "halo3-odst-launcher", "Halo3Launcher", "halo3-game" })
        {
            var running = Process.GetProcessesByName(name);
            foreach (var process in running) process.Dispose();
            if (running.Length > 0) throw new IOException(Store.IsMac ? "Quit Halo 3 and its setup window, then try again." :
                "Close Halo 3, ODST and their setup windows, then try again.");
        }
    }

    public void RecoverInterrupted()
    {
        if (!Interrupted) return;
        EnsureIdle();
        ProfileTransaction.Recover(Store);
    }

    internal void KeepCurrentFiles()
    {
        EnsureIdle();
        ProfileTransaction.SetAside(Store);
    }

    // Remember evidence of a working save without ever recording an empty or
    // unreadable folder over a previous successful one.
    internal void RememberHealthy(ProfileHealth report)
    {
        if (Store.NeedsLibraryRecovery || Interrupted || report.ChoosePlayer) return;
        var next = State;
        foreach (var t in Store.Titles)
        {
            var game = report[t];
            if (game.Attention || !game.Active.Usable || !(game.Active.HasProgress || game.Active.Identity.Present)) continue;
            var past = next.Last(t, report.Name);
            var location = game.Active.Remember(past?.Played, game.OtherStamp);
            if (past != location) next = next.Remember(location);
        }
        if (next != State) Store.Save(next);
    }

    internal void BeforePlay(PlayerProfiles profiles, Title title)
    {
        if (Interrupted || Store.NeedsLibraryRecovery) throw new IOException("Finish profile recovery before playing.");
        var health = Inspect(profiles);
        if (health.ChoosePlayer || health[title].Blocked) throw new ProfileAttentionException(health, title);
    }

    internal void AfterPlay(PlayerProfiles profiles, Title title)
    {
        Warning = null;
        try
        {
            var report = Inspect(profiles);
            if (report[title].Blocked)
            {
                Warning = "Progress changed unexpectedly. Check your profile before playing again.";
                return;
            }
            var scores = Gamerscore.Read(Store, State, profiles);
            Store.Save(State.Remember(report[title].Active.Remember(DateTimeOffset.UtcNow, report[title].OtherStamp))
                .WithScore(profiles.Name, scores));
            Backup(profiles, BackupReason.AfterPlay, required: title);
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e))
        {
            Warning = "The game closed successfully, but the profile backup could not finish. " + e.Message;
        }
    }

    internal void BeforeMaintenance(Title title, BackupReason reason, CancellationToken token)
    {
        if (!State.AutomaticProfileBackups) return;
        EnsureIdle();
        var selected = PlayerProfiles.Discover(Store);
        foreach (string name in selected.Names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var profiles = name == selected.Name ? selected : PlayerProfiles.Discover(Store, State with { Profile = name });
            var game = ProfileCopy.Inspect(title, profiles[title], "Current copy", State.Last(title, name), false);
            if (!game.HasProgress && !game.Identity.Present && name != selected.Name) continue;
            Backup(profiles, reason, token, title);
        }
    }

    private static void Identity(ProfileTransaction tx, Title t, GameProfile player)
    {
        if (player.Name == PlayerProfiles.Default) return;
        if (t == Title.Odst)
        {
            var catalog = new PlayerProfiles.Catalog(player.Paths.Profiles).Read();
            if (!catalog.HasSlot(player.Name))
                throw new InvalidDataException("ODST already has 12 local profiles. No player was removed.");
            if (catalog.NativeId(player.Name) is { } id && id != player.Xuid)
                throw new InvalidDataException("ODST already knows this gamertag under a different local ID. Choose a matching backup.");
        }
        var identity = ProfileIdentity.Inspect(t, player, true);
        if (identity.Occupied) throw new InvalidDataException("The local player ID is already in use by another gamertag.");
        if (!identity.Listed || identity.Damaged)
            tx.Text(t, player, "catalog", identity.RebuiltCatalog(player));
        if (t == Title.Odst && !identity.IdentityFile)
            tx.Text(t, player, "identity", $"H3PROFILE 1\nxuid {player.Xuid}\ngamertag {player.Name}\n");
    }

    private Library Reconnected(string name, IReadOnlyDictionary<Title, GameProfile> targets,
        IReadOnlyDictionary<Game, DateTimeOffset?> activity, IEnumerable<ProfileCopy>? sources = null)
    {
        var next = State with
        {
            Profile = name, KnownProfiles = State.KnownProfiles.Append(name).Append(State.Profile)
                .OfType<string>().Where(x => x != PlayerProfiles.Default).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        };
        if (sources != null)
            foreach (var copy in sources) next = next.Remember(copy.Remember(copy.Played));
        foreach (var (title, player) in targets)
        {
            var check = InspectGame(title, player, next);
            if (!check.Active.Usable || check.Status is ProfileStatus.Inaccessible or ProfileStatus.Damaged)
                throw new IOException(check.Detail);
            next = next.Remember(check.Active.Remember(activity.GetValueOrDefault(title.Id), check.OtherStamp));
        }
        return next;
    }

    public void Repair(PlayerProfiles profiles, Title? only, ProfileCopy? choice, CancellationToken token,
        string? folder = null)
    {
        EnsureIdle();
        var previous = profiles;
        ProfileCopy? found = null;
        if (folder != null)
        {
            if (choice == null || only != choice.Title) throw new InvalidDataException("Select a player and game first.");
            found = FindFolder(choice.Title, folder, profiles, token).FirstOrDefault(c =>
                c.Player == choice.Player && c.Signature == choice.Signature)
                ?? throw new IOException("The selected folder changed. Choose it again.");
            profiles = PlayerProfiles.Discover(Store, State with { Profile = found.Player.Name });
            if (profiles.Name != found.Player.Name)
                throw new InvalidDataException("This player has a different local spelling. Choose the original gamertag.");
        }
        var report = Inspect(profiles);
        if (report.ChoosePlayer) throw new IOException("Choose the player you want to recover first.");
        var targets = new Dictionary<Title, GameProfile>();
        var played = new Dictionary<Game, DateTimeOffset?>();
        using var tx = new ProfileTransaction(Store);
        foreach (var title in Store.Titles)
        {
            if (only != null && only != title) continue;
            var health = report[title];
            var active = health.Active;
            if (only == null && health.Status == ProfileStatus.NotInstalled && !active.HasProgress) continue;
            if (health.Status == ProfileStatus.Inaccessible || (health.Status == ProfileStatus.Damaged && choice == null))
                throw new IOException(health.Detail);
            ProfileCopy source = active;
            if (found != null) source = found;
            else if (choice != null && choice.Title == title)
            {
                source = health.Others.Prepend(active).FirstOrDefault(c => c.Player == choice.Player &&
                    c.Signature == choice.Signature) ?? throw new IOException("The selected copy changed. Check your profile again.");
                if (!source.Usable) throw new IOException(health.Detail);
            }
            else if (health.Blocked && health.Status != ProfileStatus.Metadata)
            {
                if (health.Status != ProfileStatus.Missing || health.Others.Length != 1)
                    throw new IOException("Choose an existing copy or a verified backup first.");
                source = health.Others[0];
            }
            // Keep the ID the game actually selects. ODST can also register a
            // copied ID when it has no existing identity or progress for this name.
            var player = active.Player;
            if (title == Title.Odst && !active.HasProgress && !active.Identity.Present)
                player = player with { Xuid = source.Player.Xuid };
            if (State.Players.Any(p => p.Game == title.Id && p.Id == player.Xuid &&
                !p.Name.Equals(player.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The local player ID is already assigned to another gamertag.");
            if (!active.HasProgress && !source.HasProgress && health.Blocked && health.Status != ProfileStatus.Metadata)
                throw new IOException("No usable progress was found. Choose a backup.");
            Identity(tx, title, player);
            if (source != active)
            {
                foreach (var file in source.Files)
                {
                    token.ThrowIfCancellationRequested();
                    ProfileFiles.Validate(title, player.Xuid, file.Name, file.Source);
                    tx.Add(title, player, file.Name, file.Source);
                }
            }
            targets.Add(title, player);
            played[title.Id] = source.Activity;
        }
        if (targets.Count == 0) throw new InvalidOperationException("Choose an installed game or an existing profile first.");
        CommitRepair(tx, previous, profiles, targets, played, found == null ? [] : [found], token);
    }

    private void CommitRepair(ProfileTransaction tx, PlayerProfiles previous, PlayerProfiles profiles,
        Dictionary<Title, GameProfile> targets, Dictionary<Game, DateTimeOffset?> played,
        IReadOnlyList<ProfileCopy> sources, CancellationToken token)
    {
        Backup(previous, BackupReason.BeforeRepair, token);
        if (previous.Name != profiles.Name && targets.Keys.Any(t => ProfileFiles.Enumerate(t, profiles[t]).Count > 0))
            Backup(profiles, BackupReason.BeforeRepair, token);
        tx.Commit(() => Reconnected(profiles.Name, targets, played, sources), token, affected: profiles.Name,
            titles: targets.Keys.Select(t => t.Id).ToArray());
        Warning = null;
    }

    // Explicit score-only sync. No save transaction, profile switch, or game files.
    internal void ImportGamerscore(ProfileBackup preview, CancellationToken token)
    {
        var verified = ProfileArchive.Read(preview.Path, true, token);
        string name = verified.Header.Name;
        if (verified.Stamp != preview.Stamp || verified.Header.Scores == null ||
            !PlayerProfiles.Discover(Store).Names.Contains(name, StringComparer.Ordinal))
            throw new InvalidDataException("Check the profile name and choose the transfer again.");
        var profiles = PlayerProfiles.Discover(Store, State with { Profile = name });
        if (profiles.Name != name) throw new InvalidDataException("The local profile spelling changed.");
        var score = Gamerscore.Read(Store, State, profiles).Import(verified.Header.Scores);
        token.ThrowIfCancellationRequested();
        Store.Save(State.WithScore(name, score));
    }

    internal ProfileBackup ReviewImport(ProfileBackup incoming, CancellationToken token)
    {
        var local = new Dictionary<SavedFile, string?>();
        var profiles = PlayerProfiles.Discover(Store, State with { Profile = incoming.Header.Name });
        foreach (var game in incoming.Header.Games)
        {
            var title = Title.For(game.Game);
            if (!Store.Platform.Supports(title)) continue;
            var player = profiles[title] with { Xuid = game.Id };
            foreach (var file in incoming.Header.Files.Where(f => f.Game == game.Game))
            {
                token.ThrowIfCancellationRequested();
                var path = ProfileFiles.Target(title, player, file.Name);
                ProfileFiles.CheckPath(path);
                var info = new FileInfo(path);
                if (info.Exists && info.Length > ProfileFiles.MaxFile)
                    throw new InvalidDataException("A local profile file is too large to compare safely.");
                local[file] = info.Exists ? ProfileFiles.Digest(path) : null;
            }
        }
        return incoming with { LocalFiles = local };
    }

    public void Restore(ProfileBackup preview, bool import, Title? only, bool controls, CancellationToken token)
    {
        EnsureIdle();
        using var tx = new ProfileTransaction(Store);
        var staged = new Dictionary<SavedFile, string>();
        var verified = ProfileArchive.Read(preview.Path, true, token, record => staged[record] = tx.Scratch());
        if (preview.Stamp != verified.Stamp) throw new InvalidDataException("The backup changed after preview. Select it again.");
        string name = verified.Header.Name;
        var previous = PlayerProfiles.Discover(Store);
        var profiles = PlayerProfiles.Discover(Store, State with { Profile = name });
        if (profiles.Name != name) throw new InvalidDataException("This name uses different capitalization locally. Keep the original spelling to avoid changing its player ID.");
        var targets = new Dictionary<Title, GameProfile>();
        var played = new Dictionary<Game, DateTimeOffset?>();
        foreach (var game in verified.Header.Games.Where(g => Store.Platform.Supports(Title.For(g.Game))))
        {
            var title = Title.For(game.Game);
            if (only != null && title != only) continue;
            var local = profiles[title];
            var player = local with { Xuid = game.Id };
            var identity = ProfileIdentity.Inspect(title, player, true);
            if (identity.Occupied || State.Players.Any(x => x.Game == game.Game && x.Id == game.Id &&
                !x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
                (local.Xuid != game.Id && (ProfileFiles.Enumerate(title, local).Count != 0 ||
                    !identity.Present && game.Id != PlayerProfiles.LocalId(name) && ProfileFiles.Enumerate(title, player).Count != 0)))
                throw new InvalidDataException($"The {title.Name} player IDs conflict. Choose a matching backup. No saves were replaced.");
            Identity(tx, title, player);
            foreach (var (file, path) in staged.Where(x => x.Key.Game == game.Game))
            {
                token.ThrowIfCancellationRequested();
                tx.Add(title, player, file.Name, path, preview.LocalFiles, file);
            }
            if (controls && game.Controls.Count > 0)
            {
                ProfileFiles.CheckPath(player.Paths.Config, true);
                tx.Text(title, player, "controls", Ini.Updated(player.Paths.Config, game.Controls));
            }
            targets[title] = player;
            played[title.Id] = game.Played;
        }
        if (targets.Count == 0) throw new InvalidDataException("This backup does not contain the selected game.");
        var scores = Gamerscore.Read(Store, State, profiles).Import(verified.Header.Scores);
        var reason = import ? BackupReason.BeforeImport : BackupReason.BeforeRestore;
        Backup(previous, reason, token);
        if (previous.Name != profiles.Name && targets.Keys.Any(t => ProfileFiles.Enumerate(t, profiles[t]).Count > 0))
            Backup(profiles, reason, token);
        tx.Commit(() => Reconnected(name, targets, played), token, affected: name,
            titles: targets.Keys.Select(t => t.Id).ToArray(), scores: scores);
        Warning = null;
    }

    public void KeepRemaining(PlayerProfiles profiles, GameHealth preview, CancellationToken token)
    {
        EnsureIdle();
        var title = preview.Active.Title;
        var current = Inspect(profiles)[title];
        var copy = current.Active;
        if (!current.CanContinue || current.Status != preview.Status || copy.Player != preview.Active.Player ||
            copy.Signature != preview.Active.Signature || !copy.DamagedFiles.SequenceEqual(preview.Active.DamagedFiles))
            throw new IOException("The current files changed. Check this profile again.");
        if (!Directory.Exists(copy.Player.Paths.Data) || !Directory.Exists(copy.Player.Paths.Profiles))
            throw new IOException("Reconnect the original drive or link your current installation before continuing.");
        using var tx = new ProfileTransaction(Store);
        Identity(tx, title, copy.Player);
        foreach (string file in copy.DamagedFiles) tx.Hold(title, copy.Player, file);
        Backup(profiles, BackupReason.BeforeRepair, token);
        tx.Commit(() => Reconnected(profiles.Name, new Dictionary<Title, GameProfile> { [title] = copy.Player },
            new Dictionary<Game, DateTimeOffset?> { [title.Id] = copy.Played }), token, affected: profiles.Name, titles: [title.Id]);
        Warning = null;
    }

    public void UndoLast(PlayerProfiles player, CancellationToken token)
    {
        EnsureIdle();
        if (!HasUndo) throw new IOException("No recovery operation is available to undo.");
        ProfileTransaction.UndoLast(Store, player.Name, () =>
        {
            Backup(player, BackupReason.BeforeUndo, token);
            token.ThrowIfCancellationRequested();
        });
        Warning = null;
    }
}
