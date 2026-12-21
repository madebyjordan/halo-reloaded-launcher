using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json.Nodes;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    // A package of saved content as the game keeps it: a folder, and a header that names its owner beside it.
    private static string Package(Title title, GameProfile player, string name, params (string File, byte[] Data)[] files)
    {
        string folder = Path.Combine(ProfileFiles.ContentRoot(title, player), "00000001", name);
        Directory.CreateDirectory(folder);
        foreach (var (file, data) in files) File.WriteAllBytes(Path.Combine(folder, file), data);
        byte[] header = new byte[336];
        "H3CH"u8.CopyTo(header);
        void Put(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(at), value);
        Put(4, 1);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(12), ulong.Parse(player.Xuid, NumberStyles.HexNumber));
        Put(20, uint.Parse(title.TitleId, NumberStyles.HexNumber));
        Put(24, 1);
        Put(8, ProfileFiles.Fnv(header.AsSpan(12)));
        File.WriteAllBytes(folder + ".header", header);
        return folder;
    }

    private static void RemovePackage(string folder)
    {
        Directory.Delete(folder, true);
        File.Delete(folder + ".header");
    }

    // The game deletes a mission's save when the mission is finished or restarted.
    private static async Task FinishedMission()
    {
        foreach (var title in Title.All)
        {
            using var temp = new Temporary();
            var fake = new Fixtures();
            var app = new GameLibrary(new LibraryStore(temp.Root), fake, fake);
            await app.Run(new(title, Operation.Install, Fixtures.Disc(temp.Folder("disc"), title)), _ => { }, default);
            app.SelectProfile(Pilot);
            var player = app.Profiles[title];
            SeedProfile(title, player, "progress");
            File.Delete(ProfileFiles.Target(title, player, "profile/save.dat"));
            Directory.Delete(Path.Combine(ProfileFiles.ContentRoot(title, player), "00000001"), true);
            string mission = "";
            void Save() => mission = Package(title, player, "personal", ("gamestate.hdr", [1]), ("mmiof.bmf", [1, 2]),
                ("gamestate_2p.hdr", [3]), ("mmiof_2p.bmf", [3, 4]));
            GameHealth Health() => app.Recovery.Inspect(app.Profiles)[title];

            fake.Playing = Save;
            await app.Play(title);
            Check(app.Recovery.Warning == null && app.State.Last(title, Pilot)!.HadProgress, "a mission save is recorded");
            fake.Playing = () => RemovePackage(mission);
            await app.Play(title);
            Check(app.Recovery.Warning == null, "finishing it gives no warning: " + app.Recovery.Warning);
            fake.Playing = null;
            await app.Play(title);

            // What the game never deletes by itself is still missed, with or without a mission save.
            Save();
            string map = Package(title, player, "usermap0", ("variant.slayer", [1]));
            await app.Play(title);
            RemovePackage(mission);
            Check(!Health().Attention, "other saved content is still there");
            RemovePackage(map);
            Check(Health().Status == ProfileStatus.Missing, "other saved content is missed");
            await Throws<ProfileAttentionException>(() => app.Play(title), "before playing");
            Package(title, player, "usermap0", ("variant.slayer", [1]));
            foreach (string name in new[] { "profile/profile_settings.bin", "profile/achievements.bin" })
            {
                string file = ProfileFiles.Target(title, player, name);
                var data = File.ReadAllBytes(file);
                File.Delete(file);
                Check(Health().Status == ProfileStatus.Missing, name + " is missed");
                File.WriteAllBytes(file, data);
            }
            Check(!Health().Attention, "all back");
        }
    }

    // As launcher 1.5.4 wrote it after a game that left a mission's save, with only the folders and times changed.
    private const string ReleasedNote = """
        {
          "Game": 0, "Name": "Night Owl", "Id": "E0007ECA879D104F", "Profiles": "", "Data": "",
          "Played": "2026-12-21T16:03:29.194752+00:00", "HadProgress": true, "HadIdentity": true, "Alternatives": null,
          "Settings": false, "Achievements": true, "Saves": true
        }
        """;

    // A player updates from launcher 1.5.4 with a mission's save, and may go back to it.
    private static async Task ReleasedNotes()
    {
        foreach (var title in Title.All)
            foreach (bool finished in new[] { false, true })
            {
                using var temp = new Temporary();
                var fake = new Fixtures();
                var app = new GameLibrary(new LibraryStore(temp.Root), fake, fake);
                await app.Run(new(title, Operation.Install, Fixtures.Disc(temp.Folder("disc"), title)), _ => { }, default);
                app.SelectProfile(Pilot);
                var player = app.Profiles[title];
                SeedProfile(title, player, "progress");
                File.Delete(ProfileFiles.Target(title, player, "profile/save.dat"));
                Directory.Delete(Path.Combine(ProfileFiles.ContentRoot(title, player), "00000001"), true);
                string mission = Package(title, player, "personal", ("gamestate.hdr", [1]), ("mmiof.bmf", [1, 2]));
                app.Store.Save(app.State);

                var library = JsonNode.Parse(File.ReadAllText(app.Store.LibraryFile))!;
                var note = JsonNode.Parse(ReleasedNote)!;
                (note["Game"], note["Profiles"], note["Data"]) = ((int)title.Id, player.Paths.Profiles, player.Paths.Data);
                library["Players"] = new JsonArray(note);
                File.WriteAllText(app.Store.LibraryFile, library.ToJsonString());
                if (finished) RemovePackage(mission);
                app = new GameLibrary(new LibraryStore(temp.Root), fake, fake);
                Check(app.State.Last(title, Pilot) is { HadProgress: true, Achievements: true } &&
                    !app.Recovery.Inspect(app.Profiles)[title].Attention, "nothing is missed after updating");
                await app.Play(title);
                Check(app.Recovery.Warning == null, "and the game starts");

                // The older launcher blocks Play when a note it knows is no longer true. It knows nothing of this one.
                Package(title, player, "usermap0", ("variant.slayer", [1]));
                await app.Play(title);
                var written = JsonNode.Parse(File.ReadAllText(app.Store.LibraryFile))!["Players"]!.AsArray()
                    .Single(p => (int)p!["Game"]! == (int)title.Id)!.AsObject();
                Check(app.State.Last(title, Pilot)!.Saves && written.Select(p => p.Key).Except(note.AsObject().Select(p => p.Key))
                    .SequenceEqual(["KeptSaves"]) && !written.ContainsKey("Saves"), "nor after going back");
            }
    }

    private static void ForgeMaps()
    {
        using var temp = new Temporary();
        var app = SeedBoth(temp, new Fixtures());
        var player = app.Profiles.Halo3;
        // As large as the game's own, and nothing in it compresses.
        static byte[] Map(int seed)
        {
            var data = new byte[0xe1f0];
            new Random(seed).NextBytes(data);
            return data;
        }
        string folder = Package(Title.Halo3, player, "usermap0"), file = Path.Combine(folder, "sandbox.map");
        string before = ProfileCopy.Inspect(Title.Halo3, player, "", null, false).Signature;
        var old = app.Recovery.Backup(app.Profiles, BackupReason.Manual)!;
        File.WriteAllBytes(file, Map(1));
        Check(ProfileCopy.Inspect(Title.Halo3, player, "", null, false).Signature == before,
            "a choice between copies remembered by an earlier version still counts");
        // The game's maps, wherever somebody may have put them.
        string content = ProfileFiles.ContentRoot(Title.Halo3, player);
        foreach (string map in new[] { "00000001/usermap0/guardian.map", "00000001/usermap0/maps/sandbox.map", "00000001/sandbox.map",
            "00000002/pack/sandbox.map", "00000002/pack/ghosttown.map" }) Fixtures.Write(content, map, "the game's");
        Fixtures.Write(player.Paths.Data, "maps/sandbox.map", "the game's");
        var backup = app.Recovery.Backup(app.Profiles, BackupReason.Manual)!;
        var added = backup.Header.Files.Select(f => f.Name).Except(old.Header.Files.Select(f => f.Name)).ToArray();
        Check(added is ["content/00000001/usermap0/sandbox.map"], "only the player's own map is added: " + string.Join(", ", added));

        File.Delete(file);
        app.Recovery.Restore(backup, false, Title.Halo3, false, default);
        Check(File.ReadAllBytes(file).SequenceEqual(Map(1)), "a map comes back from a backup");
        File.WriteAllBytes(file, Map(2));
        string newer = Path.Combine(Package(Title.Halo3, player, "usermap1", ("sandbox.map", Map(3))), "sandbox.map");
        app.Recovery.Restore(old, false, Title.Halo3, false, default);
        Check(File.ReadAllBytes(file).SequenceEqual(Map(2)) && File.ReadAllBytes(newer).SequenceEqual(Map(3)),
            "a backup from before maps were included leaves the ones here alone");
        var export = app.Recovery.Export(app.Profiles, Path.Combine(temp.Root, "export.haloprofile"), default, true);
        using var second = new Temporary();
        var other = new GameLibrary(new LibraryStore(second.Root), new Fixtures(), new Fixtures());
        other.Recovery.Restore(export, true, Title.Halo3, false, default);
        other.RefreshProfiles();
        string Imported(string package) => Path.Combine(ProfileFiles.ContentRoot(Title.Halo3, other.Profiles.Halo3), "00000001", package, "sandbox.map");
        Check(File.ReadAllBytes(Imported("usermap0")).SequenceEqual(Map(2)) && File.ReadAllBytes(Imported("usermap1")).SequenceEqual(Map(3)),
            "maps move with an exported profile");

        // The game lists 151 saved items.
        long small = new FileInfo(old.Path).Length;
        for (int i = 0; i < 151; i++) Package(Title.Halo3, player, "usermap" + i, ("sandbox.map", Map(i)));
        var full = app.Recovery.Backup(app.Profiles, BackupReason.Manual)!;
        Check(full.Header.Files.Count(f => ProfileFiles.ForgeMap(f.Name)) == 151 && new FileInfo(full.Path).Length - small < 9_000_000,
            "every map the game can list adds less than 9 MB: " + (new FileInfo(full.Path).Length - small));
    }
}
