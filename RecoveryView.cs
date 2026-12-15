using Avalonia.Controls;
using Avalonia.Platform.Storage;
using static HaloReloaded.Paper;
using Games = HaloReloaded.Title;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private void RecoveryPrompt(ProfileHealth report, Title? focus = null)
    {
        profileHealth = report;
        Draw();
        var panel = Panel("Recover your profile", report.ChoosePlayer
            ? "We found several local players. Choose the account you use."
            : $"We found a problem with {report.Name}. Repair will look for your profiles and backups on this computer.");
        foreach (var t in engine.Store.Titles.Where(t => report[t].Attention && (focus == null || focus == t)))
            panel.Children.Add(Label(t.Name + "   ·   " + report[t].Label, 22, AttentionColor));
        panel.Children.Add(Row("Repair profile", SearchForProfiles, true));
        panel.Children.Add(Row("More recovery options", () => RecoveryOptions(report, focus)));
        panel.Children.Add(Row("Return to library", ReturnToLibrary));
        ShowModal(panel);
    }

    private void RecoveryOptions(ProfileHealth report, Title? focus = null)
    {
        if (report.ChoosePlayer)
        {
            var choose = Panel("Which profile is yours?",
                "We found several players. Choose a gamertag before you play, or restore a profile from a backup.");
            choose.Children.Add(Row("Switch profile", SwitchProfile, true));
            choose.Children.Add(Row("Restore previous backup", BrowseBackups));
            choose.Children.Add(Row("Find a profile folder", FindFolder));
            choose.Children.Add(Row("Import profile", ImportProfile));
            ShowModal(choose);
            return;
        }
        var affected = engine.Store.Titles.Where(t => report[t].Attention && (focus == null || focus == t)).ToArray();
        var panel = Panel(affected.Length == 0 ? "Profile check complete" : "Recover your profile",
            affected.Length == 0
                ? $"No problems found for {report.Name}. If you expected different progress, check the gamertag or select an older backup."
                : $"{report.Name}   ·   A safety copy is made before any repair.");
        foreach (var t in affected)
        {
            var game = report[t];
            panel.Children.Add(Label(t.Name + "   ·   " + game.Label, 23, AttentionColor));
            panel.Children.Add(Info(game.Detail));
            if (game.Status == ProfileStatus.Metadata)
                panel.Children.Add(Row("Repair " + t.Name + " profile", () => RepairProfile(t), true));
            else if (game.Status == ProfileStatus.Missing && game.Others.Length == 1)
                panel.Children.Add(Row("Reconnect " + t.Name + " progress", () => RepairProfile(t, game.Others[0]), true));
            else if (game.Others.Length > 0 && game.Status is ProfileStatus.Conflict or ProfileStatus.Damaged)
                panel.Children.Add(Row("Choose a " + t.Name + " copy", () => ChooseCopy(game), true));
        }
        if (affected.Length == 2 && affected.All(t => report[t].Status == ProfileStatus.Metadata))
            panel.Children.Add(Row("Repair both profiles", () => RepairProfile(null), true));
        if (!engine.Store.IsMac && affected.Length == 0 && report.Odst.Status == ProfileStatus.Ready && report.Name != PlayerProfiles.Default)
            panel.Children.Add(Row("Connect gamertag to ODST", () => RepairProfile(Games.Odst), true));
        panel.Children.Add(Row("Restore previous backup", BrowseBackups));
        panel.Children.Add(Row("Find a profile folder", FindFolder));
        panel.Children.Add(Pair("Switch profile", SwitchProfile, "Import profile", ImportProfile));
        foreach (var t in affected.Where(t => report[t].CanContinue))
            panel.Children.Add(Row("Use remaining " + t.Name + " files…", () => ConfirmRemaining(report[t])));
        panel.Children.Add(Pair("Check again", ProfileDialog, "Return to library", ReturnToLibrary));
        ShowModal(panel);
    }

    private void ConfirmRemaining(GameHealth game)
    {
        var copy = game.Active;
        string title = copy.Title.Name;
        bool damaged = game.Status == ProfileStatus.Damaged;
        string items = string.Join(" and ", copy.DamagedFiles.Select(f =>
            f.Contains("achievements") ? "achievements" : "profile settings").Distinct());
        var panel = Panel("Continue with fewer files?", copy.Player.Name + "   ·   " + title + "\n\n" +
            (damaged
                ? $"The launcher will set aside unreadable {items}. The original files will stay in their folder with a .held suffix. "
                : "Some progress is missing. Check your other drives and backups first. ") +
            $"{title} may start with defaults for the missing data. Your readable files will be backed up. You can undo this before the game writes new progress.");
        panel.Children.Add(Row("Restore previous backup", BrowseBackups, true));
        panel.Children.Add(Row("Find a profile folder", FindFolder));
        panel.Children.Add(Row(damaged ? "Set aside damaged records" : "Keep remaining progress", () =>
            ProfileWork("Preserving readable progress", (r, p, token) => r.KeepRemaining(p, game, token),
                () => RecoveryComplete("Profile reconnected", copy.Title))));
        panel.Children.Add(Row("Cancel", ProfileDialog));
        ShowModal(panel);
    }

    private void ChooseCopy(GameHealth game)
    {
        var panel = Panel("Choose a " + game.Active.Title.Name + " copy",
            "Compare the last activity and achievements. The copy you select will be used for this game. Other folders will be kept.");
        foreach (var copy in game.Others.Prepend(game.Active).Where(c => c.Usable && c.HasProgress))
        {
            var details = LocalTime(copy.Activity) + "   ·   " + CountText(copy.Earned);
            var path = copy.Files.Any(f => f.Name.StartsWith("profile/"))
                ? ProfileFiles.ProgressRoot(copy.Title, copy.Player) : copy.Player.Paths.Data;
            panel.Children.Add(Info(details + "\n" + path));
            panel.Children.Add(Row("Use " + copy.Source, () =>
            {
                var confirm = Panel("Use this copy?", copy.Player.Name + "   ·   " + details + "\n" + path +
                    "\n\nThis replaces matching files in the current installation. You can undo the change from Player profile.");
                confirm.Children.Add(Row("Use selected copy", () => RepairProfile(copy.Title, copy), true));
                confirm.Children.Add(Row("Compare copies", () => ChooseCopy(game)));
                ShowModal(confirm);
            }, copy == game.Active));
        }
        panel.Children.Add(Row("Restore previous backup", BrowseBackups));
        panel.Children.Add(Row("Back to profile", ProfileDialog));
        ShowModal(panel);
    }

    private void RepairProfile(Title? title, ProfileCopy? source = null) =>
        ProfileWork("Repairing profile", (r, p, token) => r.Repair(p, title, source, token),
            () => RecoveryComplete("Profile repaired", title));

    private void RecoveryComplete(string title, Title? game)
    {
        var panel = Panel(title, engine.Profiles.Name + " is selected. " +
            (game == null ? "Check your progress from your profile." : "Only " + game.Name + " files were changed."));
        panel.Children.Add(Row("Return to library", ReturnToLibrary, true));
        panel.Children.Add(Row("View profile", ProfileDialog));
        if (Recovery.HasUndo) panel.Children.Add(Row("Undo last recovery", ConfirmUndo));
        ShowModal(panel);
    }

    private void ConfirmUndo()
    {
        var affected = ProfileTransaction.UndoPlayer(engine.Store);
        if (affected != engine.Profiles.Name)
        {
            var other = Panel("Switch player to undo", "The last recovery belongs to " + affected +
                ". Switch back to that player before choosing Undo last recovery.");
            other.Children.Add(Row("Switch profile", SwitchProfile, true));
            other.Children.Add(Row("Back to profile", ProfileDialog));
            ShowModal(other);
            return;
        }
        var panel = Panel("Undo last recovery?",
            "Undo the last change for " + affected + " and return to the previous player selection. A safety backup is made first. Files changed since recovery will be protected.");
        panel.Children.Add(Row("Undo recovery", () => ProfileWork("Undoing recovery", (r, p, t) => r.UndoLast(p, t),
            () => RecoveryComplete("Recovery undone", null)), true));
        panel.Children.Add(Row("Back to profile", ProfileDialog));
        ShowModal(panel);
    }

    private void BackUpNow() => ProfileWork("Backing up profile",
        (r, p, token) => r.Backup(p, BackupReason.Manual, token),
        () =>
        {
            var panel = Panel("Profile backed up", $"A verified manual backup of {engine.Profiles.Name} is ready. Keep a portable copy on another drive with Export profile.");
            panel.Children.Add(Row("View backups", BrowseBackups, true));
            panel.Children.Add(Row("Back to profile", ProfileDialog));
            ShowModal(panel);
        }, false);

    private void BrowseBackups()
    {
        ShowModal(Panel("Restore previous backup", "Looking for backups…"));
        var loading = modal;
        Run(async () =>
        {
            var backups = await Task.Run(() => Recovery.List());
            if (closing || modal != loading) return;
            var panel = Panel("Restore previous backup", backups.Count == 0
                ? "No readable backups found on this device. Import a .haloprofile file or reconnect your previous drive."
                : "Select a backup to review its contents. Nothing changes until you confirm.");
            panel.Children.Add(Pair("Import profile", ImportProfile, "Back to profile", ProfileDialog));
            panel.Children.Add(Row("Find a profile folder", FindFolder));
            foreach (var group in backups.GroupBy(b => b.Header.Name, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Key.Equals(engine.Profiles.Name, StringComparison.OrdinalIgnoreCase)))
            {
                panel.Children.Add(Label(group.Key, 24, Highlight));
                foreach (var backup in group)
                {
                    var h = backup.Header;
                    panel.Children.Add(Row(LocalTime(h.Created) + "   ·   " + h.Label, () => PreviewBackup(backup, false)));
                }
            }
            ShowModal(panel);
        });
    }

    private void FindFolder()
    {
        var panel = Panel("Find a profile folder",
            "Choose a game, then select its old data or profiles folder. You can also select a portable installation. If the folder has no list of players, switch to your original gamertag first.");
        foreach (var game in engine.Store.Titles)
            panel.Children.Add(Row("Find " + game.Name + " profile", () => Run(async () =>
            {
                var folder = await Pick("Choose an old " + game.Name + " data or profiles folder", true);
                if (closing || folder == null) return;
                ProfileCopy[] copies = [];
                ProfileWork("Finding profiles", (r, p, t) => copies = r.FindFolder(game, folder, p, t),
                    () => FoundProfiles(game, folder, copies), false);
            }), game == selected));
        panel.Children.Add(Row("Switch profile", SwitchProfile));
        panel.Children.Add(Row("Back to profile", ProfileDialog));
        ShowModal(panel);
    }

    private void FoundProfiles(Title title, string folder, ProfileCopy[] copies)
    {
        var panel = Panel(title.Name + " profiles", copies.Length == 0
            ? "No usable progress found here. Try another folder, or switch to the exact gamertag you used before."
            : "Choose a player to review the files. The original folder stays in place.");
        foreach (var copy in copies)
        {
            string details = copy.Player.Name + "   ·   " + LocalTime(copy.Activity) + "   ·   " + CountText(copy.Earned);
            panel.Children.Add(Row(details, () =>
            {
                var confirm = Panel("Reconnect profile?", details + "\n" + copy.Player.Paths.Profiles +
                    "\n\nThis selects " + copy.Player.Name + " and replaces matching " + title.Name +
                    " files. Your current progress will be backed up before the change.");
                confirm.Children.Add(Row("Reconnect profile", () => ProfileWork("Reconnecting profile",
                    (r, p, t) => r.Repair(p, title, copy, t, folder),
                    () => RecoveryComplete("Profile reconnected", title)), true));
                confirm.Children.Add(Row("Back to results", () => FoundProfiles(title, folder, copies)));
                ShowModal(confirm);
            }, copy.Player.Name == engine.Profiles.Name));
        }
        panel.Children.Add(Row("Choose another folder", FindFolder));
        panel.Children.Add(Row("Switch profile", SwitchProfile));
        panel.Children.Add(Row("Back to profile", ProfileDialog));
        ShowModal(panel);
    }

    private void PreviewBackup(ProfileBackup backup, bool import, bool controls = false, SyncFile? transfer = null)
    {
        // The same transfer owns successive previews when controls are toggled.
        if (transfer != null) syncPreview = null;
        var header = backup.Header;
        var conflicts = backup.LocalFiles?.Where(pair => pair.Value != null &&
            !string.Equals(pair.Value, pair.Key.Sha256, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Key.Game).ToHashSet() ?? [];
        var panel = Panel(import ? "Import profile" : "Restore profile",
            header.Name + "   ·   " + LocalTime(header.Created) + "   ·   " + header.Label);
        var available = header.Games.Where(g => engine.Store.Platform.Supports(Games.For(g.Game))).ToArray();
        if (available.Length == 0) panel.Children.Add(Info("This backup has no Halo 3 profile for Mac."));
        foreach (var game in available)
        {
            var count = header.Files.Count(f => f.Game == game.Game);
            string files = count switch { 0 => "No progress files", 1 => "1 file", _ => count + " files" };
            panel.Children.Add(Label(Games.For(game.Game).Name + "   ·   " + CountText(game.Earned) + "   ·   " + files, 22, Highlight));
            if (game.Played.HasValue) panel.Children.Add(Info("Last played   " + LocalTime(game.Played)));
            if (conflicts.Contains(game.Game))
                panel.Children.Add(Info("Local progress differs. Review before replacing it."));
        }
        if (header.Scores is { } scores)
        {
            panel.Children.Add(Info($"Gamerscore   {scores.Total}G   ·   {scores.Breakdown}"));
            if (import && engine.Profiles.Names.Contains(header.Name, StringComparer.Ordinal))
            {
                panel.Children.Add(Row("Update gamerscore only", () =>
                {
                    syncPreview = null;
                    ProfileWork("Updating gamerscore", (r, _, ct) => r.ImportGamerscore(backup, ct),
                        () => Message("Gamerscore updated", $"{header.Name} now has {State.Score(header.Name).Total}G. " +
                            "Your local saves, settings and achievement files are unchanged."), transfer: transfer);
                }, true));
            }
        }
        panel.Children.Add(Info("A full import or restore selects " + header.Name + " and replaces matching local files. A safety backup is made first. Online sign-in stays separate."));
        if (available.Any(g => g.Controls.Count > 0))
        {
            panel.Children.Add(Row("Include control settings   ·   " + (controls ? "On" : "Off"),
                () => PreviewBackup(backup, import, !controls, transfer)));
            if (controls) panel.Children.Add(Info("These settings affect every player using the selected game."));
        }
        string verb = import ? "Import" : "Restore";
        void Start(Title? game)
        {
            if (conflicts.Any(id => game == null || id == game.Id))
            {
                syncPreview = null;
                var names = string.Join(" and ", conflicts.Where(id => game == null || id == game.Id)
                    .Select(id => Games.For(id).Name));
                var confirm = Panel("Local progress differs",
                    $"Importing {header.Name} will replace different {names} files on this device. " +
                    "Your local copy will be backed up first. Saves cannot be merged.");
                confirm.Children.Add(Row("Keep local progress", Dismiss, true));
                confirm.Children.Add(Row("Review import", () => PreviewBackup(backup, import, controls, transfer)));
                confirm.Children.Add(Row("Back up and replace", () => Apply(game)));
                ShowModal(confirm);
                syncPreview = transfer;
                return;
            }
            Apply(game);
        }
        void Apply(Title? game)
        {
            syncPreview = null;
            ProfileWork(import ? "Importing profile" : "Restoring profile",
                (r, _, t) => r.Restore(backup, import, game, controls, t),
                () => RecoveryComplete(import ? "Profile imported" : "Profile restored", game), transfer: transfer);
        }

        if (available.Length == 2)
            panel.Children.Add(Row(verb + " both games", () => Start(null), true));
        foreach (var entry in available)
        {
            var game = Games.For(entry.Game);
            panel.Children.Add(Row(verb + " " + game.Name + " only", () => Start(game), available.Length == 1));
        }
        if (!import)
            panel.Children.Add(Pair("Back to backups", BrowseBackups, "Delete backup", () => ConfirmDelete(backup)));
        else if (transfer != null) panel.Children.Add(Row("Cancel", Dismiss));
        else panel.Children.Add(Row("Cancel", ProfileDialog));
        ShowModal(panel);
        syncPreview = transfer;
    }

    private void ConfirmDelete(ProfileBackup backup)
    {
        var panel = Panel("Delete this backup?", backup.Header.Name + "   ·   " + LocalTime(backup.Header.Created) +
            "\nThis permanently removes the selected backup. Your current saves stay in place.");
        panel.Children.Add(Row("Cancel", () => PreviewBackup(backup, false), true));
        panel.Children.Add(Row("Delete this backup", () => { Recovery.Delete(backup); BrowseBackups(); }));
        ShowModal(panel);
    }

    private static readonly FilePickerFileType ProfileType = new("Halo Reloaded profile") { Patterns = ["*.haloprofile", "*.HALOPROFILE"] };
    private async Task<string?> NativeProfileFile(bool save)
    {
        if (save)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Halo Reloaded profile", DefaultExtension = "haloprofile", FileTypeChoices = [ProfileType],
                SuggestedFileName = $"Halo Reloaded - {engine.Profiles.Name} - {DateTime.Now:yyyyMMdd-HHmmss}.haloprofile"
            });
            return file?.TryGetLocalPath();
        }
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Halo Reloaded profile", FileTypeFilter = [ProfileType], AllowMultiple = false
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private void ImportProfile() => Run(async () =>
    {
        var path = await pickProfileFile(false);
        if (path == null || closing) return;
        ProfileBackup? backup = null;
        ProfileWork("Checking backup", (r, _, token) => backup = r.ReviewImport(ProfileArchive.Read(path, true, token), token),
            () => PreviewBackup(backup!, true), false);
    });

    private void ExportProfile() => Run(async () =>
    {
        var path = await pickProfileFile(true);
        if (path == null || closing) return;
        if (Path.GetExtension(path) == "") path += ".haloprofile";
        if (File.Exists(path)) { Message("Choose a new file", "An existing backup already uses this name. Export again with a new name to keep both copies."); return; }
        ProfileWork("Exporting profile", (r, p, token) => r.Export(p, path, token),
            () => Message("Profile exported", "Import this .haloprofile file on Windows, Linux or Mac. Online sign-in stays on this device.\n\n" + path), false);
    });
}
