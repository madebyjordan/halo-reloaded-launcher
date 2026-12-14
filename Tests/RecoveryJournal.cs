namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private static void TestUndoScope()
    {
        using var temp = new Temporary();
        var app = SeedBoth(temp, new Fixtures());
        var recovery = app.Recovery;
        string identity = ProfileFiles.Target(Title.Odst, app.Profiles.Odst, "identity");
        File.Delete(identity);
        recovery.Repair(app.Profiles, Title.Odst, null, default);
        Check(ProfileTransaction.UndoPlayer(app.Store) == Pilot, "identify the player affected by the last repair");
        app.SelectProfile("New Friend");
        var other = app.Profiles;
        recovery.AfterPlay(other, Title.Halo3);
        var history = app.State.Last(Title.Halo3, other.Name);
        int backupCount = recovery.List(other.Name).Count;
        Fails<IOException>(() => recovery.UndoLast(other, default), "a different player cannot undo a repair");
        Check(File.Exists(identity) && recovery.HasUndo && recovery.List(other.Name).Count == backupCount,
            "a refused undo cannot change files or rotate the other player's backups");
        app.SelectProfile(Pilot);
        recovery.AfterPlay(app.Profiles, Title.Halo3);
        var last = app.State.Last(Title.Halo3, Pilot);
        recovery.UndoLast(app.Profiles, default);
        Check(!File.Exists(identity) && history?.Played != null && last?.Played != null &&
            app.State.Last(Title.Halo3, Pilot) == last && app.State.Last(Title.Halo3, other.Name) == history &&
            app.State.KnownProfiles.Contains(other.Name), "preserve newer history for the sibling game and other players");
    }

    private static void TestRecoveryJournal()
    {
        using var temp = new Temporary();
        var app = SeedBoth(temp, new Fixtures());
        var store = app.Store;
        var t = Title.Halo3;
        var player = app.Profiles.Halo3;
        string file = ProfileFiles.Target(t, player, "profile/save.dat");
        string catalog = ProfileFiles.Target(t, player, "catalog");
        string names = File.ReadAllText(catalog);
        using (var tx = new ProfileTransaction(store))
        {
            tx.Text(t, player, "profile/save.dat", "partial");
            tx.Text(t, player, "catalog", "not reached");
            Fails<IOException>(() => tx.Commit(() => store.Current, default,
                _ => throw new IOException("Synthetic interruption")), "rollback after write");
        }
        Check(File.ReadAllText(file) == "halo3" && File.ReadAllText(catalog) == names && !app.Recovery.Interrupted,
            "an interrupted edit rolls back changed files only");
        using (var tx = new ProfileTransaction(store))
        {
            tx.Text(t, player, "profile/save.dat", "new version");
            tx.Commit(() => store.Current, default);
        }
        string pending = Path.Combine(store.RecoveryFolder, "profile-pending.json");
        File.Move(Path.Combine(store.RecoveryFolder, "profile-undo.json"), pending);
        var resumed = new ProfileRecovery(new LibraryStore(temp.Root));
        Check(resumed.Interrupted, "find an unfinished journal on restart");
        File.WriteAllText(file, "external change");
        Fails<IOException>(resumed.RecoverInterrupted, "do not roll back over a newer file");
        Check(resumed.Interrupted && File.ReadAllText(file) == "external change", "leave a changed target untouched");
        File.WriteAllText(file, "new version");
        resumed.RecoverInterrupted();
        Check(File.ReadAllText(file) == "halo3" && !resumed.Interrupted && !resumed.HasUndo, "restart safely completes rollback");
        Fixtures.Write(store.RecoveryFolder, "profile-pending.json", "unreadable");
        resumed.KeepCurrentFiles();
        Check(!resumed.Interrupted && Directory.EnumerateFiles(store.RecoveryFolder, "unresolved-*.json").Count() == 1 &&
            File.ReadAllText(file) == "halo3", "explicitly keep current progress and preserve the damaged journal");
    }

    private static void TestLibraryRecovery()
    {
        using var temp = new Temporary();
        var app = SeedBoth(temp, new Fixtures());
        var store = app.Store;
        var backup = app.Recovery.Backup(app.Profiles, BackupReason.Manual)!;
        File.Delete(store.LastLibrary);
        store.EnsureRecoveryCopy();
        Check(File.Exists(store.LastLibrary), "seed a recovery copy for older launcher installations");
        File.WriteAllText(store.LibraryFile, "torn write");
        var damaged = new LibraryStore(temp.Root);
        Check(damaged.NeedsLibraryRecovery && damaged.HasLastLibrary && damaged.Current.Profile == Pilot &&
            damaged.Current.Players.Length == 2, "recover name and both locations independently of a broken library");
        Fails<InvalidOperationException>(() => damaged.Save(damaged.Current), "require confirmation before replacing a damaged library");
        Check(File.ReadAllText(store.LibraryFile) == "torn write", "opening a damaged library is read-only");
        damaged.RecoverLibrary();
        Check(!new LibraryStore(temp.Root).NeedsLibraryRecovery &&
            Directory.EnumerateFiles(store.RecoveryFolder, "library-damaged-*.json").Count() == 1, "preserve original and recover the mirror");
        File.Delete(store.LibraryFile);
        var absent = new LibraryStore(temp.Root);
        Check(absent.NeedsLibraryRecovery && absent.HasLastLibrary && absent.Current.Profile == Pilot, "missing primary library");
        absent.RecoverLibrary();
        File.WriteAllText(store.LibraryFile, "{}");
        File.WriteAllText(store.LastLibrary, "broken");
        var fresh = new LibraryStore(temp.Root);
        var recovery = new ProfileRecovery(fresh);
        Check(fresh.NeedsLibraryRecovery && !fresh.HasLastLibrary && recovery.List().Single().Path == backup.Path,
            "find independent archives even without a library");
        fresh.RecoverLibrary();
        recovery.Restore(backup, false, null, false, default);
        Check(new LibraryStore(temp.Root).Current.Profile == Pilot && !recovery.Inspect().Attention,
            "recover from a backup after rebuilding the library");
    }
}
