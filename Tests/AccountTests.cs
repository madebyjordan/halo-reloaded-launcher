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
    private sealed class Computer(Temporary temp, StandIn server, string name, Target platform = Target.Windows, bool ahead = false,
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
        Check(shown?.Number == account.Request!.Number && shown.Name == account.Name, "both machines show the same number and account");
        a.App.Approve(signIn, account, limit.Token).GetAwaiter().GetResult();
        var (joined, secret) = join.GetAwaiter().GetResult();
        b.App.Add(joined, secret, limit.Token).GetAwaiter().GetResult();
    }

    private static async Task AccountTests()
    {
        SignInFile();
        SettingsRecord();
        LinkingFirstTime();
        SyncEitherWay();
        SyncInterrupted();
        SyncLeavesAlone();
        await LinkingTrouble();
        CheckpointSync();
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
        Check(d.App.Recovery.List(Pilot).Any(x => x.Header.Reason == BackupReason.BeforeSync) && d.App.Recovery.HasUndo, "the old copy is backed up");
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

        // The same name on this machine belongs to somebody else.
        using var fourth = new Temporary();
        string theirs = "";
        Fails<IOException>(() => Pair(fourth, before: mac =>
        {
            mac.App.SelectProfile(Pilot);
            mac.Played(5, 0);
            SignedIn(mac.App, OtherXuid, Pilot, AccountSignIn.NewToken());
            theirs = Path.Combine(mac.Player.Paths.Data, AccountSignIn.FileName(Pilot));
        }), "linking stops at another account's sign-in");
        Check(File.ReadAllText(theirs).Contains(OtherXuid), "which is never replaced");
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
        var (_, _, first, other) = Pair(last);
        first.Played(6, 100, (40, 1), (44, 1));
        first.Sync();
        other.Sync();
        other.App.Recovery.UndoLast(other.App.Profiles, default);
        other.App.RefreshProfiles();
        Check(other.Look == 1 && other.Sync() && other.Look == 1 && other.Earned(44) == 1 && first.Sync() && first.Look == 1, "undoing a sync holds");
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
            b.Sync();
            File.WriteAllText(b.App.Store.LibraryFile, noted);
            File.Move(Path.Combine(b.App.Store.RecoveryFolder, "profile-undo.json"), Path.Combine(b.App.Store.RecoveryFolder, "profile-pending.json"));
            b.Open();
            int calls = server.Calls.Count;
            Check(b.App.Recovery.Interrupted && !b.Sync() && server.Calls.Count == calls, "no sync during an unfinished replacement");
            b.App.Recovery.RecoverInterrupted();
            Check(b.Look == 4, "which is rolled back as before");
            Check(b.Sync() && b.Look == 6 && b.Earned(43) == 1 && !a.Sync() && a.Look == 6, "then finished");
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

    private static void SyncLeavesAlone()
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
        Check(b.Sync() && b.Look == 1 && server.Count("PUT /sync/v1/settings") == puts, "a missing file comes back from the account");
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
            var join = on.App.Join(next.Code, _ => { }, token);
            return (await a.App.AwaitRequest(signIn, token), join);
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
        Finish(a);
        a.Sync();
        Check(player.Saves["checkpoints"].Data.Length == 0 && b.Sync() && State(b) == null &&
            !Directory.Exists(Path.Combine(Root(b), "campaign")) && !File.Exists(Path.Combine(Root(b), "campaign.header")) &&
            !b.Sync() && !a.Sync() && State(a) == null, "a finished one does not come back");
        Check(File.Exists(Path.Combine(Root(b), "map", "sandbox.map")) && !b.App.Recovery.Inspect(b.App.Profiles).Attention, "Forge maps stay");
        b.App.Recovery.UndoLast(b.App.Profiles, default);
        Check(State(b) == 1, "removing one can be undone");
        Save(b, 5, 0);
        b.Sync();
        Check(a.Sync() && State(a) == 5, "a newer one replaces it");
        string profile = Path.Combine(a.Player.Paths.Profiles, a.Player.Xuid), away = Path.Combine(temp.Root, "away");
        Directory.Move(profile, away);
        Finish(a);
        a.Sync();
        Check(player.Saves["checkpoints"].Data.Length > 0, "nothing is finished when the rest of the profile is missing too");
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
