namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private static async Task FolderRecovery()
    {
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Root, platform: Target.Linux);
        var t = Title.Halo3;
        Check(store.Paths(Title.Odst).Profiles.StartsWith(store.State + Path.DirectorySeparatorChar),
            "new Linux library stores managed profiles locally");
        Directory.CreateDirectory(store.SharedProfiles);
        Check(store.Paths(Title.Odst).Profiles == store.SharedProfiles, "preserve legacy shared profiles");
        var disc = Fixtures.Disc(temp.Folder("user", t.UnixName, "disc"), t);
        var stale = temp.Folder("empty");
        var entry = Path.Combine(temp.Root, "AppRun");
        File.WriteAllText(entry, "fixture");
        store.Change(t, s => s with { Install = new(entry, "v1.0.0", true, stale), Beta = true, Seconds = 99 });
        var active = store.Paths(t, store.Current[t].Install);
        Fixtures.Write(active.Data, "launcher.ini", "profile=Skorge\n");
        Fixtures.Write(store.Paths(Title.Odst).Data, "launcher.ini", "profile=Sk0rge\n");
        var fake = new Fixtures();
        var app = new GameLibrary(store, fake, fake);
        Check(app.Profiles.Name == PlayerProfiles.Default && store.Current.Profile == null &&
            app.Profiles.Names.Contains("Skorge") && app.Profiles.Names.Contains("Sk0rge"), "conflicting names need a choice");
        app.SelectProfile("Sk0rge");
        Check(store.ResolveDisc(t) == disc, "recover legacy Linux disc");
        var second = Fixtures.Disc(temp.Folder("library", "content", t.Key, "hr-second"), t);
        Check(store.ResolveDisc(t) == null, "ambiguous dumps require selection");
        await Throws<InvalidDataException>(() => Task.Run(() => app.Reconnect(t, stale, false)), "reject incomplete folder");
        app.Reconnect(t, Path.Combine(second, "maps"), false);
        var paths = store.Paths(t, app.State[t].Install);
        var packages = temp.Folder("Marketplace");
        Fixtures.Write(packages, "package", "PIRSfixture");
        app.Reconnect(t, packages, true);
        Check(store.Paths(t, app.State[t].Install).Dlc == packages, "reuse original Marketplace package folder");
        var dlc = temp.Folder("old library", "dlc");
        var maps = Path.Combine(dlc, "odst_mythic");
        Fixtures.Write(maps, "armory.map");
        await Throws<InvalidDataException>(() => Task.Run(() => app.Reconnect(t, dlc, true)), "reject partial map set");
        foreach (var map in DiscMedia.ExtraMaps) Fixtures.Write(maps, map);
        var sibling = temp.Folder("old library", "launcher-dlc", "odst_mythic");
        foreach (var map in DiscMedia.ExtraMaps) Fixtures.Write(sibling, map);
        Check(GamePaths.FindDlc(Path.GetDirectoryName(dlc)!, true) == null, "maps alone cannot confirm a catalogue");
        EarnAchievement(t, paths, app.Profiles[t].Xuid);
        var catalogue = new byte[14 + 79 * 36];
        "XACH"u8.CopyTo(catalogue);
        catalogue[13] = 79;
        for (byte i = 0; i < 79; i++) catalogue[15 + 36 * i] = (byte)(i + 1);
        File.WriteAllBytes(PlayerRecord.Catalogue(dlc), catalogue);
        Check(GamePaths.FindDlc(Path.GetDirectoryName(dlc)!) == dlc, "prefer complete Disc 2 over maps alone");
        app.Reconnect(t, maps, true);
        Check(app.Profiles[t].Name == "Sk0rge" && app.Profiles[t].Xuid != PlayerProfiles.LocalId("Skorge") &&
            PlayerRecord.Read(t, app.Profiles[t]).Total == 79, "recover expanded achievements for selected player");
        var reload = new LibraryStore(temp.Root, platform: Target.Linux);
        var game = reload.Current[t].Install!;
        Check(game.Disc == second && reload.Paths(t, game) == (paths with { Dlc = dlc }), "only selected paths changed");
        Check(reload.Current[t].Beta && reload.Current[t].Seconds == 99, "keep channel and playtime");
        await app.Run(new(t, Operation.Prepare), _ => { }, default);
        Check(fake.Called.Count == 1 && fake.Called[0].Arguments.Contains(dlc) &&
            !fake.Called[0].Arguments.Any(a => a.StartsWith("--odst-dlc=")), "prepare without ISO or re-extraction");
        Check(File.ReadAllText(Path.Combine(maps, "armory.map")) == "sample", "leave external maps untouched");
        var prior = game with { Version = "v0.9.0", LinkedPaths = null };
        store.Change(t, slot => slot with { Previous = prior });
        app.Rollback(t);
        Check(app.Profiles[t].Paths.Dlc == dlc && app.State[t].Install!.Disc == second, "rollback keeps reconnected folders");
        Directory.Move(disc, disc + "-away");
        Directory.Move(second, Path.Combine(temp.Root, "disconnected"));
        int calls = fake.Called.Count;
        Check((await app.Play(t)).ExitCode == 78 && fake.Called.Count == calls,
            "missing drive offers recovery without starting the game or downloading files");
        var result = new RunResult(6, "Halo 3 closed unexpectedly. (exit 6) Log: halo3.log");
        try { result.RequireSuccess(result.PlayFailure(t, paths.Data)); }
        catch (IOException error) { Check(error.Message == result.Message, "single crash diagnostic"); return; }
        throw new InvalidOperationException("exit 6 must remain an error");
    }
}
