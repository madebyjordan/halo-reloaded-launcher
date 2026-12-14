using System.IO.Compression;
using System.Text.Json;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private static void TestBackupHealth()
    {
        using var temp = new Temporary();
        var app = SeedBoth(temp, new Fixtures());
        var recovery = app.Recovery;
        var first = recovery.Backup(app.Profiles, BackupReason.AfterPlay)!;
        using (var zip = ZipFile.Open(first.Path, ZipArchiveMode.Update))
        {
            using var stream = zip.GetEntry("halo3/profile/save.dat")!.Open();
            stream.WriteByte((byte)'x');
        }
        var replacement = recovery.Backup(app.Profiles, BackupReason.AfterPlay)!;
        Check(replacement.Path != first.Path && ProfileArchive.Read(replacement.Path, true).Stamp == replacement.Stamp,
            "verify the previous payload before skipping unchanged progress");
        File.WriteAllText(app.Profiles.Halo3.Paths.Config, "[input]\nvibration=51\n");
        var controls = recovery.Backup(app.Profiles, BackupReason.AfterPlay)!;
        Check(controls.Path != replacement.Path && controls.Header.Games.Single(g => g.Game == Game.Halo3)
            .Controls["input/vibration"] == "51", "control changes alone are worth keeping");
        var other = ProfileFiles.Target(Title.Odst, app.Profiles.Odst, "profile/profile_settings.bin");
        File.WriteAllText(other, "bad settings");
        recovery.AfterPlay(app.Profiles, Title.Halo3);
        Check(recovery.Warning == null && recovery.List(Pilot)[0].Header.Games.Single().Game == Game.Halo3,
            "a damaged sibling cannot prevent a healthy game backup");
        string damaged = Path.Combine(recovery.Backups, "short.haloprofile");
        File.WriteAllText(damaged, "short");
        Fails<InvalidDataException>(() => ProfileArchive.Read(damaged, true), "reject truncated archive");
        Check(!recovery.List().Any(b => b.Path == damaged) && File.Exists(damaged), "keep unreadable backups intact");
    }

    private static void TestUnregisteredFolder()
    {
        using var temp = new Temporary();
        using var previous = new Temporary();
        var fake = new Fixtures();
        var app = new GameLibrary(new LibraryStore(temp.Root), fake, fake);
        app.SelectProfile("Current Player");
        var title = Title.Odst;
        var data = previous.Folder("old portable", "userdata");
        var old = new GameProfile(Pilot, "E0000000000003CC", new(data, Path.Combine(data, title.Ini),
            Path.Combine(data, "profiles"), Path.Combine(data, "dlc")));
        SeedProfile(title, old, "found");
        var recovery = app.Recovery;
        var before = File.ReadAllBytes(app.Store.LibraryFile);
        string root = Path.GetDirectoryName(data)!;
        var found = recovery.FindFolder(title, root, app.Profiles, default).Single();
        Check(found.Player.Name == Pilot && found.Player.Xuid == old.Xuid && found.Earned == 1 &&
            found.Files.Count == 4, "find the original named player in a portable installation");
        Check(recovery.FindFolder(title, data, app.Profiles, default).Single().Player == found.Player &&
            recovery.FindFolder(title, old.Paths.Profiles, app.Profiles, default).Single().Player == found.Player &&
            recovery.FindFolder(title, ProfileFiles.ProgressRoot(title, old), app.Profiles, default).Single().Player == found.Player,
            "recognize data, profiles and individual player folders");
        Check(File.ReadAllBytes(app.Store.LibraryFile).SequenceEqual(before), "a search does not change the active player");
        string source = ProfileFiles.Target(title, old, "profile/save.dat");
        File.WriteAllText(source, "changed after selection");
        Fails<IOException>(() => recovery.Repair(app.Profiles, title, found, default, root), "revalidate previous folder");
        found = recovery.FindFolder(title, root, app.Profiles, default).Single();
        recovery.Repair(app.Profiles, title, found, default, root);
        app.RefreshProfiles();
        var destination = ProfileFiles.Target(title, app.Profiles.Odst, "profile/save.dat");
        Check(app.Profiles.Name == Pilot && app.Profiles.Odst.Xuid == old.Xuid && File.ReadAllText(destination) ==
            File.ReadAllText(source) && app.State.Players.Any(x => x.Profiles == old.Paths.Profiles),
            "reconnect the selected player, remember the old path and preserve its original ID");
        recovery.UndoLast(app.Profiles, default);
        app.RefreshProfiles();
        Check(File.Exists(source) && !File.Exists(destination) && app.Profiles.Name == "Current Player",
            "undo a folder transfer without changing the source");
    }

    private static void TestRemainingProgress()
    {
        using var temp = new Temporary();
        var app = SeedBoth(temp, new Fixtures());
        var player = app.Profiles;
        var r = app.Recovery;
        string stats = ProfileFiles.Target(Title.Odst, player.Odst, "profile/achievements.bin");
        string settings = ProfileFiles.Target(Title.Odst, player.Odst, "profile/profile_settings.bin");
        string other = ProfileFiles.Target(Title.Halo3, player.Halo3, "profile/achievements.bin");
        var original = File.ReadAllBytes(other);
        File.WriteAllText(stats, "preserve damaged record");
        File.WriteAllText(settings + ".corrupt", "older damaged record");
        File.Delete(settings);
        var status = r.Inspect().Odst;
        Check(status.CanContinue && status.Active.DamagedFiles.Length == 2, "recognize damaged native and previously isolated records");
        r.KeepRemaining(player, status, default);
        string held = Directory.EnumerateFiles(Path.GetDirectoryName(stats)!, "achievements.bin.held-*").Single();
        Check(!File.Exists(stats) && File.ReadAllText(held) == "preserve damaged record" &&
            File.ReadAllBytes(other).SequenceEqual(original) && !r.Inspect().Odst.Blocked,
            "set aside only damaged files and leave readable progress intact");
        Check(r.List(Pilot).Single().Header.Files.All(f => f.Game != Game.Odst || !f.Name.EndsWith(".bin")),
            "safety backup contains readable progress only");
        File.WriteAllText(stats, "new");
        Fails<IOException>(() => r.UndoLast(player, default), "new files take precedence over held records");
        File.Delete(stats);
        r.UndoLast(player, default);
        Check(File.ReadAllText(stats) == "preserve damaged record" && File.ReadAllText(settings + ".corrupt") == "older damaged record"
            && !File.Exists(held), "undo restores held records to their original locations");
        File.Delete(stats);
        File.Delete(settings + ".corrupt");
        var missing = r.Inspect().Odst;
        Check(missing.Status == ProfileStatus.Missing && missing.CanContinue, "offer an informed decision for missing progress");
        r.KeepRemaining(player, missing, default);
        Check(!r.Inspect().Odst.Blocked && !File.Exists(stats), "acknowledging missing progress never invents achievements");
        r.UndoLast(player, default);
        Check(r.Inspect().Odst.Status == ProfileStatus.Missing, "undo restores missing-file detection");
    }

    private static void TestCopies()
    {
        using var temp = new Temporary();
        var fake = new Fixtures();
        var store = new LibraryStore(temp.Root);
        var old = temp.Folder("older standalone", "data");
        var game = Title.Halo3;
        var previous = new GameProfile(Pilot, PilotId, new GamePaths(old, Path.Combine(old, game.Ini),
            Path.Combine(old, "profiles"), Path.Combine(old, "dlc")));
        SeedProfile(game, previous, "from old install");
        Fixtures.Write(store.UserData, "halo3online/installs.txt", old + "\r\n" + old + "\r\nrelative\r\n");
        var app = new GameLibrary(store, fake, fake);
        var recovery = app.Recovery;
        var player = app.Profiles;
        var report = recovery.Inspect();
        Check(player.Name == Pilot && report.Halo3.Status == ProfileStatus.Missing && report.Halo3.Others.Length == 1,
            "identify the player and deduplicate earlier standalone folders");
        recovery.Repair(player, game, report.Halo3.Others[0], default);
        string current = ProfileFiles.Target(game, player.Halo3, "profile/save.dat");
        string alternate = ProfileFiles.Target(game, previous, "profile/save.dat");
        Check(File.ReadAllText(current) == "from old install" && File.Exists(alternate) && !recovery.Inspect().Attention,
            "reconnect one previous copy and preserve the source");
        File.WriteAllText(current, "new managed progress");
        Check(!recovery.Inspect().Attention, "suppress repeated warnings about the same chosen source");
        File.WriteAllText(alternate, "more standalone progress");
        var conflict = recovery.Inspect().Halo3;
        Check(conflict.Status == ProfileStatus.Conflict && conflict.Others[0].Earned == 1 &&
            conflict.Others[0].Activity != null, "recognize a real conflict and give comparison details");
        Fails<IOException>(() => recovery.Repair(player, game, null, default), "never resolve competing saves silently");
        File.WriteAllText(alternate, "copy changed since inspection");
        Fails<IOException>(() => recovery.Repair(player, game, conflict.Others[0], default), "stale selection");
        Check(File.ReadAllText(current) == "new managed progress", "no overwrite while choosing a copy");
        recovery.Repair(player, game, recovery.Inspect().Halo3.Active, default);
        Check(!recovery.Inspect().Attention && File.ReadAllText(current) == "new managed progress", "choose active copy and remember decision");
        File.WriteAllText(alternate, "selected");
        recovery.Repair(player, game, recovery.Inspect().Halo3.Others.Single(), default);
        Check(File.ReadAllText(current) == "selected" && File.ReadAllText(alternate) == "selected", "choose alternate progress");
        recovery.UndoLast(player, default);
        Check(File.ReadAllText(current) == "new managed progress" && File.ReadAllText(alternate) == "selected",
            "undo a copy choice keeps both originals");
        var settings = ProfileFiles.Target(game, player.Halo3, "profile/profile_settings.bin");
        var corrupt = File.ReadAllBytes(settings);
        corrupt[^1] ^= 1;
        File.WriteAllBytes(settings, corrupt);
        Check(recovery.Inspect().Halo3.Status == ProfileStatus.Damaged, "validate native settings checksum");
        recovery.Repair(player, game, recovery.Inspect().Halo3.Others.Single(), default);
        Check(ProfileFiles.SettingsValid(File.ReadAllBytes(settings)), "allow recovery from another healthy copy");
        string catalog = ProfileFiles.Target(game, player.Halo3, "catalog");
        File.WriteAllText(catalog, $"broken header\n{PilotId} {Pilot}\nE000000000000038 Separate Tag\n");
        recovery.Repair(player, game, null, default);
        Check(File.ReadAllText(catalog).Contains("E000000000000038 Separate Tag") && !recovery.Inspect().Halo3.Attention,
            "repair a damaged catalog while preserving other players");

        using var many = new Temporary();
        var other = new LibraryStore(many.Root);
        Identity(other.SharedProfiles, PilotId, Pilot);
        Identity(other.SharedProfiles, "E000000000000033", "Another Name");
        var chooser = new GameLibrary(other, fake, fake);
        Check(chooser.Recovery.Inspect().ChoosePlayer, "multiple names need a real player choice");
        Fails<ProfileAttentionException>(() => chooser.Recovery.BeforePlay(chooser.Profiles, Title.Odst), "avoid an accidental Player 1 start");
        chooser.SelectProfile("Player 1");
        Check(!chooser.Recovery.Inspect().ChoosePlayer, "explicitly choosing Player 1 is respected");
        for (int i = 0; i < 10; i++) Identity(other.SharedProfiles, $"E0000000000001{i:00}", "Other " + i);
        chooser.SelectProfile("New Player");
        Check(chooser.Recovery.Inspect().Odst.Status == ProfileStatus.Inaccessible, "prevent Player 1 fallback when ODST is full");
        Fails<ProfileAttentionException>(() => chooser.Recovery.BeforePlay(chooser.Profiles, Title.Odst), "block full catalog at Play");
        chooser.SelectProfile(Pilot);
        Check(!chooser.Recovery.Inspect().Odst.Blocked, "an existing ODST player still works in a full catalog");
        using var copied = new Temporary();
        var prior = new LibraryStore(copied.Root);
        var oldId = "E0000000000003CC";
        var legacy = new GameProfile(Pilot, oldId, prior.Paths(Title.Halo3));
        SeedProfile(Title.Halo3, legacy, "custom ID");
        var portable = new GameLibrary(prior, fake, fake);
        var selection = portable.Recovery.Inspect();
        Check(portable.Profiles.Halo3.Xuid == PilotId && selection.Halo3.Status == ProfileStatus.Missing &&
            selection.Halo3.Others.Single().Player.Xuid == oldId, "separate a copied catalog ID from Halo 3's hashed starting player");
        portable.Recovery.Repair(portable.Profiles, Title.Halo3, selection.Halo3.Others.Single(), default);
        Check(File.ReadAllText(ProfileFiles.Target(Title.Halo3, portable.Profiles.Halo3, "profile/save.dat")) == "custom ID" &&
            File.ReadAllText(ProfileFiles.Target(Title.Halo3, legacy, "profile/save.dat")) == "custom ID",
            "explicit recovery connects Halo 3 to its actual launch ID without removing the old files");
        string strict = ProfileFiles.Target(Title.Halo3, portable.Profiles.Halo3, "catalog");
        File.AppendAllText(strict, "not a valid catalog row\n");
        Check(portable.Recovery.Inspect().Halo3.Status == ProfileStatus.Metadata,
            "Halo 3 rejects the whole catalog when any row is malformed");
        portable.Recovery.Repair(portable.Profiles, Title.Halo3, null, default);
        Check(!File.ReadAllText(strict).Contains("not a valid"), "rebuild the native format");
        Identity(prior.SharedProfiles, oldId, Pilot);
        Identity(prior.SharedProfiles, "E0000000000001AA", Pilot);
        portable.RefreshProfiles();
        Check(portable.Profiles.Odst.Xuid == "E0000000000001AA", "match ODST's lowest-ID selection for duplicate names");
    }

    private static void TestPortableProfile()
    {
        using var source = new Temporary();
        using var destination = new Temporary();
        var fake = new Fixtures();
        var app = SeedBoth(source, fake);
        string path = Path.Combine(source.Folder("portable copy"), "Save export.haloprofile");
        var file = app.Recovery.Export(app.Profiles, path, default);
        var backup = ProfileArchive.Read(file.Path, true);
        Check(backup.Header.Name == Pilot && backup.Header.Files.Length == 8 && backup.Header.Games.All(x =>
            x.Controls.Count == 3 && x.Controls["bindings/jump"] == "space,mouse4" && x.Earned == 1),
            "portable identities, settings, saves, owned content, achievements and controller preferences");
        using (var archive = ZipFile.OpenRead(path))
        {
            Check(archive.Entries.Count == 9 && archive.Entries.All(e =>
            {
                using var reader = new StreamReader(e.Open());
                string data = reader.ReadToEnd();
                return !data.Contains("excluded-") && !data.Contains(source.Root) && !e.FullName.Contains("account");
            }), "exclude online data, machine paths, unknown preferences and shared DLC");
        }
        Fails<IOException>(() => app.Recovery.Export(app.Profiles, path, default), "never replace an existing export");
        Fails<InvalidOperationException>(() => app.Recovery.Delete(file), "do not delete portable files");
        var store = new LibraryStore(destination.Root);
        var target = new GameLibrary(store, fake, fake);
        target.SelectProfile("Local Hero");
        var local = target.Profiles;
        SeedProfile(Title.Halo3, local.Halo3, "different player");
        string localSave = ProfileFiles.Target(Title.Halo3, local.Halo3, "profile/save.dat");
        var config = store.Paths(Title.Halo3).Config;
        const string original = "[input]\nvibration=19\n[display]\nfullscreen=1\n";
        File.WriteAllText(config, original);
        var recovery = target.Recovery;
        recovery.Restore(backup, true, null, false, default);
        target.RefreshProfiles();
        var imported = target.Profiles;
        var odProgress = ProfileFiles.Target(Title.Odst, imported.Odst, "profile/save.dat");
        Check(imported.Name == Pilot && imported.Halo3.Xuid == PilotId && imported.Odst.Xuid == PilotId &&
            File.ReadAllText(odProgress) == "odst" && File.ReadAllText(localSave) == "different player",
            "import under a different root and preserve unrelated players");
        Check(File.ReadAllText(config) == original && !recovery.Inspect().Attention, "keep local controls by default");
        Check(recovery.List("Local Hero")[0].Header.Reason == BackupReason.BeforeImport, "safety backup for pre-import player");
        Check(File.ReadAllText(ProfileFiles.Target(Title.Halo3, imported.Halo3, "catalog")).Contains("Local Hero"),
            "do not drop other local identities");
        recovery.UndoLast(imported, default);
        target.RefreshProfiles();
        Check(!File.Exists(odProgress) && target.Profiles.Name == "Local Hero" && File.ReadAllText(config) == original,
            "undo import restores the prior player and removes only new files");
        recovery.Restore(backup, true, Title.Halo3, true, default);
        var input = Ini.Read(config);
        Check(input["input/vibration"] == "72" && input["display/fullscreen"] == "1" && input["bindings/jump"] == "space,mouse4"
            && !File.Exists(odProgress), "opt-in controls merge for one game without changing the other");
        string otherPath = ProfileFiles.Target(Title.Odst, imported.Odst, "identity");
        Identity(imported.Odst.Paths.Profiles, PilotId, "Different Name");
        Fails<InvalidDataException>(() => recovery.Restore(backup, true, Title.Odst, false, default), "ID in use by another gamertag");
        Check(File.ReadAllText(otherPath).Contains("Different Name") && !File.Exists(odProgress), "never touch conflicting profiles");
        TestBadBackups(source, target, backup);
    }

    private static void TestBadBackups(Temporary scratch, GameLibrary target, ProfileBackup preview)
    {
        var path = Path.Combine(scratch.Root, "invalid.haloprofile");
        var title = Title.Halo3;
        string current = ProfileFiles.Target(title, PlayerProfiles.Discover(target.Store).Halo3, "profile/save.dat");
        string original = File.ReadAllText(current);
        var game = new SavedGame(Game.Halo3, PilotId, null, null, []);
        var record = new SavedFile(Game.Halo3, "profile/save.dat", 3, ProfileFiles.DigestText("abc"));
        void Build(SavedFile entry, SavedGame? saved = null, bool extra = false)
        {
            using var output = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var zip = new ZipArchive(output, ZipArchiveMode.Create);
            using (var data = zip.CreateEntry(entry.Entry).Open()) data.Write("abc"u8);
            if (extra) zip.CreateEntry("unlisted");
            using var json = zip.CreateEntry("profile.json").Open();
            JsonSerializer.Serialize(json, new BackupHeader(1, Pilot, DateTimeOffset.UtcNow, BackupReason.Manual, [saved ?? game], [entry]));
        }
        Build(record with { Sha256 = new string('0', 64) });
        Fails<InvalidDataException>(() => ProfileArchive.Read(path, true), "reject mismatched payload digest");
        Build(record with { Name = "content/00000001/../escape.dat" });
        Fails<InvalidDataException>(() => ProfileArchive.Read(path, true), "reject unexpected paths");
        Build(record, extra: true);
        Fails<InvalidDataException>(() => ProfileArchive.Read(path, true), "reject unlisted entries");
        Build(record, game with { Controls = new() { ["bindings/unrecognized"] = "test" } });
        Fails<InvalidDataException>(() => ProfileArchive.Read(path, true), "only known input mappings are supported");
        Build(record with { Name = "profile/profile_settings.bin" });
        var invalid = ProfileArchive.Read(path, true);
        Fails<InvalidDataException>(() => target.Recovery.Restore(invalid, true, null, true, default), "invalid native settings");
        Build(record);
        Fails<InvalidDataException>(() => target.Recovery.Restore(preview with { Path = path }, true, null, false, default),
            "changed metadata between preview and restore");
        Fails<OperationCanceledException>(() => target.Recovery.Restore(preview, false, title, true, new CancellationToken(true)), "cancel safely");
        Check(File.ReadAllText(current) == original && !target.Recovery.Interrupted, "failed import leaves all local data in place");
    }
}
