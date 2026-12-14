namespace HaloReloaded;

internal sealed partial class ProfileRecovery
{
    private sealed record RepairSource(string Id, DateTimeOffset? Activity, string[] Files,
        ProfileCopy? Copy = null, ProfileBackup? Backup = null);

    private static IEnumerable<RepairSource> Sources(RepairAccount account, Title title)
    {
        foreach (var copy in account.Copies.Where(c => c.Title == title && c.Usable && c.HasProgress))
            yield return new(copy.Player.Xuid, copy.Activity, copy.Files.Select(f => f.Name).ToArray(), Copy: copy);
        foreach (var backup in account.Backups)
        {
            var game = backup.Header.Games.FirstOrDefault(g => g.Game == title.Id);
            if (game == null) continue;
            var files = backup.Header.Files.Where(f => f.Game == title.Id).Select(f => f.Name).ToArray();
            if (files.Length > 0) yield return new(game.Id, game.Played ?? backup.Header.Created, files, Backup: backup);
        }
    }

    // All save-package files come from one snapshot. Missing settings or
    // achievements can be recovered independently without rolling back a save.
    private enum Part { Settings, Achievements, Save, Content }
    private static Part Category(string file) => file switch
    {
        "profile/profile_settings.bin" => Part.Settings,
        "profile/achievements.bin" => Part.Achievements,
        "profile/save.dat" => Part.Save,
        _ => Part.Content
    };

    private static Dictionary<string, string> VerifiedFiles(ProfileTransaction tx, Title title, RepairSource source,
        Func<string, bool> needs, CancellationToken token)
    {
        if (source.Copy is { } copy)
        {
            var current = ProfileCopy.Inspect(title, copy.Player, copy.Source, null, false);
            if (!current.Usable || current.Signature != copy.Signature ||
                (!current.Identity.Present && current.Player.Xuid != PlayerProfiles.LocalId(current.Player.Name)))
                throw new IOException("This copy changed after the search.");
            return current.Files.Where(f => needs(f.Name)).ToDictionary(f => f.Name, f => f.Source, StringComparer.OrdinalIgnoreCase);
        }
        var backup = source.Backup!;
        var staged = new Dictionary<SavedFile, string>();
        // Hash the full archive, but only materialize the files needed for this game.
        var verified = ProfileArchive.Read(backup.Path, true, token, f =>
            f.Game == title.Id && needs(f.Name) ? staged[f] = tx.Scratch() : null);
        if (verified.Stamp != backup.Stamp) throw new InvalidDataException("The backup changed after the search.");
        return staged.ToDictionary(pair => pair.Key.Name, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static bool MissingRecordedFiles(PlayerLocation? past, HashSet<Part> categories) => past != null &&
        ((past.HadProgress && categories.Count == 0) || (past.Settings && !categories.Contains(Part.Settings)) ||
         (past.Achievements && !categories.Contains(Part.Achievements)) ||
         (past.Saves && !categories.Contains(Part.Save) && !categories.Contains(Part.Content)));

    // A newly created ODST account may have a real identity before it has any
    // saves. Recheck the original before adopting its ID in a new installation.
    private static string? SavedOdstId(RepairAccount account, CancellationToken token)
    {
        foreach (var copy in account.Copies.Where(c => c.Title == Title.Odst && c.Identity.Present && c.Usable)
            .OrderByDescending(c => c.Identity.IdentityFile))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var identity = ProfileIdentity.Inspect(Title.Odst, copy.Player, false);
                if (identity.Present && !identity.Occupied) return copy.Player.Xuid;
            }
            catch (Exception e) when (ProfileFiles.FileProblem(e)) { }
        }
        foreach (var backup in account.Backups)
        {
            if (backup.Header.Games.FirstOrDefault(g => g.Game == Game.Odst) is not { } game) continue;
            token.ThrowIfCancellationRequested();
            try
            {
                if (ProfileArchive.Read(backup.Path, true, token).Stamp == backup.Stamp) return game.Id;
            }
            catch (Exception e) when (ProfileFiles.FileProblem(e)) { }
        }
        return null;
    }

