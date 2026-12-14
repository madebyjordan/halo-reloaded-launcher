using System.IO.Compression;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private static GameProfile SeparatePlayer(Title title, string data, string name, string? id = null) =>
        new(name, id ?? PlayerProfiles.LocalId(name), new(data, Path.Combine(data, title.Ini),
            Path.Combine(data, "profiles"), Path.Combine(data, "dlc")));

    private static void TestAccountRepair()
    {
        using var temp = new Temporary();
        var fake = new Fixtures();
        var app = new GameLibrary(new LibraryStore(temp.Root), fake, fake);
        var recovery = app.Recovery;
        app.SelectProfile(PlayerProfiles.Default);
        var before = File.ReadAllBytes(app.Store.LibraryFile);
        Check(recovery.SearchAccounts(default).Length == 0, "do not invent a recoverable account for an empty library");
        Fails<OperationCanceledException>(() => recovery.SearchAccounts(new CancellationToken(true)), "cancel discovery");

        var h3 = SeparatePlayer(Title.Halo3, temp.Folder("Downloads", "Old copy", "data"), Pilot);
        var odst = SeparatePlayer(Title.Odst, temp.Folder("Games", "ODST portable", "userdata"), Pilot, "E0000000000003CC");
        var other = SeparatePlayer(Title.Halo3, temp.Folder("Desktop", "Halo 3", "data"), "Green Team");
        SeedProfile(Title.Halo3, h3, "halo progress");
        SeedProfile(Title.Odst, odst, "odst progress");
        SeedProfile(Title.Halo3, other, "another player");
        File.WriteAllText(Path.Combine(other.Paths.Profiles, "catalog.txt"), $"torn header\n{other.Xuid} {other.Name}\n");
        var results = recovery.SearchAccounts(default);
        var chosen = results.Single(a => a.Name == Pilot);
        var folderResult = recovery.SearchAccounts(default, h3.Paths.Data).Single();
        Check(folderResult.Name == Pilot && folderResult.HasProgress(Title.Halo3) && !folderResult.HasProgress(Title.Odst),
            "search a selected folder with no manual game choice");
        Check(results.Length == 2 && results.Any(a => a.Name == other.Name),
            "find other gamertags even with a damaged catalog and Player 1 selected");
        Check(chosen.HasProgress(Title.Halo3) && chosen.HasProgress(Title.Odst) && chosen.LastActive.HasValue,
            "one account contains both games from distinct unregistered installations");
        Check(app.Profiles.Name == PlayerProfiles.Default && before.SequenceEqual(File.ReadAllBytes(app.Store.LibraryFile)) &&
            !Directory.Exists(app.Store.SharedProfiles) && recovery.List().Count == 0, "a search has no side effects");
        Fails<OperationCanceledException>(() => recovery.RepairAccount(chosen, new CancellationToken(true)), "cancel selected repair");
        Check(before.SequenceEqual(File.ReadAllBytes(app.Store.LibraryFile)) && !recovery.HasUndo, "cancellation before any mutation");

        recovery.RepairAccount(chosen, default);
        app.RefreshProfiles();
        var selected = app.Profiles;
        string haloSave = ProfileFiles.Target(Title.Halo3, selected.Halo3, "profile/save.dat");
        string odstSave = ProfileFiles.Target(Title.Odst, selected.Odst, "profile/save.dat");
        Check(selected.Name == Pilot && selected.Halo3.Xuid == PilotId && selected.Odst.Xuid == odst.Xuid,
            "use the native launch ID for each title after one account selection");
        Check(File.ReadAllText(haloSave) == "halo progress" && File.ReadAllText(odstSave) == "odst progress" &&
            !recovery.Inspect().Attention, "both titles reconnect in one operation");
        Check(Title.All.All(t => !File.Exists(Path.Combine(selected[t].Paths.Data, "live_account.json"))) &&
            File.ReadAllText(ProfileFiles.Target(Title.Halo3, other, "profile/save.dat")) == "another player",
            "ignore sign-in files and unrelated players");
        Check(recovery.List().Any(b => b.Header.Reason == BackupReason.BeforeRepair) && recovery.HasUndo,
            "one selection creates a safety copy and undo");
        Check(recovery.SearchAccounts(default).All(a => a.Name != PlayerProfiles.Default),
            "a blank safety archive does not create a Player 1 result");
        Check(new LibraryStore(temp.Root).LoadProfiles().Odst.Xuid == odst.Xuid, "chosen player and copied ID survive restart");
        recovery.UndoLast(selected, default);
        app.RefreshProfiles();
        Check(!File.Exists(haloSave) && !File.Exists(odstSave) && app.Profiles.Name == PlayerProfiles.Default &&
            File.ReadAllText(ProfileFiles.Target(Title.Odst, odst, "profile/save.dat")) == "odst progress",
            "one undo restores the former selection and both games while preserving the sources");
        Check(fake.Called.Count == 0, "no game or external installer was needed for repair");
        TestBackupOnlyAccount();
        TestAutomaticRepairGuards();
        TestIdentityOnlyRepair();
    }

    private static void TestIdentityOnlyRepair()
    {
        using var temp = new Temporary();
        var fake = new Fixtures();
        var app = new GameLibrary(new LibraryStore(temp.Root), fake, fake);
        app.SelectProfile(PlayerProfiles.Default);
        const string copied = "E00000000000019F";
        string root = temp.Folder("Games", "ODST", "userdata", "profiles");
        Identity(root, copied, Pilot);
        var account = app.Recovery.SearchAccounts(default).Single();
        Check(account.Name == Pilot && !account.HasProgress(Title.Odst), "recognize an ODST identity before its first save");
        app.Recovery.RepairAccount(account, default);
        app.RefreshProfiles();
        Check(app.Profiles.Odst.Xuid == copied && ProfileIdentity.Inspect(Title.Odst, app.Profiles.Odst, false).IdentityFile,
            "keep a verified custom ODST identity even without progress files");
    }

    private static void TestBackupOnlyAccount()
    {
        using var original = new Temporary();
        using var restored = new Temporary();
        var fake = new Fixtures();
        var origin = SeedBoth(original, fake);
        var app = new GameLibrary(new LibraryStore(restored.Root), fake, fake);
        app.SelectProfile(PlayerProfiles.Default);
        var recovery = app.Recovery;
        string folder = restored.Folder("Documents");
        var good = origin.Recovery.Export(origin.Profiles, Path.Combine(folder, "previous.haloprofile"), default);
        Directory.CreateDirectory(recovery.Backups);
        var damaged = origin.Recovery.Export(origin.Profiles, Path.Combine(recovery.Backups, "newer.haloprofile"), default);
        using (var archive = ZipFile.Open(damaged.Path, ZipArchiveMode.Update))
        using (var stream = archive.GetEntry("halo3/profile/save.dat")!.Open()) stream.WriteByte(0);
        var account = recovery.SearchAccounts(default).Single();
        Check(account.Name == Pilot && account.Copies.Length == 0 && account.Backups.Length == 2,
            "merge local archives and portable exports into one backup-only player");
        recovery.RepairAccount(account, default);
        app.RefreshProfiles();
        Check(app.Profiles.Name == Pilot && !recovery.Inspect().Attention && Title.All.All(t =>
            File.ReadAllText(ProfileFiles.Target(t, app.Profiles[t], "profile/save.dat")) == t.Key),
            "skip a damaged local archive and restore both titles from a verified export");
        Check(File.Exists(good.Path) && File.Exists(damaged.Path) &&
            Title.All.All(t => !File.Exists(app.Profiles[t].Paths.Config)), "keep original archives and do not replace shared controls");
    }

    private static void TestAutomaticRepairGuards()
    {
        using var temp = new Temporary();
        var fake = new Fixtures();
        var app = SeedBoth(temp, fake);
        var recovery = app.Recovery;
        var player = app.Profiles;
        var good = recovery.Backup(player, BackupReason.Manual)!;
        var save = ProfileFiles.Target(Title.Halo3, player.Halo3, "profile/save.dat");
        var stats = ProfileFiles.Target(Title.Halo3, player.Halo3, "profile/achievements.bin");
        var settings = ProfileFiles.Target(Title.Odst, player.Odst, "profile/profile_settings.bin");
        var oldSave = ProfileFiles.Target(Title.Odst, player.Odst, "profile/save.dat");
        var identity = ProfileFiles.Target(Title.Odst, player.Odst, "identity");
        File.WriteAllText(save, "newer working save");
        File.WriteAllText(stats, "bad");
        File.Delete(settings);
        File.Delete(oldSave);
        File.Delete(identity);
        var past = app.State.Last(Title.Odst, Pilot)!;
        app.Store.Save(app.State.Remember(past with { Settings = false }));
        var account = recovery.SearchAccounts(default).Single();
        recovery.RepairAccount(account, default);
        Check(File.ReadAllText(save) == "newer working save" && File.ReadAllBytes(settings).SequenceEqual(NativeSettings()) &&
            File.Exists(identity) && recovery.Inspect().Halo3.Active.Earned == 1 && !recovery.Inspect().Attention,
            "recover only the damaged or missing components in both titles");
        Check(File.ReadAllText(oldSave) == "odst", "recover a missing save even if an owned content folder survived");
        recovery.UndoLast(player, default);
        Check(!File.Exists(settings) && !File.Exists(identity) && File.ReadAllText(stats) == "bad" && File.Exists(good.Path),
            "undo returns both games to their precise prior state");

        using var stale = new Temporary();
        var empty = new GameLibrary(new LibraryStore(stale.Root), fake, fake);
        empty.SelectProfile(PlayerProfiles.Default);
        var external = SeparatePlayer(Title.Halo3, stale.Folder("Games", "Halo3", "data"), Pilot);
        SeedProfile(Title.Halo3, external, "external progress");
        var result = empty.Recovery.SearchAccounts(default).Single();
        File.WriteAllText(ProfileFiles.Target(Title.Halo3, external, "profile/save.dat"), "changed after scan");
        Fails<IOException>(() => empty.Recovery.RepairAccount(result, default), "stale search result");
        Check(empty.State.Profile == PlayerProfiles.Default && !empty.Recovery.HasUndo &&
            !Directory.Exists(empty.Store.Paths(Title.Halo3).Profiles), "a stale result cannot create a blank replacement");
    }
}
