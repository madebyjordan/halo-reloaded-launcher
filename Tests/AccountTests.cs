using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private const string PilotXuid = "0009000000001234", OtherXuid = "0009000000005678";
    private static readonly string PilotToken = AccountSignIn.NewToken();
    // Where the game keeps what is always combined, and two bytes of what is not.
    private static readonly int[] EarnedAt = [40, 103, 120, 124, 155, 156, 160, 163];
    private const int LookAt = 32, ColorAt = 184;

    // A made-up settings file: one unrelated record, then the campaign record.
    private static byte[] Settings(byte look = 0, int version = 15, int size = 0x130, params (int At, byte Flags)[] earned)
    {
        byte[] data = new byte[24 + 16 + 12 + size];
        "H3PS"u8.CopyTo(data);
        void Put(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
        Put(4, 1); Put(8, 2); Put(12, (uint)data.Length - 24);
        Put(24, 0x10040012); Put(28, 1); Put(32, 4); Put(36, 2);
        Put(40, 0x63e83fff); Put(44, 6); Put(48, (uint)size); Put(52, (uint)version);
        data[52 + LookAt] = look;
        data[52 + ColorAt] = look;
        foreach (var (at, flags) in earned) data[52 + at] = flags;
        Put(16, ProfileFiles.Fnv(data.AsSpan(24)));
        return data;
    }

    private sealed class YearAhead : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddYears(1);
    }

    // One made-up machine: its own library, folders and launcher.
    private sealed class Computer(Temporary temp, HttpMessageHandler server, string name, Target platform = Target.Windows, bool ahead = false,
        bool checkpoints = false)
    {
        public Fixtures Fixtures = new();
        public GameLibrary App = null!;
        public GameProfile Player => App.Profiles.Halo3;
        public string SettingsFile => ProfileFiles.Target(Title.Halo3, Player, SettingsItem.FileName);
        public string Home => Path.Combine(temp.Root, name);

        public Computer Open()
        {
            SyncItem settings = new SettingsItem(ahead ? new YearAhead() : null);
            App = new(new LibraryStore(temp.Folder(name), platform: platform), Fixtures, Fixtures,
                new AccountServer(server) { Poll = TimeSpan.FromMilliseconds(10) })
                { SyncItems = checkpoints ? [settings, new CheckpointItem()] : [settings] };
            return this;
        }

        // As the game leaves it, some seconds ago.
        public void Played(byte[] settings, int ago = 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllBytes(SettingsFile, settings);
            File.SetLastWriteTimeUtc(SettingsFile, DateTime.UtcNow.AddYears(ahead ? 1 : 0).AddSeconds(-ago));
        }
        public void Played(byte look, int ago, params (int, byte)[] earned) => Played(Settings(look, earned: earned), ago);
        public bool Sync() => App.Sync(CancellationToken.None).GetAwaiter().GetResult();
        public byte Look => File.ReadAllBytes(SettingsFile)[52 + LookAt];
        public byte Earned(int at) => File.ReadAllBytes(SettingsFile)[52 + at];
        public bool Offline { set => App.Store.Save(App.State with { Offline = value }); }
    }

    // The first machine already plays online, the way it does today. The second has only the launcher.
    private static (StandIn Server, StandIn.Player Player, Computer A, Computer B) Pair(Temporary temp, bool ahead = false,
        bool checkpoints = false, bool link = true, Action<Computer>? before = null, Target other = Target.MacArm64)
    {
        var server = new StandIn();
        var player = server.Register(PilotXuid, Pilot, PilotToken);
        var a = new Computer(temp, server, "A", ahead: ahead, checkpoints: checkpoints).Open();
        var b = new Computer(temp, server, "B", other, checkpoints: checkpoints).Open();
        a.App.SelectProfile(Pilot);
        SignedIn(a.App, PilotXuid, Pilot, PilotToken);
        a.Played(1, 1000, (40, 1));
        before?.Invoke(b);
        if (link) LinkDevices(a, b);
        return (server, player, a, b);
    }

    private static void SignedIn(GameLibrary app, string xuid, string name, string token) =>
        Fixtures.Write(app.Profiles.Halo3.Paths.Data, AccountSignIn.FileName(name),
            $"{{\"xuid\":\"{xuid}\",\"gamertag\":\"{name}\",\"token\":\"{token}\",\"server\":\"{AccountSignIn.Server}\"}}\n");

    private static void LinkDevices(Computer a, Computer b)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var signIn = a.App.SignIn!;
        var code = a.App.GetCode(signIn, limit.Token).GetAwaiter().GetResult();
        LinkNumber? shown = null;
        var join = b.App.Join(code.Code, link => shown = link, limit.Token);
        var account = a.App.AwaitRequest(signIn, limit.Token).GetAwaiter().GetResult();
        Check(SpinWait.SpinUntil(() => shown != null || join.IsCompleted, 10_000), "the new machine answers");
        if (shown == null) join.GetAwaiter().GetResult();
        Check(shown?.Number == account.Request!.Number && shown.Name == account.Name, "both machines show the same number and account");
        a.App.Approve(signIn, account, limit.Token).GetAwaiter().GetResult();
        var (joined, secret) = join.GetAwaiter().GetResult();
        b.App.Add(joined, secret, limit.Token).GetAwaiter().GetResult();
    }

    private static async Task AccountTests()
    {
        SignInFile();
        await DashboardProfiles();
        SettingsRecord();
        LinkingFirstTime();
        LinkedGamerscore();
        SyncEitherWay();
        SyncInterrupted();
        SyncBackups();
        await SyncLeavesAlone();
        await LinkingRefused();
        await LinkingTrouble();
        CheckpointSync();
    }

    private static async Task DashboardProfiles()
    {
        using var temp = new Temporary();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = limit.Token;
        var server = new StandIn();
        var pc = new Computer(temp, server, "desktop").Open();
        var mac = new Computer(temp, server, "laptop", Target.MacArm64).Open();
        const string create = "POST /xlive/v1/accounts";
        pc.Offline = true;
        await Throws<InvalidOperationException>(() => pc.App.UseOnlineProfile(Pilot, token), "offline never registers");
        pc.Offline = false;
        await Throws<InvalidDataException>(() => pc.App.UseOnlineProfile("Player 1", token), "never register the placeholder");
        Check(server.Count(create) == 0, "no registration calls so far");
        await pc.App.UseOnlineProfile(Pilot, token);
        var original = pc.App.SignIn!;
        Check(original.Name == Pilot && server.Players.Single().Xuid == original.Xuid &&
            pc.App.Profiles.Odst.Name == Pilot && pc.App.Profiles.Halo3.Name == Pilot, "one profile before either game is installed");
        string path = AccountSignIn.FileName(Pilot);
        string shared = Path.Combine(pc.App.Store.SharedAccounts, path);
        string own = Path.Combine(pc.Player.Paths.Data, path);
        Check(File.ReadAllText(own) == File.ReadAllText(shared), "either game can start first");
        pc.Open();
        await pc.App.UseOnlineProfile(Pilot.ToLowerInvariant(), token);
        Check(pc.App.SignIn == original && server.Count(create) == 1, "reopening uses the saved sign-in");

        mac.App.SelectProfile("Second Player");
        await Throws<AccountException>(() => mac.App.UseOnlineProfile(Pilot, token), "a taken name asks for recovery");
        Check(mac.App.Profiles.Name == "Second Player" && mac.App.SignIn == null &&
              !mac.App.Profiles.Names.Contains(Pilot), "the second player is unchanged before approval");
        LinkDevices(pc, mac);
        Check(mac.App.SignIn!.Xuid == original.Xuid && mac.App.SignIn.Token != original.Token &&
              mac.App.Profiles.Names.Contains("Second Player"), "recovery signs in the right player with a separate key");

        string odst = Path.Combine(pc.App.Profiles.Odst.Paths.Profiles, path);
        Directory.CreateDirectory(Path.GetDirectoryName(odst)!);
        File.Move(own, odst);
        File.Delete(shared);
        var other = new Computer(temp, server, "odst").Open();
        string otherOdst = Path.Combine(other.App.Profiles.Odst.Paths.Profiles, path);
        Directory.CreateDirectory(Path.GetDirectoryName(otherOdst)!);
        File.Copy(odst, otherOdst);
        other.App.SelectProfile(Pilot);
        await other.App.ShareForPlay(Title.Halo3, token);
        Check(other.App.SignIn == original && File.Exists(Path.Combine(other.App.Store.SharedAccounts, path)),
            "an ODST-only sign-in reaches Halo 3 before play");
        Check(other.App.State.Accounts.Count == 0, "sharing an existing key does not opt in to uploads");
        var third = new Computer(temp, server, "halo3").Open();
        third.App.SelectProfile(Pilot);
        SignedIn(third.App, original.Xuid, Pilot, original.Token);
        await third.App.ShareForPlay(Title.Odst, token);
        Check(File.Exists(Path.Combine(third.App.Store.SharedAccounts, path)), "a Halo 3-only sign-in reaches ODST");
        string conflicting = Path.Combine(third.App.Profiles.Odst.Paths.Profiles, path);
        Directory.CreateDirectory(Path.GetDirectoryName(conflicting)!);
        File.WriteAllText(conflicting, File.ReadAllText(odst).Replace(original.Xuid, OtherXuid));
        await Throws<InvalidDataException>(() => third.App.ShareForPlay(Title.Odst, token), "different players must not be combined");
        Check(File.ReadAllText(conflicting).Contains(OtherXuid) && third.App.SignIn == original, "both copies are intact");
        string stale = AccountSignIn.NewToken();
        SignedIn(pc.App, original.Xuid, Pilot, stale);
        await pc.App.UseOnlineProfile(Pilot, token);
        Check(pc.App.SignIn == original && File.ReadAllText(shared) == File.ReadAllText(odst),
            "a working key repairs a stale copy of the same account");
        File.Delete(odst);
        File.Delete(shared);
        SignedIn(pc.App, original.Xuid, Pilot, stale);
        await Throws<AccountException>(() => pc.App.UseOnlineProfile(Pilot, token), "rejected keys require recovery");
        File.Delete(own);
        await Throws<AccountException>(() => pc.App.UseOnlineProfile(Pilot, token), "known profile with missing key");
        Check(server.Count(create) == 2 && server.Players.Count == 1, "no new account was silently created");
    }

    private static void SignInFile()
    {
        Check(AccountSignIn.FileName("Night Owl") == "live_account.night-owl.0B8683CDCBC55550.json" &&
            AccountSignIn.FileName("AB 1") == "live_account.ab-1.88EF89B97C3A7EA6.json", "sign-in files are named as the game names them");
        string token = AccountSignIn.NewToken();
        Check(token.Length == 48 && token != AccountSignIn.NewToken() && AccountSignIn.Hash("abc") ==
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", "a new sign-in and its hash");
        using var temp = new Temporary();
        var app = new GameLibrary(new LibraryStore(temp.Root), new Fixtures(), new Fixtures());
        Check(app.Accounts == null, "an isolated library never reaches the real server");
        app.SelectProfile(Pilot);
        var player = app.Profiles.Halo3;
        var mine = new AccountSignIn(PilotXuid, Pilot, token);
        Check(!$"{mine}".Contains(token) && mine.ToString() == "Sign-in", "a sign-in never prints itself");
        mine.Save(app.Store, player);
        string expected = $"{{\"xuid\":\"{PilotXuid}\",\"gamertag\":\"{Pilot}\",\"token\":\"{token}\",\"server\":\"https://34-68-131-83.sslip.io\"}}\n";
        string own = Path.Combine(player.Paths.Data, AccountSignIn.FileName(Pilot));
        string shared = Path.Combine(app.Store.SharedAccounts, AccountSignIn.FileName(Pilot));
        Check(File.ReadAllText(own) == expected && File.ReadAllText(shared) == expected, "written as the game writes it, in both folders");
        Check(app.Store.SharedAccounts.StartsWith(temp.Root), "tests keep the shared folder inside their own");
        Check(app.SignIn == mine, "read back");
        File.Delete(own);
        Check(app.SignIn == mine, "a sign-in shared by the other game counts");
        var other = new AccountSignIn(OtherXuid, Pilot, AccountSignIn.NewToken());
        Fails<IOException>(() => other.Save(app.Store, player), "another account's shared sign-in is not replaced");
        Check(File.ReadAllText(shared) == expected && !File.Exists(own), "nothing is written when one place refuses");
        File.Delete(shared);
        string legacy = Path.Combine(player.Paths.Data, "live_account.json");
        File.WriteAllText(legacy, expected);
        Check(app.SignIn == mine, "the older single file still counts for its own gamertag");
        Fails<IOException>(() => other.Save(app.Store, player), "nor is a profile that uses the older file taken over");
        File.Delete(legacy);
        File.WriteAllText(own, "cut sho");
        Fails<IOException>(() => mine.Save(app.Store, player), "an unreadable sign-in is kept");
        File.WriteAllText(own, "");
        mine.Save(app.Store, player);
        (mine with { Token = AccountSignIn.NewToken() }).Save(app.Store, player);
        Check(app.SignIn!.Xuid == PilotXuid && app.SignIn.Token != token, "the same account can be linked again");
        File.WriteAllText(own, expected.Replace("34-68", "35-68"));
        File.Delete(shared);
        Check(app.SignIn == null, "a sign-in for another server is not used");
    }

    private static void SettingsRecord()
    {
        var item = new SettingsItem();
        SyncFiles Of(byte[] data) => new() { [SettingsItem.FileName] = data };
        var later = Settings(7, earned: EarnedAt.Select(at => (at, (byte)1)).ToArray());
        var earlier = Settings(3, earned: EarnedAt.Select(at => (at, (byte)2)).ToArray());
        var both = item.Combine(Of(later), Of(earlier))![SettingsItem.FileName];
        Check(ProfileFiles.SettingsValid(both) && EarnedAt.All(at => both[52 + at] == 3), "finished missions and skulls are combined");
        Check(both[52 + LookAt] == 7 && both[52 + ColorAt] == 7, "everything else comes from the later play");
        var expected = later.ToArray();
        foreach (int at in EarnedAt) expected[52 + at] = 3;
        Check(both.AsSpan(24).SequenceEqual(expected.AsSpan(24)) && later[52 + 40] == 1, "no other byte changes");
        foreach (var unknown in new[] { Settings(version: 16), Settings(size: 0x134), NativeSettings(), [1, 2, 3] })
            Check(SettingsItem.Block(unknown) < 0 && item.Combine(Of(later), Of(unknown)) == null &&
                item.Combine(Of(unknown), Of(later)) == null, "an unknown settings version is never combined");
        // The most the format holds: 64 records of 1,000 bytes that do not compress.
        byte[] most = new byte[24 + 64 * 1012];
        RandomNumberGenerator.Fill(most);
        Check(Of(most).Zip().Length <= 65536, "the largest possible settings file fits the server's limit");
        Check(Of(later).Zip().Length < 1024, "an ordinary one is under 1 KB");
        Check(SyncFiles.Unzip(Of(later).Zip()).Hash == Of(later).Hash && SyncFiles.Unzip([]).Count == 0, "packed and unpacked unchanged");
        Fails<InvalidDataException>(() => SyncFiles.Unzip(new SyncFiles { ["content/00000001/../x/y"] = [1] }.Zip()),
            "a file outside the profile is refused");
        Fails<InvalidDataException>(() => SyncFiles.Unzip([1, 2, 3]), "a damaged download is refused");
    }

    // A native achievement record and matching local points table. No game process or service record.
    private static void FourAchievements(Computer machine)
    {
        var player = machine.Player;
        string file = ProfileFiles.Target(Title.Halo3, player, "profile/achievements.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var data = new byte[24 + 4 * 16];
        "H3AC"u8.CopyTo(data);
        data[4] = 1; data[8] = 4; data[12] = 64;
        var table = new byte[14 + 4 * 36];
        "XACH"u8.CopyTo(table);
        table[13] = 4;
        for (int i = 0; i < 4; i++)
        {
            data[24 + 16 * i] = table[15 + 36 * i] = (byte)(i + 6);
            data[30 + 16 * i] = 2;
            table[27 + 36 * i] = (byte)(i == 0 ? 10 : 20);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), ProfileFiles.Fnv(data.AsSpan(24)));
        File.WriteAllBytes(file, data);
        File.WriteAllBytes(Path.Combine(player.Paths.Data, "default.pe"), table);
    }

    private static void LinkedGamerscore()
    {
        using var temp = new Temporary();
        var server = new StandIn();
        var account = server.Register(PilotXuid, Pilot, PilotToken);
        var mac = new Computer(temp, server, "Mac", Target.MacArm64).Open();
        var pc = new Computer(temp, server, "Windows").Open();
        mac.App.SelectProfile(Pilot);
        SignedIn(mac.App, PilotXuid, Pilot, PilotToken);
        mac.Played(3, 200, (40, 1));
        FourAchievements(mac);
        LinkDevices(mac, pc);
        Gamerscore Score(Computer machine) => machine.App.State.Score(Pilot);
        Check(Score(pc) is { Halo3.Count: 4, Total: 70 } && pc.Look == 3 && pc.Earned(40) == 1,
            "a new Windows profile gets the Mac's 70G at link, before installing or starting Halo 3");
        Check(!File.Exists(ProfileFiles.Target(Title.Halo3, pc.Player, "profile/achievements.bin")) &&
            PlayerRecord.Read(Title.Halo3, pc.Player).Earned == null &&
            PlayerRecord.Read(Title.Halo3, pc.Player, display: Score(pc)).Earned == 4,
            "displaying achievements never creates native unlocks");
        Check(Score(pc.Open()).Total == 70 && !pc.Sync(), "reopening keeps the score without another transfer");
        long age = account.Saves["settings"].Changed;
        var odst = pc.App.Profiles.Odst;
        Directory.CreateDirectory(odst.Paths.Data);
        EarnAchievement(Title.Odst, odst.Paths, odst.Xuid);
        Check(pc.Sync() && mac.Sync() && Score(mac) is { Total: 90, Odst.Count: 1 } &&
            !Directory.Exists(mac.App.Store.SharedProfiles), "ODST points reach Mac without ODST files");
        Check(account.Saves["settings"].Changed == age && !pc.Sync() && !mac.Sync(),
            "a score change alone does not change the controls timestamp or bounce between devices");
        pc.App.Store.Save(pc.App.State.WithScore(Pilot, Score(pc).Import(new(null, new() { [3] = 5 }))));
        pc.Sync();
        mac.Played(9, 500);
        mac.Sync();
        Check(mac.Look == 9 && Score(mac).Total == 95 && pc.Sync() && pc.Look == 9,
            "a score-only update cannot roll back a settings change, even when the clocks disagree");
        using var upgrade = new Temporary();
        var (old, owner, source, destination) = Pair(upgrade);
        long before = old.Version(owner);
        FourAchievements(source);
        source.Sync();
        Check(old.Version(owner) > before && destination.Sync() && Score(destination).Total == 70,
            "an existing settings-only link fills in the score without relinking or changing settings");
        destination.App.Store.Save(destination.App.State.WithScore(Pilot, Gamerscore.Empty));
        Check(destination.Sync() && Score(destination).Total == 70, "a lost score cache is restored");
        var invalid = new SyncFiles().Zip(new Gamerscore(new() { [3] = 1001 }));
        Fails<InvalidDataException>(() => SyncFiles.Unzip(invalid, true, out _), "invalid points stay out of the library");
        Fails<InvalidDataException>(() => SyncFiles.Unzip(invalid), "score metadata cannot be unpacked as a game file");
        using var empty = new Temporary();
        var (_, _, only, receiver) = Pair(empty, link: false);
        File.Delete(only.SettingsFile);
        FourAchievements(only);
        LinkDevices(only, receiver);
        Check(Score(receiver).Total == 70 && !File.Exists(receiver.SettingsFile), "score sync needs no campaign file");
    }

    private static void LinkingFirstTime()
    {
        using var temp = new Temporary();
        var (_, player, a, b) = Pair(temp);
        Check(b.App.Profiles.Name == Pilot && b.Player.Xuid == PlayerProfiles.LocalId(Pilot) && b.Look == 1 && b.Earned(40) == 1,
            "the new machine has the profile and its progress");
        Check(b.App.SignIn is { Xuid: PilotXuid, Name: Pilot } mine && mine.Token != PilotToken &&
            player.Devices.Single().TokenHash == AccountSignIn.Hash(mine.Token) && a.App.SignIn!.Token == PilotToken,
            "each machine has its own sign-in, and the first one's never changes");
        Check(player.Platform == "windows" && player.Devices.Single().Platform == "mac", "both machines say what they are");
        Check(!b.App.Recovery.Inspect(b.App.Profiles).Halo3.Attention && b.App.State.Last(Title.Halo3, Pilot) is { Settings: true, HadIdentity: true },
            "the linked profile is healthy and remembered");
        Check(File.ReadAllText(ProfileFiles.Target(Title.Halo3, b.Player, "catalog")) == $"H3PROFILES 1\n{PilotId} {Pilot}\n", "the game lists it");
        b.Played(2, 0, (40, 1));
        b.Sync();
        a.Sync();
        foreach (var machine in new[] { a, b })
            foreach (string file in Directory.EnumerateFiles(machine.Home, "*", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).StartsWith("live_account.")))
                Check(!File.ReadAllText(file).Contains(PilotToken) && !File.ReadAllText(file).Contains(b.App.SignIn!.Token),
                    "sign-ins stay out of the library, backups and records");
        var exported = a.App.Recovery.Export(a.App.Profiles, Path.Combine(temp.Root, "export.haloprofile"), default);
        Check(exported.Header.Files.All(f => !f.Name.Contains("account")), "nor in an exported profile");

        // An old copy under the same name: backed up, its missions added, the rest from the account.
        using var second = new Temporary();
        var (_, _, c, d) = Pair(second, before: mac =>
        {
            mac.App.SelectProfile("jmac");
            mac.Played(9, 0, (41, 1));
            mac.App.SelectProfile(Pilot);
            mac.Played(5, 0, (42, 4), (156, 8));
        });
        Check(d.Look == 1 && d.Earned(40) == 1 && d.Earned(42) == 4 && d.Earned(156) == 8, "the account wins and earned progress is added");
        Check(d.App.Recovery.List(Pilot).Any(x => x.Header.Reason == BackupReason.BeforeLink) && d.App.Recovery.HasUndo, "the old copy is backed up");
        Check(c.Sync() && c.Earned(42) == 4 && c.Look == 1 && !d.Sync(), "the added missions reach the first machine");
        d.App.SelectProfile("jmac");
        Check(d.Look == 9 && d.Earned(41) == 1 && d.Earned(40) == 0 && d.App.SignIn == null, "other profiles are not touched");

        // Different capitals: the account's spelling is the one the local ID is made from.
        using var third = new Temporary();
        var (_, _, _, f) = Pair(third, before: mac =>
        {
            mac.App.SelectProfile("NIGHT owl");
            Fixtures.Write(mac.Player.Paths.Profiles, "catalog.txt", $"H3PROFILES 1\n{mac.Player.Xuid} NIGHT owl\n");
            mac.Played(5, 0, (42, 4));
        });
        Check(f.App.Profiles.Name == Pilot && f.Player.Xuid == PilotId && f.Look == 1 && f.Earned(42) == 4,
            "a profile spelled differently takes the account's exact spelling and keeps its missions");
        f.Open();
        Check(f.App.Profiles.Name == Pilot && f.Player.Xuid == PilotId && !f.App.Recovery.Inspect(f.App.Profiles).Halo3.Attention,
            "and keeps it after a restart");

    }

    private static void SyncEitherWay()
    {
        using (var temp = new Temporary())
        {
            var (server, _, a, b) = Pair(temp);
            int calls = server.Calls.Count;
            Check(!a.Sync() && !b.Sync() && server.Calls.Count == calls + 2, "nothing changed: one small question each");
            a.Played(2, 0, (40, 1), (41, 1));
            Check(!a.Sync() && b.Sync() && b.Look == 2 && b.Earned(41) == 1, "play on one, open the other");
            Check(!b.App.Recovery.Inspect(b.App.Profiles).Attention, "and nothing looks wrong there");
            b.App.Recovery.AfterPlay(b.App.Profiles, Title.Halo3);
            Check(b.App.Recovery.Warning == null, "no warning about progress that changed");
            // A machine that lost its record of a mission does not take it from the others.
            b.Played(3, 0);
            Check(b.Sync() && b.Earned(41) == 1 && b.Look == 3 && a.Sync() && a.Look == 3 && a.Earned(41) == 1, "missions are combined even then");
        }
        // Both played offline, one with its clock a year ahead. Either may come back first.
        foreach (bool aFirst in new[] { true, false })
            foreach (bool aLater in new[] { true, false })
            {
                using var temp = new Temporary();
                var (server, _, a, b) = Pair(temp, ahead: true);
                a.Offline = b.Offline = true;
                a.Played(10, aLater ? 100 : 900, (40, 1), (41, 1));
                b.Played(20, aLater ? 900 : 100, (40, 1), (43, 2), (160, 1));
                int calls = server.Calls.Count;
                Check(!a.Sync() && !b.Sync() && server.Calls.Count == calls, "offline sends nothing");
                a.Offline = b.Offline = false;
                foreach (var machine in aFirst ? new[] { a, b, a } : [b, a, b]) machine.Sync();
                byte look = (byte)(aLater ? 10 : 20);
                Check(a.Look == look && b.Look == look, "the later play wins, whatever the clock says");
                Check(new[] { a, b }.All(m => m.Earned(41) == 1 && m.Earned(43) == 2 && m.Earned(160) == 1), "both machines' missions and skulls are kept");
                Check(!a.Sync() && !b.Sync() && File.ReadAllBytes(a.SettingsFile).AsSpan().SequenceEqual(File.ReadAllBytes(b.SettingsFile)),
                    "both end up with the same file");
            }
        // Undo is a choice made now, so it is the later play.
        using var last = new Temporary();
        var (_, _, first, other) = Pair(last, before: mac =>
        {
            mac.App.SelectProfile(Pilot);
            mac.Played(5, 0, (44, 1));
        });
        string original = other.App.Recovery.List(Pilot).Single(x => x.Header.Reason == BackupReason.BeforeLink).Path;
        for (byte look = 10; look < 17; look++)
        {
            first.Played(look, 0);
            first.Sync();
            Check(other.Sync() && other.Look == look, "an ordinary sync");
        }
        Check(File.Exists(original) && other.App.Recovery.List(Pilot).Count(x => x.Header.Automatic) == 5,
            "the backup from before linking outlasts the automatic ones");
        // An ordinary sync neither takes the place of the player's last recovery nor lets it overwrite newer progress.
        Check(other.App.Recovery.HasUndo, "undo is still there");
        Fails<IOException>(() => other.App.Recovery.UndoLast(other.App.Profiles, default), "but not over newer progress");
        string achievements = ProfileFiles.Target(Title.Halo3, other.Player, "profile/achievements.bin");
        Check(!File.Exists(achievements), "no achievements yet");
        first.App.Recovery.Backup(first.App.Profiles, BackupReason.Manual);
        var earlier = other.App.Recovery.Backup(other.App.Profiles, BackupReason.Manual)!;
        other.Played(20, 0);
        other.App.Recovery.Restore(earlier, false, Title.Halo3, false, default);
        string undo = File.ReadAllText(Path.Combine(other.App.Store.RecoveryFolder, "profile-undo.json"));
        first.Played(21, 0);
        first.Sync();
        other.Sync();
        Check(File.ReadAllText(Path.Combine(other.App.Store.RecoveryFolder, "profile-undo.json")) == undo, "a restore can still be undone");

        using var latest = new Temporary();
        (_, _, first, other) = Pair(latest, before: mac =>
        {
            mac.App.SelectProfile(Pilot);
            mac.Played(5, 0, (44, 1));
        });
        other.App.Recovery.UndoLast(other.App.Profiles, default);
        other.App.RefreshProfiles();
        Check(other.Look == 5 && other.Sync() is var _ && other.Look == 5 && first.Sync() && first.Look == 5 && first.Earned(44) == 1,
            "undoing the first link holds: it is the later play");
    }

    private static void SyncInterrupted()
    {
        foreach (string call in new[] { "GET /sync/v1", "GET /sync/v1/settings", "PUT /sync/v1/settings" })
            foreach (var fault in new[] { Fault.Lost, Fault.ReplyLost, Fault.Unavailable })
            {
                using var temp = new Temporary();
                var (server, _, a, b) = Pair(temp);
                a.Played(4, 500, (41, 1));
                a.Sync();
                b.Played(5, 100, (42, 1));
                var before = File.ReadAllBytes(b.SettingsFile);
                server.Trouble = c => c == call ? fault : Fault.None;
                Check(!b.Sync() && File.ReadAllBytes(b.SettingsFile).AsSpan().SequenceEqual(before), "a lost connection changes nothing here");
                server.Trouble = _ => Fault.None;
                b.Sync();
                a.Sync();
                Check(a.Look == 5 && b.Look == 5 && a.Earned(41) == 1 && a.Earned(42) == 1 && b.Earned(41) == 1, "and the next sync makes up for it");
            }

        using (var temp = new Temporary())
        {
            // The power goes after the files were replaced, but before the launcher noted it.
            var (server, player, a, b) = Pair(temp);
            string noted = File.ReadAllText(b.App.Store.LibraryFile);
            a.Played(4, 500, (41, 1));
            a.Sync();
            b.Sync();
            File.WriteAllText(b.App.Store.LibraryFile, noted);
            long version = server.Version(player);
            b.Open();
            Check(!b.Sync() && b.Look == 4 && server.Version(player) == version, "a finished replacement is recognised");

            // And in the middle of it.
            a.Played(6, 300, (43, 1));
            a.Sync();
            noted = File.ReadAllText(b.App.Store.LibraryFile);
            var played = File.GetLastWriteTimeUtc(b.SettingsFile);
            // Like a first link, so that its record is kept and can stand in for one that was cut short.
            b.App.Store.Save(b.App.State with { Accounts = new() { [Pilot] = new(PilotXuid) } });
            b.Sync();
            File.WriteAllText(b.App.Store.LibraryFile, noted);
            string cut = b.SettingsFile + "." + Directory.GetDirectories(b.App.Store.RecoveryFolder, "edit-*").Single()[^32..] + ".tmp";
            File.WriteAllText(cut, "half");
            File.Move(Path.Combine(b.App.Store.RecoveryFolder, "profile-undo.json"), Path.Combine(b.App.Store.RecoveryFolder, "profile-pending.json"));
            b.Open();
            int calls = server.Calls.Count;
            Check(b.App.Recovery.Interrupted && !b.Sync() && server.Calls.Count == calls, "no sync during an unfinished replacement");
            b.App.Recovery.RecoverInterrupted();
            Check(b.Look == 4 && File.GetLastWriteTimeUtc(b.SettingsFile) == played && !File.Exists(cut), "which is rolled back, dates and all");
            Check(b.Sync() && b.Look == 6 && b.Earned(43) == 1 && !a.Sync() && a.Look == 6, "then finished");
        }

        using (var temp = new Temporary())
        {
            // An older file that was rolled back is still the older one.
            var (_, _, a, b) = Pair(temp);
            string noted = File.ReadAllText(b.App.Store.LibraryFile);
            b.Played(5, 900, (42, 1));
            a.Played(6, 300, (41, 1));
            a.Sync();
            b.App.Store.Save(b.App.State with { Accounts = new() { [Pilot] = new(PilotXuid) } });
            b.Sync();
            File.WriteAllText(b.App.Store.LibraryFile, noted);
            File.Move(Path.Combine(b.App.Store.RecoveryFolder, "profile-undo.json"), Path.Combine(b.App.Store.RecoveryFolder, "profile-pending.json"));
            b.Open();
            b.App.Recovery.RecoverInterrupted();
            Check(b.Look == 5, "rolled back");
            b.Sync();
            a.Sync();
            Check(a.Look == 6 && b.Look == 6 && a.Earned(42) == 1, "the later play still wins");
        }

        using (var temp = new Temporary())
        {
            // Killed while getting ready: the next start clears what the sync made, and nothing else.
            var (_, _, _, b) = Pair(temp);
            var recovery = b.App.Recovery;
            string folder = b.App.Store.RecoveryFolder, data = b.Player.Paths.Data;
            var before = Directory.GetFileSystemEntries(b.Home, "*", SearchOption.AllDirectories).ToHashSet();
            new ProfileTransaction(b.App.Store, sync: true).Text(Title.Halo3, b.Player, "catalog", "never used");
            Fixtures.Write(recovery.Backups, "x.haloprofile.0.sync.tmp");
            Fixtures.Write(data, AccountSignIn.FileName(Pilot) + ".0.sync.tmp");
            Fixtures.Write(b.App.Store.SharedAccounts, AccountSignIn.FileName(Pilot) + ".0.sync.tmp");
            before.UnionWith([recovery.Backups, Path.Combine(recovery.Backups, "x.haloprofile.0.tmp")]);
            Fixtures.Write(recovery.Backups, "x.haloprofile.0.tmp");
            var others = new ProfileTransaction(b.App.Store);
            others.Text(Title.Halo3, b.Player, "catalog", "a repair's");
            string repair = Directory.GetDirectories(folder, "edit-*").Single(d => !before.Contains(d) && !File.Exists(Path.Combine(d, "sync.tmp")));
            b.Open();
            b.App.Recovery.ClearSync();
            Check(File.Exists(Path.Combine(repair, "0.scratch")), "another job's files are kept");
            Directory.Delete(repair, true);
            Check(before.SetEquals(Directory.GetFileSystemEntries(b.Home, "*", SearchOption.AllDirectories)), "a killed sync leaves nothing behind");
        }

        foreach (var fault in new[] { Fault.Odd, Fault.Broken })
        {
            using var temp = new Temporary();
            var (server, _, a, b) = Pair(temp);
            a.Played(4, 0);
            server.Trouble = _ => fault;
            Check(!a.Sync() && !a.Sync(), "an answer nobody expected goes no further");
            server.Trouble = _ => Fault.None;
            a.Sync();
            Check(b.Sync() && b.Look == 4, "nor does it stop the next sync");
        }

        using (var temp = new Temporary())
        {
            // Another machine's upload arrives between this one's question and its answer.
            var (server, _, a, b) = Pair(temp);
            a.Played(4, 500, (41, 1));
            b.Played(5, 100, (42, 1));
            bool raced = false;
            server.Trouble = c =>
            {
                if (c != "PUT /sync/v1/settings" || raced) return Fault.None;
                raced = true;
                a.Sync();
                return Fault.None;
            };
            b.Sync();
            a.Sync();
            Check(raced && a.Look == 5 && b.Look == 5 && a.Earned(41) == 1 && a.Earned(42) == 1 && b.Earned(41) == 1, "two at once lose nothing");
        }

        using (var temp = new Temporary())
        {
            // Too many transfers just now: left for the next sync, without asking again.
            var (server, _, a, b) = Pair(temp);
            a.Played(4, 0, (41, 1));
            server.Slow = "settings";
            int calls = server.Calls.Count;
            Check(!a.Sync() && server.Calls.Count == calls + 2 && a.Look == 4, "a busy account is not asked again");
            server.Slow = "";
            a.Sync();
            Check(b.Sync() && b.Look == 4, "and catches up at the next sync");
        }

        using (var temp = new Temporary())
        {
            var (server, _, a, b) = Pair(temp);
            a.Played(4, 0);
            server.Trouble = _ => Fault.Hang;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Check(!a.App.Sync(default, TimeSpan.FromMilliseconds(300)).GetAwaiter().GetResult() && clock.ElapsedMilliseconds is > 200 and < 3000,
                "a slow server is given up on");
            var slow = a.App.Sync(default);
            server.Trouble = _ => Fault.None;
            a.App.Sync(default).GetAwaiter().GetResult();
            Check(slow.IsCompleted && b.Sync() && b.Look == 4, "a new sync takes over from one that is stuck");
        }
    }

    // A file that can be read but not replaced.
    private static IDisposable Hold(string file)
    {
        if (OperatingSystem.IsWindows()) return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return new LockedFolder(Path.GetDirectoryName(file)!);
    }
    private sealed class LockedFolder : IDisposable
    {
        private readonly string folder;
        public LockedFolder(string folder) => Set(this.folder = folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        private static void Set(string folder, UnixFileMode mode)
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, mode);
        }
        public void Dispose() => Set(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void SyncBackups()
    {
        using var temp = new Temporary();
        var (_, _, a, b) = Pair(temp, other: Target.Windows);
        var recovery = b.App.Recovery;
        int Count(BackupReason reason) => recovery.List(Pilot).Count(x => x.Header.Reason == reason);
        SeedProfile(Title.Odst, b.App.Profiles.Odst, "odst");
        for (int i = 0; i < 3; i++) recovery.Backup(b.App.Profiles, BackupReason.GameRepair);
        byte look = 10;
        foreach (var kind in new[] { BackupReason.BeforeSync, BackupReason.BeforeLink })
        {
            if (kind == BackupReason.BeforeLink) b.App.Store.Save(b.App.State with { Accounts = new() { [Pilot] = new(PilotXuid) } });
            int before = Count(kind);
            byte old = b.Look;
            a.Played(++look, 0);
            a.Sync();
            using (Hold(b.SettingsFile))
                for (int i = 0; i < 4; i++) Check(!b.Sync() && b.Look == old && !recovery.Interrupted, "settings that cannot be replaced stay");
            // A read-only Unix directory is caught by CheckPath before preparing a backup.
            // A Windows sharing violation only happens when replacing the file, after backup.
            Check(Count(kind) == before + (OperatingSystem.IsWindows() ? 1 : 0), $"{kind} stops at the host's write check");

            // Also fail after preparing the backup on every OS. The journal must be
            // written before any player file changes, even if its name is occupied.
            string pending = Path.Combine(b.App.Store.RecoveryFolder, "profile-pending.json");
            Directory.CreateDirectory(pending);
            try
            {
                for (int i = 0; i < 4; i++)
                    Check(!b.Sync() && b.Look == old && !recovery.Interrupted, "an unavailable journal leaves settings alone");
            }
            finally { Directory.Delete(pending); }
            Check(Count(kind) == before + 1, $"every try has the same {kind} backup: {Count(kind) - before}");
            Check(b.Sync() && b.Look == look && Count(kind) == before + 1, "and so has the one that works");
        }

        for (int i = 0; i < 5; i++)
        {
            a.Played(++look, 0);
            a.Sync();
            b.Sync();
        }
        Check(b.Look == look && Count(BackupReason.BeforeSync) == 5 && Count(BackupReason.GameRepair) == 3,
            "backups of syncs never push out one with ODST in it");

        // More saved content than one backup of both games could hold.
        foreach (var (title, count) in new[] { (Title.Halo3, 40), (Title.Odst, 2020) })
        {
            string folder = Path.Combine(ProfileFiles.ContentRoot(title, b.App.Profiles[title]), "00000001", "many");
            Directory.CreateDirectory(folder);
            for (int i = 0; i < count; i++) File.WriteAllBytes(Path.Combine(folder, i.ToString()), [1]);
        }
        Fails<InvalidDataException>(() => recovery.Backup(b.App.Profiles, BackupReason.BeforeRepair), "too much for both games");
        a.Played(++look, 0);
        a.Sync();
        Check(b.Sync() && b.Look == look && recovery.List(Pilot)[0].Header is { Reason: BackupReason.BeforeSync, Games: [{ Game: Game.Halo3 }] },
            "progress still arrives");
    }

    private static async Task SyncLeavesAlone()
    {
        using var temp = new Temporary();
        var (server, player, a, b) = Pair(temp);
        long version = server.Version(player);
        var kept = player.Saves["settings"].Data;

        foreach (var unknown in new[] { Settings(8, version: 16), Settings(8, size: 0x134), [1, 2, 3] })
        {
            a.Played(unknown);
            Check(!a.Sync() && server.Version(player) == version && File.ReadAllBytes(a.SettingsFile).AsSpan().SequenceEqual(unknown),
                "an unknown settings version here changes neither copy");
        }
        a.Played(2, 0, (40, 1));
        player.Saves["settings"] = (version + 1, server.Time, new SyncFiles { [SettingsItem.FileName] = Settings(8, version: 16) }.Zip());
        Check(!a.Sync() && server.Version(player) == version + 1 && a.Look == 2, "nor does one on the server");
        player.Saves["settings"] = (version + 2, server.Time, [9, 9, 9]);
        Check(!a.Sync() && server.Version(player) == version + 2 && a.Look == 2, "a damaged copy on the server is not used");
        player.Saves["settings"] = (version, server.Time - 1000, kept);

        // A drive that is not connected, then a missing file.
        string data = b.Player.Paths.Data, away = data + "-away";
        int puts = server.Count("PUT /sync/v1/settings");
        Directory.Move(data, away);
        Check(!b.Sync() && !Directory.Exists(data), "a missing folder is not filled or marked finished");
        Directory.Move(away, data);
        File.Delete(b.SettingsFile);
        Check(!b.Sync() && !File.Exists(b.SettingsFile) && b.App.Recovery.Inspect(b.App.Profiles).Halo3.Status == ProfileStatus.Missing,
            "nor a missing file: the player is still told that progress is missing");
        b.App.Recovery.KeepRemaining(b.App.Profiles, b.App.Recovery.Inspect(b.App.Profiles).Halo3, default);
        Check(b.Sync() && b.Look == 1 && server.Count("PUT /sync/v1/settings") == puts, "once they go on without it, it comes back from the account");
        // Damaged achievements.
        string record = ProfileFiles.Target(Title.Halo3, b.Player, "profile/achievements.bin");
        b.App.Recovery.Backup(b.App.Profiles, BackupReason.AfterPlay);
        var backups = b.App.Recovery.List(Pilot).Select(x => x.Path).ToArray();
        File.WriteAllText(record, "damaged");
        for (byte look = 40; look < 46; look++)
        {
            a.Played(look, 0);
            a.Sync();
            Check(!b.Sync() && b.Look == 1, "a damaged profile is not synced");
        }
        Check(b.App.Recovery.List(Pilot).Select(x => x.Path).SequenceEqual(backups), "and its good backups stay");
        await Throws<ProfileAttentionException>(() => b.App.GetCode(b.App.SignIn!, default), "nor used to link another machine");
        File.Delete(record);
        a.Played(1, 0, (40, 1));
        a.Sync();
        b.Sync();
        version = server.Version(player);
        if (OperatingSystem.IsWindows())
            using (new FileStream(b.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(!b.Sync() && server.Version(player) == version, "a file in use is left for the next sync");

        // The profile is now signed in to somebody else.
        SignedIn(b.App, OtherXuid, Pilot, AccountSignIn.NewToken());
        int calls = server.Calls.Count;
        Check(!b.Sync() && server.Calls.Count == calls, "a profile signed in to another account is never synced");

        // One machine: nothing is stored or asked for.
        using var alone = new Temporary();
        var (quiet, _, only, _) = Pair(alone, link: false);
        Check(!only.Sync() && quiet.Calls.Count == 0, "a player with one machine sends nothing");
    }

    private static async Task LinkingTrouble()
    {
        using var temp = new Temporary();
        var (server, player, a, b) = Pair(temp, link: false);
        var signIn = a.App.SignIn!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = limit.Token;
        async Task<HttpStatusCode?> Refused(Task join)
        {
            try { await join; }
            catch (AccountException e) { checks++; return e.Status; }
            throw new InvalidOperationException("Expected a refusal");
        }
        Check(await Refused(b.App.Join("222222", _ => { }, token)) == HttpStatusCode.NotFound, "a wrong code");
        var code = await a.App.GetCode(signIn, token);
        server.Time += 301;
        Check(await Refused(b.App.Join(code.Code, _ => { }, token)) == HttpStatusCode.NotFound, "an expired code");

        async Task<(Account Account, Task<(Account Account, string Secret)> Join)> Ask(Computer on)
        {
            var next = await a.App.GetCode(signIn, token);
            var shown = new TaskCompletionSource();
            var join = on.App.Join(next.Code, _ => shown.SetResult(), token);
            var asked = await a.App.AwaitRequest(signIn, token);
            await Task.WhenAny(shown.Task, join);
            return (asked, join);
        }
        var (first, cancelled) = await Ask(b);
        var c = new Computer(temp, server, "C", Target.Linux).Open();
        Check(await Refused(c.App.Join(server.Code, _ => { }, token)) == HttpStatusCode.Conflict, "a code another machine has used");
        await a.App.Decline(signIn, first.Request!);
        Check(await Refused(cancelled) == HttpStatusCode.NotFound && b.App.SignIn == null && player.Devices.Count == 0,
            "cancelling on the first machine ends it on the new one, which adds nothing");
        Check(player.Saves.Count == 0, "and nothing was stored");

        // The reply to Approve is lost, and the server restarts before it is sent again.
        var (second, join) = await Ask(b);
        bool lost = false;
        server.Trouble = call =>
        {
            if (call != "POST /account/v1/link/answer") return Fault.None;
            if (lost) { server.Restart(); return Fault.None; }
            lost = true;
            return Fault.ReplyLost;
        };
        await a.App.Approve(signIn, second, token);
        server.Trouble = _ => Fault.None;
        var (account, secret) = await join;
        await b.App.Add(account, secret, token);
        Check(lost && player.Devices.Count == 1 && b.Look == 1, "approving twice across a restart adds one machine");

        // Approved too late.
        var (late, lateJoin) = await Ask(c);
        server.Time += 301;
        Check(await Refused(a.App.Approve(signIn, late, token)) == HttpStatusCode.NotFound &&
            await Refused(lateJoin) == HttpStatusCode.NotFound && player.Devices.Count == 1, "approving an expired code adds nothing");

        // Progress goes up before the answer: without it, nothing is approved.
        var (third, waiting) = await Ask(c);
        a.Played(2, 0, (40, 1));
        server.Trouble = call => call.StartsWith("PUT") ? Fault.Lost : Fault.None;
        Check(await Refused(a.App.Approve(signIn, third, token)) == null && player.Devices.Count == 1, "no approval without the upload");
        server.Trouble = _ => Fault.None;
        server.Slow = "settings";
        Check(await Refused(a.App.Approve(signIn, third, token)) == HttpStatusCode.TooManyRequests && player.Devices.Count == 1, "nor when it is refused");
        server.Slow = "";
        server.Most = 1;
        Check(await Refused(a.App.Approve(signIn, third, token)) == HttpStatusCode.Conflict && player.Devices.Count == 1, "too many machines");
        server.Most = 10;
        await a.App.Approve(signIn, third, token);
        (account, secret) = await waiting;
        await c.App.Add(account, secret, token);
        Check(c.Look == 2 && player.Devices.Count == 2, "a second machine links the same way");

        var seen = (await a.App.Devices(token))!.Machines;
        Check(seen.Select(m => m.CanRemove).SequenceEqual([false, true, true]) && seen[0].You, "the first can remove both");
        var middle = (await b.App.Devices(token))!.Machines;
        Check(middle.Select(m => m.CanRemove).SequenceEqual([false, false, true]), "the second only the one after it");
        await Throws<AccountException>(() => b.App.Remove(middle[0], token), "never the one before it");
        lost = false;
        server.Trouble = call =>
        {
            if (call != "POST /account/v1/devices/remove" || lost) return Fault.None;
            lost = true;
            return Fault.ReplyLost;
        };
        await a.App.Remove(seen[1], token);
        server.Trouble = _ => Fault.None;
        Check(player.Devices.Count == 1 && player.Devices[0].Platform == "linux", "removing twice removes one machine");
        b.Played(30, 0, (46, 1));
        Check(!b.Sync() && b.Look == 30 && b.App.Profiles.Name == Pilot, "a removed machine keeps its files and sends nothing");
        Check(!a.Sync() && c.Look == 2, "and changes nothing for the others");

        // It can be linked again.
        var (again, back) = await Ask(b);
        await a.App.Approve(signIn, again, token);
        (account, secret) = await back;
        await b.App.Add(account, secret, token);
        Check(b.Look == 2 && b.Earned(46) == 1 && b.App.SignIn!.Token == secret, "linked again, the account wins and missions are added");

        // The launcher closed right after approving, so nothing here says the account is shared.
        a.App.Store.Save(a.App.State with { Accounts = [] });
        await a.App.Devices(token);
        Check(a.App.State.Accounts[Pilot].Xuid == PilotXuid && a.Sync() && a.Earned(46) == 1, "the machine list repairs that");

        player.Name = "1st";
        var (_, odd) = await Ask(c);
        await Throws<InvalidDataException>(() => odd, "a name the launcher cannot use stops before anyone approves");
    }

    // All found out before the new machine shows a number, so nobody approves a link that then fails.
    private static async Task LinkingRefused()
    {
        async Task Stops<T>(Computer on, Computer from, string words, string why) where T : Exception
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var before = Directory.GetFiles(on.Home, "*", SearchOption.AllDirectories).ToDictionary(f => f, ProfileFiles.Digest);
            var code = await from.App.GetCode(from.App.SignIn!, limit.Token);
            bool shown = false;
            try { await on.App.Join(code.Code, _ => { shown = true; limit.Cancel(); }, limit.Token); }
            catch (Exception e)
            {
                Check(!shown && e is T && e.Message.Contains(words), why + ": " + e.Message);
                var after = Directory.GetFiles(on.Home, "*", SearchOption.AllDirectories);
                Check(after.Length == before.Count && after.All(f => before.GetValueOrDefault(f) == ProfileFiles.Digest(f)), "and nothing here changes");
                return;
            }
            throw new InvalidOperationException("Expected a refusal: " + why);
        }
        using (var temp = new Temporary())
        {
            var (server, player, a, b) = Pair(temp);
            await Stops<InvalidDataException>(a, b, "already linked", "a machine that has the account");
            Check(a.App.SignIn!.Token == PilotToken, "keeps its first sign-in");
            // The same from the folder it shares with ODST.
            string own = Path.Combine(a.Player.Paths.Data, AccountSignIn.FileName(Pilot));
            a.App.SignIn.Save(a.App.Store, a.Player);
            File.Delete(own);
            await Stops<InvalidDataException>(a, b, "already linked", "a sign-in shared by the other game");
            File.Copy(Path.Combine(a.App.Store.SharedAccounts, AccountSignIn.FileName(Pilot)), own);

            // The same name here belongs to somebody else, or its sign-in cannot be read.
            var c = new Computer(temp, server, "C", Target.Linux).Open();
            c.App.SelectProfile(Pilot);
            c.Played(5, 0);
            string token = AccountSignIn.NewToken();
            var other = server.Register(OtherXuid, "Renamed", token);
            SignedIn(c.App, OtherXuid, Pilot, token);
            await Stops<InvalidDataException>(c, a, "another account", "another account's sign-in");
            server.Players.Remove(other);
            await Stops<InvalidDataException>(c, a, "another account", "and one that no longer works");
            string file = Path.Combine(c.Player.Paths.Data, AccountSignIn.FileName(Pilot));
            File.WriteAllText(file, "cut sho");
            await Stops<IOException>(c, a, "another account", "an unreadable sign-in");
            File.Delete(file);

            // A profile that needs attention first.
            string record = ProfileFiles.Target(Title.Halo3, c.Player, "profile/achievements.bin");
            File.WriteAllText(record, "damaged");
            await Stops<ProfileAttentionException>(c, a, "damaged", "a damaged profile");
            File.Delete(record);
            Check(player.Devices.Count == 1, "none of them uses up a device");
            LinkDevices(a, c);
            Check(player.Devices.Count == 2 && c.Look == 1, "then it links");
        }
        using (var temp = new Temporary())
        {
            // A saved map names its owner's local ID, which the account's spelling changes.
            var (_, player, a, b) = Pair(temp, link: false);
            b.App.SelectProfile("NIGHT owl");
            Fixtures.Write(b.Player.Paths.Profiles, "catalog.txt", $"H3PROFILES 1\n{b.Player.Xuid} NIGHT owl\n");
            b.Played(5, 0, (42, 4));
            string map = Path.Combine(ProfileFiles.ContentRoot(Title.Halo3, b.Player), "00000001", "map", "sandbox.map");
            Fixtures.Write(Path.GetDirectoryName(map)!, "sandbox.map", "a Forge map");
            await Stops<InvalidDataException>(b, a, "can’t move", "saves under another spelling");
            Check(File.Exists(map) && player.Devices.Count == 0 && b.App.Profiles.Name == "NIGHT owl", "the map stays where the game finds it");
        }
        using (var temp = new Temporary())
        {
            // The account's settings are from a newer game than this launcher knows.
            var (server, player, a, b) = Pair(temp);
            var unknown = new SyncFiles { [SettingsItem.FileName] = Settings(8, version: 16) }.Zip();
            player.Saves["settings"] = (server.Version(player) + 1, server.Time, unknown);
            var c = new Computer(temp, server, "C", Target.Linux).Open();
            LinkDevices(a, c);
            Check(!File.Exists(c.SettingsFile) && !c.Sync() && player.Saves["settings"].Data == unknown, "a new machine leaves them alone too");
        }
    }

    // Not switched on yet. See CheckpointItem.
    private static void CheckpointSync()
    {
        using var temp = new Temporary();
        Check(new GameLibrary(new LibraryStore(temp.Folder("plain")), new Fixtures(), new Fixtures()).SyncItems.Single() is SettingsItem,
            "mid-mission saves are not synced yet");
        var (server, player, a, b) = Pair(temp, checkpoints: true);
        string Root(Computer c) => Path.Combine(ProfileFiles.ContentRoot(Title.Halo3, c.Player), "00000001");
        void Save(Computer c, byte value, int ago, string slot = "", bool torn = false)
        {
            string folder = Path.Combine(Root(c), "campaign");
            Directory.CreateDirectory(folder);
            var state = Enumerable.Repeat(value, 4000).ToArray();
            File.WriteAllBytes(Path.Combine(folder, $"mmiof{slot}.bmf"), state);
            File.WriteAllBytes(Path.Combine(folder, $"gamestate{slot}.hdr"), torn ? [(byte)(value + 1)] : state[..100]);
            byte[] header = new byte[336];
            "H3CH"u8.CopyTo(header);
            header[4] = 1;
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(12), Convert.ToUInt64(c.Player.Xuid, 16));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), 0x4D5307E6);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), ProfileFiles.Fnv(header.AsSpan(12)));
            File.WriteAllBytes(folder + ".header", header);
            var time = DateTime.UtcNow.AddSeconds(-ago);
            foreach (string file in Directory.GetFiles(folder).Append(folder + ".header")) File.SetLastWriteTimeUtc(file, time);
            Directory.SetLastWriteTimeUtc(folder, time);
        }
        void Finish(Computer c)
        {
            Directory.Delete(Path.Combine(Root(c), "campaign"), true);
            File.Delete(Path.Combine(Root(c), "campaign.header"));
        }
        byte? State(Computer c, string slot = "")
        {
            string file = Path.Combine(Root(c), "campaign", $"mmiof{slot}.bmf");
            return File.Exists(file) ? File.ReadAllBytes(file)[0] : null;
        }

        Fixtures.Write(Root(b), "map/sandbox.map", "a Forge map");
        Save(a, 1, 50, torn: true);
        Check(!a.Sync() && !player.Saves.ContainsKey("checkpoints"), "a save that was cut short is not sent");
        Save(a, 1, 50);
        Save(a, 2, 50, "_2p");
        a.Sync();
        Check(b.Sync() && State(b) == 1 && State(b, "_2p") == 2 && !b.App.Recovery.Inspect(b.App.Profiles).Attention, "solo and co-op saves move together");
        b.Played(2, 0);
        Save(b, 3, 0);
        b.Sync();
        Check(player.Saves.Keys.Order().SequenceEqual(["checkpoints", "settings"]) &&
            player.Saves.Values.All(s => !SyncFiles.Unzip(s.Data).Keys.Any(ProfileFiles.ForgeMap)), "Forge maps are not sent");
        a.Sync();
        Finish(a);
        a.Sync();
        Check(player.Saves["checkpoints"].Data.Length == 0 && b.Sync() && State(b) == null &&
            !Directory.Exists(Path.Combine(Root(b), "campaign")) && !File.Exists(Path.Combine(Root(b), "campaign.header")) &&
            !b.Sync() && !a.Sync() && State(a) == null, "a finished one does not come back");
        Check(File.Exists(Path.Combine(Root(b), "map", "sandbox.map")) && !b.App.Recovery.Inspect(b.App.Profiles).Attention, "Forge maps stay");
        Save(b, 5, 0);
        b.Sync();
        Check(a.Sync() && State(a) == 5, "a newer one replaces it");
        string profile = Path.Combine(a.Player.Paths.Profiles, a.Player.Xuid), away = Path.Combine(temp.Root, "away");
        Directory.Move(profile, away);
        Finish(a);
        a.Sync();
        Check(player.Saves["checkpoints"].Data.Length > 0, "nothing is finished when the rest of the profile is missing too");
        a.App.Recovery.KeepRemaining(a.App.Profiles, a.App.Recovery.Inspect(a.App.Profiles).Halo3, default);
        server.Full = true;
        Save(b, 6, 0);
        b.Played(12, 0, (47, 1));
        b.Sync();
        a.Sync();
        Check(State(b) == 6 && a.Look == 12 && State(a) == 5, "with the server full, settings still go through");
        server.Full = false;
        b.Sync();
        server.Slow = "checkpoints";
        b.Played(13, 0);
        b.Sync();
        a.Sync();
        Check(a.Look == 13 && State(a) == 5, "nor does a used-up allowance for saves stop them");
        server.Slow = "";
        Check(a.Sync() && State(a) == 6, "the save follows at the next sync");

        // A save the server had no room for while linking is sent later, without waiting for it to change.
        using var second = new Temporary();
        (server, player, a, b) = Pair(second, checkpoints: true, link: false);
        Save(a, 7, 50);
        server.Full = true;
        LinkDevices(a, b);
        Check(b.Look == 1 && State(b) == null, "linking does not need room for a save");
        server.Full = false;
        a.Sync();
        Check(b.Sync() && State(b) == 7, "which is sent at the next sync");
    }
}
