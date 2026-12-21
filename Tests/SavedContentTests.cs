using System.Buffers.Binary;
using System.Globalization;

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
}