    // The account button is the only choice in the normal path. Protect every
    // readable destination and use the newest verified source for each gap.
    internal void RepairAccount(RepairAccount account, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        EnsureIdle();
        var previous = PlayerProfiles.Discover(Store);
        var profiles = PlayerProfiles.Discover(Store, State with { Profile = account.Name });
        if (profiles.Name != account.Name) throw new InvalidDataException("The gamertag changed. Search again.");
        var report = Inspect(profiles);
        var targets = new Dictionary<Title, GameProfile>();
        var played = new Dictionary<Game, DateTimeOffset?>();
        var found = new List<ProfileCopy>();
        using var tx = new ProfileTransaction(Store);
        foreach (var title in Store.Titles)
        {
            token.ThrowIfCancellationRequested();
            var health = report[title];
            var active = health.Active;
            var past = State.Last(title, account.Name);
            bool hasSource = account.HasProgress(title);
            if (State[title].Install == null && !hasSource && !active.HasProgress && !active.Identity.Present &&
                past == null && !account.Copies.Any(c => c.Title == title && c.Identity.Present)) continue;
            if (health.Status == ProfileStatus.Inaccessible) throw new IOException(title.Name + " · " + health.Detail);

            var player = active.Player;
            var damaged = active.DamagedFiles.Select(f => f.EndsWith(".corrupt", StringComparison.Ordinal)
                ? f[..^8] : f).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var healthy = active.Files.Select(f => f.Name).Where(n => !damaged.Contains(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var categories = healthy.Select(Category).ToHashSet();
            bool empty = !active.HasProgress;
            bool chooseId = title == Title.Odst && empty && !active.Identity.Present &&
                (past == null || !Same(past.Profiles, player.Paths.Profiles));
            // A first run may only have observed the already-incomplete copy.
            // Allow a verified source to fill a gap even without earlier history.
            bool Needs(string file) => !healthy.Contains(file) &&
                (damaged.Contains(file) || !categories.Contains(Category(file)));
            played[title.Id] = active.Played;
            foreach (var source in Sources(account, title)
                .OrderBy(s => s.Backup != null && !Same(Path.GetDirectoryName(s.Backup.Path)!, Backups))
                .ThenByDescending(s => s.Activity))
            {
                token.ThrowIfCancellationRequested();
                if (source.Copy?.Player == active.Player || !source.Files.Any(Needs)) continue;
                if (title == Title.Odst && !chooseId && source.Id != player.Xuid) continue;
                string id = chooseId ? source.Id : player.Xuid;
                if (State.Players.Any(p => p.Game == title.Id && p.Id == id &&
                    !p.Name.Equals(account.Name, StringComparison.OrdinalIgnoreCase))) continue;
                Dictionary<string, string> files;
                try
                {
                    files = VerifiedFiles(tx, title, source, Needs, token);
                    foreach (var (name, path) in files)
                        ProfileFiles.Validate(title, id, name, path);
                }
                catch (Exception e) when (ProfileFiles.FileProblem(e))
                {
                    // A disconnected portable folder or a failed integrity check
                    // must not hide the next usable copy.
                    continue;
                }
                if (files.Count == 0) continue;
                player = player with { Xuid = id };
                chooseId = false;
                foreach (var (name, path) in files)
                {
                    token.ThrowIfCancellationRequested();
                    string destination = ProfileFiles.Target(title, player, name);
                    if (!Same(destination, path) && File.Exists(destination) && !damaged.Contains(name))
                        throw new IOException("Another copy has progress in this location. Search again before continuing.");
                    tx.Add(title, player, name, path);
                    healthy.Add(name);
                    damaged.Remove(name);
                    categories.Add(Category(name));
                }
                if (source.Copy != null) found.Add(source.Copy);
                played[title.Id] ??= source.Activity;
            }
            if (damaged.Count != 0 || MissingRecordedFiles(past, categories) || (hasSource && categories.Count == 0))
                throw new IOException($"We couldn’t recover all your {title.Name} progress. Your current files are unchanged. Reconnect any previous drive and search again.");
            if (chooseId && !hasSource && SavedOdstId(account, token) is { } savedId)
                player = player with { Xuid = savedId };
            if (State.Players.Any(p => p.Game == title.Id && p.Id == player.Xuid &&
                !p.Name.Equals(account.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Another player is using this local ID. Your files are unchanged.");
            Identity(tx, title, player);
            targets.Add(title, player);
        }
        if (targets.Count == 0)
        {
            if (!account.Remembered && account.Backups.Length == 0)
                throw new IOException("The selected profile is no longer available. Search again.");
            // Remember a saved name even before either game is installed.
            foreach (var title in Store.Titles) targets.Add(title, profiles[title]);
        }
        token.ThrowIfCancellationRequested();
        CommitRepair(tx, previous, profiles, targets, played, found, token);
    }
}
