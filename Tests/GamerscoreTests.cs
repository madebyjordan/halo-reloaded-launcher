using System.IO.Compression;
using System.Text.Json;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    // SeedProfile earns ID 2. Use it in both titles, with different point values.
    private static void SeedScore(GameProfile player, byte points)
    {
        string path = Path.Combine(player.Paths.Data, "default.pe");
        var data = File.ReadAllBytes(path);
        data[63] = points;
        File.WriteAllBytes(path, data);
    }

    private static void CheckGamerscore()
    {
        using var temp = new Temporary();
        var fake = new Fixtures();
        GameLibrary Device(string folder, Target platform) => new(new LibraryStore(temp.Folder(folder), platform: platform), fake, fake);
        static Gamerscore Score(GameLibrary app) => Gamerscore.Read(app.Store, app.State, app.Profiles);

        var pc = Device("sender", Target.Windows);
        pc.SelectProfile(Pilot);
        foreach (var title in Title.All)
        {
            SeedProfile(title, pc.Profiles[title], title.Key);
            SeedScore(pc.Profiles[title], title == Title.Halo3 ? (byte)200 : (byte)5);
        }
        Check(Score(pc).Total == 205, "uninstalled titles with readable local scores count");
        var transfer = pc.Recovery.Export(pc.Profiles, Path.Combine(temp.Root, "mac.haloprofile"), default, true);
        Check(transfer.Header is { Format: 2, Scores.Total: 205 } && transfer.Header.Files.All(f => f.Game == Game.Halo3),
            "PC to Mac sends both scores and only supported game files");
        var desktop = Device("receiver", Target.MacArm64);
        desktop.SelectProfile(PlayerProfiles.Default);
        desktop.Recovery.Restore(transfer, true, Title.Halo3, false, default);
        desktop.RefreshProfiles();
        Check(Score(desktop).Total == 205 && !Directory.Exists(desktop.Store.SharedProfiles),
            "fresh Mac gets all points before installing a game");
        var restarted = Device("receiver", Target.MacArm64);
        Check(Score(restarted).Total == 205 && restarted.Profiles.Name == Pilot, "gamerscore survives restart");
        var again = restarted.Recovery.Export(restarted.Profiles, Path.Combine(temp.Root, "again.haloprofile"), default);
        Check(again.Header.Scores?.Total == 205 && again.Header.Games.Length == 1, "unsupported points survive re-export");
        restarted.Recovery.UndoLast(restarted.Profiles, default);
        restarted.RefreshProfiles();
        Check(restarted.Profiles.Name == PlayerProfiles.Default && Score(restarted).Total == null &&
            restarted.State.Score(Pilot).Total == null, "undo rolls back scores with the matching import");
        var linux = Device("linux", Target.Linux);
        linux.Recovery.Restore(again, true, null, false, default);
        linux.RefreshProfiles();
        Check(Score(linux).Total == 205 && !Directory.Exists(linux.Store.SharedProfiles),
            "Mac to Linux carries ODST score without creating ODST files");
        linux.SelectProfile(PlayerProfiles.Default);
        Check(Score(linux).Total == null, "Player 1 does not inherit another gamertag's points");
        linux.Store.Save(linux.State.WithScore(PlayerProfiles.Default, new(new() { [1] = 15 })));
        Check(Score(linux).Total == 15, "Player 1 keeps its own score");
        linux.SelectProfile(Pilot);
        Check(Score(linux).Total == 205, "the default profile's 15G stays separate");
        SeedProfile(Title.Odst, linux.Profiles.Odst, "local ODST");
        SeedScore(linux.Profiles.Odst, 5);
        Check(Score(linux).Total == 205, "local ODST does not double-count the synced unlock");
        var additional = new Gamerscore(new() { [1] = 10 }, new() { [2] = 5 });
        Check(Score(linux).Merge(additional).Merge(additional).Total == 215, "independent progress combines by title and ID");
        pc.Store.Change(Title.Odst, old => old with { Install = new Installation(Path.Combine(temp.Root, "linked"), "v1", false,
            LinkedPaths: pc.Profiles.Odst.Paths) });
        pc.Remove(Title.Odst);
        File.Delete(Path.Combine(pc.Profiles.Odst.Paths.Data, "default.pe"));
        Check(Score(Device("sender", Target.Windows)).Total == 205, "unlink preserves points when the game table disappears");

        ProfileBackup Rewrite(string name, BackupHeader header)
        {
            string path = Path.Combine(temp.Root, name + ".haloprofile");
            File.Copy(transfer.Path, path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                zip.GetEntry("profile.json")!.Delete();
                using var json = zip.CreateEntry("profile.json").Open();
                JsonSerializer.Serialize(json, header);
            }
            return ProfileArchive.Read(path, true);
        }
        var old = Rewrite("legacy", transfer.Header with { Format = 1, Scores = null });
        linux.Recovery.Restore(old, true, null, false, default);
        linux.RefreshProfiles();
        Check(Score(linux).Total == 205, "legacy backup remains readable and cannot erase account points");
        Fails<InvalidDataException>(() => Rewrite("invalid", transfer.Header with { Scores = new(new() { [1] = -1 }) }),
            "invalid points rejected");
        Fails<InvalidDataException>(() => Rewrite("unknown", transfer.Header with { Scores = new(null, new() { [256] = 10 }) }),
            "invalid achievement ID rejected");
        Fails<InvalidDataException>(() => linux.Recovery.ImportGamerscore(transfer with { Stamp = "changed" }, default),
            "changed preview rejected");
        Fails<OperationCanceledException>(() => linux.Recovery.ImportGamerscore(transfer, new CancellationToken(true)),
            "cancelled score refresh");
        Check(Score(linux).Total == 205 && fake.Called.Count == 0, "failed transfers preserve the account and launch no games");
    }
}
