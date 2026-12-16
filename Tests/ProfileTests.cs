using System.Text.Json;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    // Optional, read-only check against an existing library. Never print names, IDs or paths.
    private static void CheckLibrary()
    {
        var file = Path.Combine(LibraryStore.DefaultHome, "library.json");
        Check(File.Exists(file), "existing library");
        var before = File.ReadAllBytes(file);
        var store = new LibraryStore();
        var profiles = store.LoadProfiles();
        var recovery = new ProfileRecovery(store);
        var health = recovery.Inspect(profiles);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var accounts = recovery.SearchAccounts(default);
        var matches = accounts.Count(a => a.Name.Equals(profiles.Name, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"Repair scan: {accounts.Length} accounts, {matches} matching the current selection in {timer.ElapsedMilliseconds} ms.");
        Check(accounts.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == accounts.Length,
            "one repair row per gamertag");
        Check(profiles.Name == PlayerProfiles.Default || matches == 1, "the selected named player appears in repair");
        Console.WriteLine($"Named choices: {profiles.Names.Length - 1}, custom selection: {profiles.Name != PlayerProfiles.Default}");
        Console.WriteLine($"Matching local player IDs: {profiles.Halo3.Xuid == profiles.Odst.Xuid}");
        foreach (var t in Title.All)
        {
            if (store.Current[t].Install is not { } game) continue;
            Console.WriteLine($"{t.Name} profile health: {health[t].Status}");
            var info = Command.Play(t, game, profiles[t]).StartInfo();
            var arg = info.ArgumentList.IndexOf("--profile");
            var selected = arg >= 0 ? info.ArgumentList[arg + 1] :
                info.Environment[t == Title.Halo3 ? "HALO3_PROFILE_NAME" : "ODST_PROFILE_NAME"];
            Check(selected == profiles.Name,
                "direct play has chosen gamertag");
            if (game.Managed && t == Title.Odst)
            {
                Check(info.Environment["ODST_PROFILES"] == profiles.Odst.Paths.Profiles, "ODST profile directory");
                Console.WriteLine($"Using default shared profile directory: {profiles.Odst.Paths.Profiles == store.SharedProfiles}");
            }
            Console.WriteLine($"{t.Name}: {(game.Managed ? "managed" : "linked")}, launch arguments verified");
        }
        CheckProfilePicker(store, profiles);
        Check(File.ReadAllBytes(file).SequenceEqual(before), "library unchanged");
    }

    private static void Identity(string root, string id, string tag)
        => Fixtures.Write(root, id + "/profile.txt", $"H3PROFILE 1\r\nxuid {id}\r\ngamertag {tag}\r\n");

    private static void DiscoverProfiles()
    {
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Root);
        var h3 = store.Paths(Title.Halo3);
        var odst = store.Paths(Title.Odst);
        var id = PlayerProfiles.LocalId("One Pilot");
        Identity(store.SharedProfiles, id, "One Pilot");
        Check(PlayerProfiles.Discover(store).Name == "One Pilot", "discover one shared identity without a mirror or installed games");
        Fixtures.Write(h3.Profiles, "catalog.txt", $"H3PROFILES 1\n{id} One Pilot\nE000000000000100 Dawn\n");
        Check(PlayerProfiles.Discover(store).Name == "Player 1", "do not silently choose between multiple players");
        Fixtures.Write(odst.Data, "launcher.ini", "profile=Player 1\n");
        Fixtures.Write(h3.Data, "launcher.ini", "profile=DAWN\n");
        Check(store.LoadProfiles().Name == "Dawn", "prefer a real saved gamertag and preserve its original spelling");
        store.Save(store.Current with { Selected = Game.Odst });
        Fixtures.Write(h3.Data, "launcher.ini", "profile=One Pilot\n");
        Check(new LibraryStore(temp.Root).LoadProfiles().Name == "Dawn", "a title preference cannot replace the persisted shared user");
        var old = PlayerProfiles.Migrate(store.Current with
        {
            Profile = null, Halo3 = new Slot(LegacyProfile: "Dawn"), Odst = new Slot(LegacyProfile: "One Pilot")
        });
        Check(old.Profile == "One Pilot" && old.KnownProfiles.Length == 2, "last active named slot wins and both names survive");
        var privateRoot = Path.Combine(odst.Data, "profiles");
        Directory.CreateDirectory(Path.Combine(privateRoot, id, Title.Odst.TitleId));
        Identity(privateRoot, id, "One Pilot");
        Fixtures.Write(store.SharedProfiles, Path.Combine(id, Title.Odst.TitleId, "save.dat"));
        store.Save(old);
        Check(store.LoadProfiles().Odst.Paths.Profiles == store.SharedProfiles, "empty legacy directory cannot hide shared progress");
    }

    private static async Task ProfileSharing()
    {
        using var temp = new Temporary();
        var h3 = Title.Halo3;
        var odst = Title.Odst;
        var fake = new Fixtures();
        const string tag = "Night Owl", id = "E0007ECA879D104F";
        Check(PlayerProfiles.LocalId(tag) == id, "same case-sensitive offline ID as the game");
        var store = new LibraryStore(temp.Root);
        var app = new GameLibrary(store, fake, fake);
        Check(app.Profiles.Name == "Player 1" && app.Profiles.Names.Length == 1, "no fabricated accounts on a fresh install");
        app.SelectProfile("  Night Owl  ");
        await Throws<InvalidDataException>(() => Task.Run(() => app.SelectProfile("Bad  Tag")), "reject invalid gamertag");
        Check(app.Profiles.Name == tag, "bad profile input keeps selection");
        var stableProfiles = store.Platform == Target.Linux ? Path.Combine(store.State, "data", odst.Key, "profiles") : store.SharedProfiles;
        var firstDisc = Fixtures.Disc(temp.Folder("ODST disc"), odst);
        await app.Run(new(odst, Operation.Install, firstDisc), _ => { }, default);
        var cmd = fake.Called[^1];
        Check(cmd.Arguments[0] == "--prepare" && cmd.Arguments.TakeLast(2).SequenceEqual(["--profile", tag]),
            "first ODST setup receives the shared name");
        Check(cmd.StartInfo().Environment["ODST_PROFILES"] == stableProfiles &&
            cmd.ManagedData != stableProfiles, "ODST setup uses stable profile storage outside staging");
        Check(!cmd.StartInfo().Environment.ContainsKey("HALO_RELOADED_PLAYER"), "setup does not select an online player");
        var gameDisc = Fixtures.Disc(temp.Folder("Halo 3 disc"), h3);
        await app.Run(new(h3, Operation.Install, gameDisc), _ => { }, default);
        Check(fake.Called[^1].Arguments.TakeLast(2).SequenceEqual(["--profile", tag]), "add Halo 3 second");
        await app.Play(odst);
        var odstStart = fake.Called[^1].StartInfo();
        await app.Play(h3);
        var haloStart = fake.Called[^1].StartInfo();
        Check(odstStart.ArgumentList[^1] == tag && haloStart.ArgumentList[^1] == tag,
            "both direct play commands use the same player");
        Check(odstStart.Environment["HALO_RELOADED_PLAYER"] == tag &&
            haloStart.Environment["HALO_RELOADED_PLAYER"] == tag &&
            odstStart.Environment["RECOMPLAUNCHER"] == "1" && haloStart.Environment["RECOMPLAUNCHER"] == "1",
            "managed plays identify the same named player without changing game data isolation");
        var builtin = Command.Play(h3, app.State.Halo3.Install!, app.Profiles.Halo3 with { Name = "Player 1" });
        Check(!builtin.StartInfo().Environment.ContainsKey("HALO_RELOADED_PLAYER"), "no shared sign-in for built-in player");
        Check(odstStart.Environment["ODST_PROFILES"] == stableProfiles &&
            !haloStart.Environment.ContainsKey("ODST_PROFILES") &&
            odstStart.Environment["RECOMPLAUNCHER_DATA"] != haloStart.Environment["RECOMPLAUNCHER_DATA"],
            "only managed ODST gets the shared profile override");
        app.SelectProfile("Another Tag");
        app.SelectProfile("nIGHT owl");
        var reopened = new GameLibrary(new LibraryStore(temp.Root), fake, fake);
        Check(reopened.Profiles.Name == tag && reopened.Profiles.Names.Length == 3, "retain exact casing and typed alternatives across restart");
        reopened.Remove(odst);
        reopened.Remove(h3);
        Check(new LibraryStore(temp.Root).Current.Profile == tag, "uninstall preserves player");
        reopened.SelectProfile("Player 1");
        Check(new LibraryStore(temp.Root).LoadProfiles().Name == "Player 1", "an explicit default is sticky");
    }

    private static async Task LegacyProfiles()
    {
        using var temp = new Temporary();
        var store = new LibraryStore(temp.Root);
        var fake = new Fixtures();
        const string tag = "Night Owl", id = "E0007ECA879D104F";
        var oldRoot = temp.Folder("External Halo 3");
        var external = new Installation(Path.Combine(oldRoot, Title.Halo3.EntryName(OperatingSystem.IsWindows())), "v1.0.0", false);
        var managed = new Installation(Path.Combine(temp.Root, "ODST.exe"), "v0.3.1", true,
            Fixtures.Disc(temp.Folder("Campaign"), Title.Odst));
        // Recreate the on-disk 1.0.0 format, including the old slot-specific JSON keys.
        var old = new { store.Current.Root, Selected = 1, Halo3 = new { Install = external, Profile = tag },
            Odst = new { Install = managed, Profile = "Player 1" } };
        string json = JsonSerializer.Serialize(old);
        File.WriteAllText(store.LibraryFile, json);
        var h3 = store.Paths(Title.Halo3, external);
        Check(h3.Data.StartsWith(temp.Root + Path.DirectorySeparatorChar, StringComparison.Ordinal), "isolated legacy fixture");
        Fixtures.Write(h3.Profiles, "catalog.txt", $"H3PROFILES 1\n{id} {tag}\n");
        Fixtures.Write(h3.Data, "launcher.ini", "profile=Night Owl\n");
        Fixtures.Write(store.Paths(Title.Odst).Data, "launcher.ini", "profile=Player 1\n");
        string root = store.SharedProfiles;
        Identity(root, id, "night owl");
        const string copied = "E0000000000003CC";
        Identity(root, copied, "Pilot");
        Fixtures.Write(root, "catalog.txt", $"H3PROFILES 1\n{copied} Stale Name\n{id} night owl\n0000000000000000 Invalid\n");
        Fixtures.Write(root, "E000000000000111/profile.txt", $"H3PROFILE 1\nxuid {id}\ngamertag Wrong Id\n");
        Fixtures.Write(root, "E000000000000112/profile.txt", "H3PROFILE 1\nxuid E000000000000112\ngamertag Invalid  Input\n");
        var library = new LibraryStore(temp.Root);
        var app = new GameLibrary(library, fake, fake);
        Check(app.State.Selected == Game.Odst && app.State.Profile == tag && app.Profiles.Name == tag,
            "a named Halo 3 selection takes priority over ODST Player 1");
        Check(app.Profiles.Names.SequenceEqual([tag, "Pilot", "Player 1"]),
            "merge identity files and legacy catalogs without case duplicates or malformed profiles");
        Check(app.Profiles.Odst.Xuid == id && app.Profiles.Halo3.Xuid == id, "both catalogs resolve to same player ID");
        Check(File.ReadAllText(store.LibraryFile) == json, "reading an older library does not rewrite it");
        await app.Play(Title.Halo3);
        var h3Command = fake.Called[^1];
        Check(h3Command.Arguments.SequenceEqual(["--play", "--profile", tag]) && h3Command.ManagedData == null,
            "linked Halo 3 keeps its location and receives the selected name");
        Check(!h3Command.StartInfo().Environment.ContainsKey("HALO_RELOADED_PLAYER"), "linked copy keeps native behavior");
        await app.Play(Title.Odst);
        Check(fake.Called[^1].OdstProfiles == root && fake.Called[^1].Arguments[^1] == tag, "managed ODST follows linked Halo 3");
        using (var updated = JsonDocument.Parse(File.ReadAllText(store.LibraryFile)))
        {
            var saved = updated.RootElement;
            Check(saved.GetProperty("Profile").GetString() == tag && !saved.GetProperty("Odst").TryGetProperty("Profile", out _) &&
                !saved.GetProperty("Halo3").TryGetProperty("Profile", out _), "next save writes one global selection");
        }
        app.SelectProfile("pilot");
        Check(app.Profiles.Odst.Xuid == copied && app.Profiles.Odst.Name == "Pilot", "copied ODST identity retains its own ID");
        var second = new LibraryStore(temp.Root);
        Check(second.LoadProfiles().Name == "Pilot", "new global choice supersedes stale launcher preferences");
        var oldProfiles = Path.Combine(store.Paths(Title.Odst).Data, "profiles");
        Identity(oldProfiles, id, tag);
        string save = Path.Combine(id, Title.Odst.TitleId, "save.dat");
        Fixtures.Write(oldProfiles, save, "preserve");
        app.SelectProfile(tag);
        await app.Play(Title.Odst);
        Check(fake.Called[^1].OdstProfiles == oldProfiles &&
            File.ReadAllText(Path.Combine(oldProfiles, save)) == "preserve", "an earlier managed player's progress stays in place");
        app.SelectProfile("Pilot");
        await app.Play(Title.Odst);
        Check(fake.Called[^1].OdstProfiles == root, "another player's private folder cannot redirect the current player");
        Check(File.ReadAllText(Path.Combine(h3.Data, "launcher.ini")) == "profile=Night Owl\n" &&
            File.ReadAllText(Path.Combine(root, "catalog.txt")).Contains("Stale Name"), "never rewrite a native profile catalog or linked preferences");
    }
}
