namespace HaloReloaded.Tests;

internal static partial class Tests
{
    // Optional read-only smoke check against the real library and release feeds.
    // No package download, profile access, library writes or game processes.
    private static async Task GameOffers()
    {
        var file = Path.Combine(LibraryStore.DefaultHome, "library.json");
        var before = File.ReadAllBytes(file);
        var store = new LibraryStore();
        Check(!store.NeedsLibraryRecovery && !store.Current.Offline, "ready to check for game updates");
        var releases = new Releases();
        foreach (var t in store.Titles)
        {
            var slot = store.Current[t];
            if (slot.Install is not { } game) continue;
            var release = await releases.Find(t, slot.Beta, null, default);
            Console.WriteLine($"{t.Name} {(game.Managed ? "managed" : "linked")} {game.Version}, " +
                $"{slot.Branch} feed {release.Version}, offered={release.OfferedFor(slot)}");
        }
        Check(before.SequenceEqual(File.ReadAllBytes(file)), "check did not change the library");
    }

    private static async Task LinkedUpdates()
    {
        using (var temp = new Temporary())
        {
            string data = temp.Folder("data"), stage = temp.Folder("stage");
            File.WriteAllText(Path.Combine(stage, "setup.log"), "shader diagnostic");
            var failure = new RunResult(6, "Shader Compilation Failed");
            Check(failure.PlayFailure(Title.Halo3, data).Contains("halo3.log"), "exit 6 identifies the crash log");
            await Throws<IOException>(() => Task.Run(() => failure.RequirePrepared(Title.Halo3, stage, data)),
                "failed preparation stays a failure");
            Check(File.ReadAllText(Path.Combine(data, "last-failed-setup.log")) == "shader diagnostic",
                "preserve setup diagnostics outside staging");
        }
        foreach (var t in Title.All)
        {
            using var temp = new Temporary();
            var store = new LibraryStore(temp.Folder("state"));
            bool win = OperatingSystem.IsWindows();
            var root = temp.Folder("Original launcher", t.Key);
            foreach (var (name, data) in Fixtures.Files(t, "v0.21.0-beta.30", win))
                Fixtures.Write(root, name, data);
            Fixtures.Write(root, "portable.txt");
            var entry = Path.Combine(root, t.EntryName(win));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(entry, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var disc = Fixtures.Disc(temp.Folder("Original disc"), t);
            var paths = store.Paths(t, store.Link(t, entry));
            Fixtures.Write(paths.Data, "launcher.ini", $"disc_path={disc}\nchannel=beta\n");
            Fixtures.Write(paths.Data, "setup.ready");
            Fixtures.Write(Path.GetDirectoryName(paths.Config)!, Path.GetFileName(paths.Config), "saved configuration");
            var fake = new Fixtures { Version = "v0.21.0-beta.31" };
            var app = new GameLibrary(store, fake, fake);
            app.Link(t, entry);
            Check(app.State[t].Beta && app.State[t].Install!.LinkedPaths == paths, "manual link imports channel and paths");

            // Reproduce a pre-upgrade library where manual links defaulted to Release.
            store.Change(t, s => s with { Install = s.Install! with { LinkedPaths = null }, Beta = false, Seconds = 987 });
            store.Change(t.Other, s => s with { Install = new(Path.Combine(temp.Root, "sibling"), "v0.3.1", true) });
            store = new LibraryStore(store.State);
            app = new GameLibrary(store, fake, fake);
            var sibling = app.State[t.Other];
            var original = app.State[t].Install!;
            Check(app.State[t].Beta && original.LinkedPaths == paths, "an existing beta link is migrated");
            store.Change(t, s => s with { Beta = false });
            Check(!new LibraryStore(store.State).Current[t].Beta, "explicit channel survives standalone preferences");
            store.Change(t, s => s with { Beta = true });
            app.SelectProfile(Pilot);
            var player = app.Profiles[t];
            SeedProfile(t, player, "existing progress");
            app.RefreshProfiles();
            var config = File.ReadAllBytes(paths.Config);
            var setup = File.ReadAllBytes(Path.Combine(paths.Data, "default.pe"));
            var offer = await app.Latest(t, default);
            Check(offer.OfferedFor(app.State[t]), "linked beta gets an offer");
            var job = new Job(t, Operation.Update, Target: offer);
            Task Update(CancellationToken token = default) => app.Run(job, _ => { }, token);
            fake.InvalidPackage = true;
            await Throws<InvalidDataException>(() => Update(), "reject invalid linked update");
            fake.InvalidPackage = false;
            using var cancel = new CancellationTokenSource();
            fake.PauseUpdate = true;
            await Throws<OperationCanceledException>(() => app.Run(job, p =>
            {
                if (p.Fraction > .4) cancel.Cancel();
            }, cancel.Token), "cancel linked update");
            fake.PauseUpdate = false;
            Check(app.State[t].Install == original && File.Exists(entry) && app.State[t].Previous == null,
                "a failed or cancelled update retains the original");
            await Update();
            var next = app.State[t].Install!;
            Check(next.Managed && next.Version == offer.Version && next.Disc == disc && !next.NeedsSetup &&
                next.Entry != entry && File.Exists(next.Entry) && File.Exists(entry), "verified side-by-side replacement");
            Check(app.State[t].Seconds == 987 && app.State[t.Other] == sibling && app.State[t].Previous == original &&
                fake.Called.Count == 0 && !offer.OfferedFor(app.State[t]), "only update the requested game, no setup or launch");
            Check(app.Profiles[t] == player && app.Profiles[t].Paths == paths, "preserve selected linked player");
            Check(File.ReadAllBytes(paths.Config).SequenceEqual(config), "keep configuration");
            Check(File.ReadAllText(ProfileFiles.Target(t, player, "profile/save.dat")) == "existing progress",
                "keep campaign progress");
            Check(File.ReadAllBytes(Path.Combine(paths.Data, "default.pe")).SequenceEqual(setup), "keep prepared game data");
            var info = Command.Play(t, next, app.Profiles[t]).StartInfo();
            Check(info.Environment["RECOMPLAUNCHER_DATA"] == paths.Data && info.ArgumentList.Contains(paths.Config) &&
                (t == Title.Halo3 ? info.ArgumentList.Contains(paths.Dlc) : info.Environment["ODST_PROFILES"] == paths.Profiles),
                "updated program uses original player folders");
            app.Rollback(t);
            Check(app.State[t].Install == original && app.Profiles[t] == player, "switch back to original linked game");
            app.Rollback(t);
            Check(app.State[t].Install == next, "switch forward again");
            fake.Version = "v0.21.0-beta.32";
            await app.Run(new(t, Operation.Update), _ => { }, default);
            Check(new LibraryStore(store.State).LoadProfiles()[t] == player && File.Exists(entry),
                "subsequent update and restart honor the linked folders");
            app.Remove(t);
            Check(File.Exists(entry) && File.Exists(paths.Config) && !File.Exists(next.Entry),
                "removal retires downloads only");
        }
    }
}
