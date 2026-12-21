using System.Buffers.Binary;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private const string Pilot = "Night Owl";
    private static readonly string PilotId = PlayerProfiles.LocalId(Pilot);

    private static void Fails<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { checks++; return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name + " for " + message);
    }

    private static byte[] NativeSettings()
    {
        byte[] data = new byte[40];
        "H3PS"u8.CopyTo(data);
        data[4] = 1;
        data[8] = 1;
        data[12] = 16;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 0x10040012);
        data[28] = 1;
        data[32] = 4;
        data[36] = 2;
        uint hash = 2166136261;
        foreach (byte b in data[24..]) hash = unchecked((hash ^ b) * 16777619);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), hash);
        return data;
    }

    private static void SeedProfile(Title t, GameProfile player, string progress)
    {
        var paths = player.Paths;
        Directory.CreateDirectory(paths.Data);
        Fixtures.Write(paths.Profiles, "catalog.txt", $"H3PROFILES 1\n{player.Xuid} {player.Name}\n");
        if (t == Title.Odst) Identity(paths.Profiles, player.Xuid, player.Name);
        EarnAchievement(t, paths, player.Xuid);
        File.WriteAllBytes(ProfileFiles.Target(t, player, "profile/profile_settings.bin"), NativeSettings());
        Fixtures.Write(ProfileFiles.ProgressRoot(t, player), "save.dat", progress);
        Fixtures.Write(ProfileFiles.ContentRoot(t, player), "00000001/campaign/slot.dat", progress + " slot");
        Fixtures.Write(paths.Data, "live_account.json", "excluded-online");
        Fixtures.Write(ProfileFiles.ProgressRoot(t, player), "live_account_private.json", "excluded-player");
        Fixtures.Write(ProfileFiles.ContentRoot(t, player), "00000002/dlc/other.dat", "excluded-dlc");
        Fixtures.Write(paths.Data, t.Ini,
            "[input]\nvibration=72\ncontroller_aiming=modern\n[bindings]\njump=space,mouse4\nunknown=excluded-binding\n[network]\nname=excluded-network\n");
    }

    private static GameLibrary SeedBoth(Temporary temp, Fixtures fake)
    {
        var app = new GameLibrary(new LibraryStore(temp.Root), fake, fake);
        app.SelectProfile(Pilot);
        foreach (var title in Title.All) SeedProfile(title, app.Profiles[title], title.Key);
        app.RefreshProfiles();
        app.Recovery.RememberHealthy(app.Recovery.Inspect(app.Profiles));
        return app;
    }

    private static async Task RecoveryTests()
    {
        using var temp = new Temporary();
        var fake = new Fixtures();
        var store = new LibraryStore(temp.Root);
        var app = new GameLibrary(store, fake, fake);
        var recovery = app.Recovery;
        Check(store.Current.AutomaticProfileBackups && !recovery.Inspect().Attention,
            "automatic backups start enabled in an empty library");
        foreach (var t in Title.All)
            await app.Run(new(t, Operation.Install, Fixtures.Disc(temp.Folder(t.Key + " disc"), t)), _ => { }, default);
        app.SelectProfile(Pilot);
        var p = app.Profiles;
        Check(recovery.Inspect().Halo3.Status == ProfileStatus.Ready, "first play is safe without any saves");
        foreach (var t in Title.All) SeedProfile(t, p[t], t.Key);
        var health = recovery.Inspect();
        Check(!health.Attention && health.Halo3.Active.Earned == 1 && health.Odst.Active.Files.Count == 4,
            "read independent native records and approved progress");
        recovery.RememberHealthy(health);
        Check(store.Current.Players.Length == 2 && store.Current.Players.All(x => x.Id == PilotId && x.HadProgress
            && x.Settings && x.Saves && x.Achievements && x.HadIdentity), "remember identities and evidence separately");
        await app.Play(Title.Odst);
        var first = recovery.List().Single();
        Check(first.Header.Reason == BackupReason.AfterPlay && first.Header.Files.Length == 8, "backup after a successful game");
        Check(store.Current.Last(Title.Odst, Pilot)?.Played != null && store.Current.Last(Title.Halo3, Pilot)?.Played == null,
            "track a separate last-played time");
        await app.Play(Title.Halo3);
        Check(recovery.List().Single().Path == first.Path, "skip duplicate progress when play time alone changes");
        string path = ProfileFiles.Target(Title.Odst, p.Odst, "profile/save.dat");
        File.WriteAllText(path, "updated progress");
        fake.Exit = 1;
        await app.Play(Title.Odst);
        Check(recovery.List().Count == 1, "failed game exit leaves last good backup untouched");
        fake.Exit = 0;
        await app.Play(Title.Odst);
        Check(recovery.List().Count == 2, "new progress produces an automatic backup");
        var manual = recovery.Backup(p, BackupReason.Manual)!;
        fake.Version = "v1.0.1";
        await app.Run(new(Title.Halo3, Operation.Update), _ => { }, default);
        Check(recovery.List(Pilot)[0].Header.Reason == BackupReason.GameUpdate, "backup as part of managed game update");
        await app.Run(new(Title.Halo3, Operation.Repair), _ => { }, default);
        Check(recovery.List(Pilot)[0].Header.Reason == BackupReason.GameRepair, "protect profiles before managed game repair");
        for (int i = 0; i < 6; i++)
        {
            File.WriteAllText(path, "progress " + i);
            recovery.Backup(p, BackupReason.AfterPlay);
        }
        var all = recovery.List(Pilot);
        Check(all.Count == 6 && all.Count(x => x.Header.Automatic) == 5 && File.Exists(manual.Path) && !File.Exists(first.Path),
            "rotate five automatic copies and keep all manual backups");
        store.Save(store.Current with { AutomaticProfileBackups = false });
        File.WriteAllText(path, "newest");
        await app.Play(Title.Odst);
        fake.Version = "v1.0.2";
        await app.Run(new(Title.Halo3, Operation.Update), _ => { }, default);
        Check(recovery.List(Pilot)[0].Path == all[0].Path, "switch suppresses automatic game and update backups");
        Check(!new LibraryStore(temp.Root).Current.AutomaticProfileBackups, "persist the backup preference");
        string native = ProfileFiles.Target(Title.Odst, p.Odst, "identity");
        File.Delete(native);
        Check(recovery.Inspect().Odst.Status == ProfileStatus.Metadata, "detect missing ODST identity");
        recovery.Repair(p, Title.Odst, null, default);
        Check(!recovery.Inspect().Attention && File.Exists(native) && File.ReadAllText(path) == "newest",
            "metadata repair reconnects ODST without altering progress");
        Check(recovery.List(Pilot)[0].Header.Reason == BackupReason.BeforeRepair && recovery.HasUndo,
            "safety backup remains mandatory even if automatic backups are off");
        recovery.UndoLast(p, default);
        Check(!File.Exists(native) && !recovery.HasUndo && recovery.Inspect().Odst.Status == ProfileStatus.Metadata,
            "undo reverses only the repair");
        recovery.Repair(p, Title.Odst, null, default);
        string stats = ProfileFiles.Target(Title.Odst, p.Odst, "profile/achievements.bin");
        var good = File.ReadAllBytes(stats);
        File.Delete(stats);
        Check(recovery.Inspect().Odst.Status == ProfileStatus.Missing, "detect loss of achievements even if saves are present");
        int calls = fake.Called.Count;
        await Throws<ProfileAttentionException>(() => app.Play(Title.Odst), "block an unexpected empty start");
        Check(fake.Called.Count == calls && !app.Busy, "no process on blocked play");
        await app.Play(Title.Halo3);
        Check(fake.Called.Count == calls + 1, "a healthy sibling game remains playable");
        File.WriteAllText(stats, "damaged");
        Check(recovery.Inspect().Odst.Status == ProfileStatus.Damaged, "detect corrupt native achievements");
        Fails<InvalidDataException>(() => recovery.Backup(p, BackupReason.Manual), "never export corrupt progress");
        recovery.Restore(manual, false, Title.Odst, false, default);
        Check(File.ReadAllBytes(stats).SequenceEqual(good) && File.ReadAllText(path) == "updated progress",
            "repair damaged progress from a verified backup");
        var reviewed = recovery.ReviewImport(manual, default);
        File.WriteAllText(path, "newer progress");
        Fails<IOException>(() => recovery.Restore(reviewed, true, Title.Odst, false, default),
            "a save written since the import preview needs a new review");
        Fails<IOException>(() => recovery.UndoLast(p, default), "undo protects newer progress");
        Check(File.ReadAllText(path) == "newer progress" && recovery.HasUndo, "keep newer file and undo choice");
        File.WriteAllText(path, "updated progress");
        recovery.UndoLast(p, default);
        Check(File.ReadAllText(stats) == "damaged" && File.ReadAllText(path) == "newest", "undo preserves exact damaged originals");
        File.WriteAllBytes(stats, good);
        File.SetAttributes(stats, File.GetAttributes(stats) | FileAttributes.ReadOnly);
        try { Check(recovery.Inspect().Odst.Status == ProfileStatus.Inaccessible, "recognize a read-only file"); }
        finally { File.SetAttributes(stats, File.GetAttributes(stats) & ~FileAttributes.ReadOnly); }
        recovery.Delete(manual);
        Check(!File.Exists(manual.Path), "explicitly remove one manual backup");
        TestCopies();
        TestUnregisteredFolder();
        TestRemainingProgress();
        TestPortableProfile();
        TestBackupHealth();
        TestUndoScope();
        TestAccountRepair();
        TestRecoveryJournal();
        TestLibraryRecovery();
        await FinishedMission();
        await ReleasedNotes();
        ForgeMaps();
    }
}
