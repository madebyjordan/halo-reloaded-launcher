using System.Text;
using System.Text.RegularExpressions;

namespace HaloReloaded;

internal sealed record ProfileIdentity(bool Listed, bool IdentityFile, bool Damaged, bool Occupied, string[] OtherLines)
{
    internal bool Present => Listed || IdentityFile;

    public static ProfileIdentity Inspect(Title title, GameProfile player, bool writable)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = new List<string>();
        bool found = false, damaged = false, occupied = false, native = false;
        string file = ProfileFiles.Target(title, player, "catalog");
        ProfileFiles.CheckPath(file, writable);
        if (File.Exists(file))
        {
            var raw = Encoding.UTF8.GetString(ProfileFiles.Small(file, 65536));
            var text = raw.Replace("\r\n", "\n");
            var rows = text.TrimEnd('\n').Split('\n');
            bool header = rows[0] == "H3PROFILES 1";
            damaged = !header || rows.Length > 13 || (title == Title.Halo3 &&
                (raw.Contains('\r') || !raw.EndsWith('\n') || raw.EndsWith("\n\n", StringComparison.Ordinal)));
            foreach (var line in rows.Skip(header ? 1 : 0))
            {
                if (line.Length < 18 || line[16] != ' ' || !ProfileFiles.ValidId(line[..16].ToUpperInvariant()) ||
                    !PlayerProfiles.ValidName(line[17..]) || (title == Title.Halo3 && line[0] is not ('e' or 'E')))
                {
                    // Halo 3 sets aside the entire catalog if even one row is malformed.
                    if (title == Title.Halo3 || line.StartsWith(player.Xuid, StringComparison.OrdinalIgnoreCase)) damaged = true;
                    continue;
                }
                var id = line[..16].ToUpperInvariant();
                var name = line[17..];
                if (name.Equals(player.Name, StringComparison.OrdinalIgnoreCase))
                {
                    if (id == player.Xuid && !found) found = true;
                    else damaged = true;
                }
                else if (id == player.Xuid) occupied = true;
                else if (ids.Add(id) && names.Add(name)) lines.Add(line);
            }
        }
        if (title == Title.Odst && player.Name != PlayerProfiles.Default)
        {
            file = ProfileFiles.Target(title, player, "identity");
            ProfileFiles.CheckPath(file, writable);
            if (File.Exists(file))
            {
                string[] identity = Encoding.UTF8.GetString(ProfileFiles.Small(file, 4096))
                    .Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
                if (identity is ["H3PROFILE 1", var xuid, var tag] &&
                    xuid.Equals("xuid " + player.Xuid, StringComparison.OrdinalIgnoreCase) &&
                    tag.StartsWith("gamertag ", StringComparison.Ordinal) && PlayerProfiles.ValidName(tag[9..]))
                {
                    native = tag[9..].Equals(player.Name, StringComparison.OrdinalIgnoreCase);
                    // A real identity takes precedence over a stale compatibility mirror.
                    if (native && occupied) damaged = true;
                    occupied = !native;
                }
                else damaged = true;
            }
        }
        return new(found, native, damaged, occupied, lines.ToArray());
    }

    internal string RebuiltCatalog(GameProfile player)
    {
        if (Occupied) throw new InvalidDataException("This local ID belongs to a different player. No profile was replaced.");
        if (OtherLines.Length >= 12) throw new InvalidDataException("The native profile list is full. No other player was removed.");
        return "H3PROFILES 1\n" + string.Concat(OtherLines.Select(x => x + "\n")) + player.Xuid + " " + player.Name + "\n";
    }
}

internal sealed record ProfileCopy(Title Title, GameProfile Player, string Source, ProfileIdentity Identity,
    IReadOnlyList<ProgressFile> Files, int? Earned, DateTimeOffset? Played, string? Damage, string? AccessError,
    string[] DamagedFiles)
{
    public bool HasProgress => Files.Count > 0;
    public bool Usable => AccessError == null && Damage == null && !Identity.Occupied;
    public DateTimeOffset? Activity => Played ?? Files.Select(f => (DateTimeOffset?)f.Modified).Max();
    // Without Forge maps, which earlier versions did not list: the player's remembered choice between copies stays valid.
    public string Signature => ProfileFiles.DigestText(string.Join("\n", Files.Where(f => !ProfileFiles.ForgeMap(f.Name)).Select(f =>
        $"{f.Name}|{f.Size}|{f.Modified.UtcTicks}")));
    public string ContentHash() => ProfileFiles.DigestText(string.Join("\n", Files.Select(f =>
        f.Name + "|" + ProfileFiles.Digest(f.Source))));

    public PlayerLocation Remember(DateTimeOffset? played, string? alternatives = null) =>
        new(Title.Id, Player.Name, Player.Xuid, Player.Paths.Profiles, Player.Paths.Data, played ?? Played,
            HasProgress, Identity.Present, alternatives, Files.Any(f => f.Name == "profile/profile_settings.bin"),
            Earned != null, KeepsSaves());

    // Saved content that only goes when the player deletes it. The game deletes a mission's save by itself when the
    // mission is finished or restarted.
    private bool KeepsSaves()
    {
        var missions = Files.Select(f => Mission.Match(f.Name)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToHashSet();
        return Files.Any(f => f.Name == "profile/save.dat" || f.Name.StartsWith("content/") &&
            !missions.Any(m => f.Name == m + ".header" || f.Name.StartsWith(m + "/")));
    }
    private static readonly Regex Mission = new(@"\A(content/00000001/[^/]+)/(?:gamestate|mmiof)(?:_[234]p)?\.(?:hdr|bmf)\z",
        RegexOptions.CultureInvariant);

    internal static ProfileCopy Inspect(Title t, GameProfile player, string source, PlayerLocation? history, bool writable)
    {
        ProfileIdentity identity = new(false, false, false, false, []);
        IReadOnlyList<ProgressFile> files = [];
        int? earned = null;
        var bad = new List<string>();
        string? damage = null, access = null;
        try
        {
            identity = ProfileIdentity.Inspect(t, player, writable);
            files = ProfileFiles.Enumerate(t, player, writable);
            foreach (var file in files)
            {
                try
                {
                    earned ??= file.Name == "profile/achievements.bin" ?
                        ProfileFiles.Validate(t, player.Xuid, file.Name, file.Source) : null;
                    if (file.Name != "profile/achievements.bin") ProfileFiles.Validate(t, player.Xuid, file.Name, file.Source);
                }
                catch (InvalidDataException e) { bad.Add(file.Name); damage ??= e.Message; }
            }
            foreach (string leaf in new[] { "achievements.bin", "profile_settings.bin" })
                if (File.Exists(Path.Combine(ProfileFiles.ProgressRoot(t, player), leaf + ".corrupt")) &&
                    (files.All(f => f.Name != "profile/" + leaf) || bad.Contains("profile/" + leaf)))
                {
                    bad.Add("profile/" + leaf + ".corrupt");
                    damage ??= "The game set aside a damaged profile record.";
                }
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e))
        {
            access = e is UnauthorizedAccessException ? "The profile folder is read-only or inaccessible."
                : "The profile folder could not be checked. Reconnect the drive and close both games.";
        }
        return new(t, player, source, identity, files, earned, history?.Played, damage, access, bad.ToArray());
    }
}

internal enum ProfileStatus { Ready, Healthy, NotInstalled, Metadata, Missing, Damaged, Inaccessible, Conflict }

internal sealed record GameHealth(ProfileCopy Active, ProfileCopy[] Others, ProfileStatus Status, string Detail)
{
    public bool Attention => Status is not (ProfileStatus.Ready or ProfileStatus.Healthy or ProfileStatus.NotInstalled);
    public bool CanContinue => Others.Length == 0 && (Status == ProfileStatus.Missing ||
        Status == ProfileStatus.Damaged && Active.DamagedFiles.Length > 0 && Active.DamagedFiles.All(ProfileFiles.CanSetAside));
    public bool Blocked => Status is ProfileStatus.Missing or ProfileStatus.Damaged or ProfileStatus.Inaccessible or ProfileStatus.Conflict
        || (Status == ProfileStatus.Metadata && Active.Title == Title.Odst && !Active.Identity.IdentityFile &&
            (Active.Identity.Damaged || Active.Player.Xuid != PlayerProfiles.LocalId(Active.Player.Name)));
    public string Label => Status switch
    {
        ProfileStatus.Ready => "Ready for first play", ProfileStatus.NotInstalled => "Not installed",
        ProfileStatus.Healthy => "Healthy", ProfileStatus.Metadata => "Repair available",
        ProfileStatus.Missing => "Progress missing", ProfileStatus.Damaged => "Damaged data",
        ProfileStatus.Inaccessible => "Check folder access", _ => "Choose a copy"
    };

    public string? OtherStamp => Others.Length == 0 ? null : ProfileFiles.DigestText(string.Join("\n", Others
        .Select(x => x.Player.Paths.Profiles + "|" + x.Player.Paths.Data + "|" + x.Player.Xuid + "|" + x.Signature)
        .Order(StringComparer.Ordinal)));
}

internal sealed record ProfileHealth(string Name, GameHealth Halo3, GameHealth Odst, bool ChoosePlayer)
{
    public GameHealth this[Title title] => title == Title.Halo3 ? Halo3 : Odst;
    public bool Attention => ChoosePlayer || Halo3.Attention || Odst.Attention;
}

internal sealed partial class ProfileRecovery(LibraryStore store)
{
    internal LibraryStore Store { get; } = store;
    private Library State => Store.Current;
    private static bool Same(string a, string b) => ProfileFiles.Paths.Equals(a, b);

    public ProfileHealth Inspect(PlayerProfiles? player = null)
    {
        player ??= PlayerProfiles.Discover(Store);
        bool ambiguous = State.Profile == null && player.Name == PlayerProfiles.Default && player.Names.Length > 1;
        return new(player.Name, InspectGame(Title.Halo3, player.Halo3), InspectGame(Title.Odst, player.Odst), ambiguous);
    }

    private IEnumerable<(string Label, GamePaths Paths)> Locations(Title t, GameProfile? active,
        Library? library = null)
    {
        library ??= State;
        var managed = Store.Paths(t);
        yield return ("Current installation", Store.Paths(t, library[t].Install));
        yield return ("Halo Reloaded", managed);
        if (t == Title.Odst)
        {
            yield return ("Shared profiles", managed with { Profiles = Store.SharedProfiles });
            yield return ("Earlier ODST installation", managed with { Profiles = Path.Combine(managed.Data, "profiles") });
        }
        string native = Path.Combine(Store.UserData, t.UnixName);
        yield return ("Standalone " + t.Name, managed with { Data = native, Profiles = Path.Combine(native, "profiles") });
        if (t == Title.Odst)
            yield return ("Standalone ODST", managed with { Data = native, Profiles = Store.SharedProfiles });
        else
            foreach (var path in Store.PreviousHaloData())
                yield return ("Previous Halo 3 installation", managed with { Data = path, Profiles = Path.Combine(path, "profiles") });
        foreach (var previous in library.Players.Where(x => x.Game == t.Id &&
            (active == null || x.Name.Equals(active.Name, StringComparison.OrdinalIgnoreCase))).Take(active == null ? 96 : 12))
            yield return ("Previous installation", managed with { Profiles = previous.Profiles, Data = previous.Data });
    }

    private GameHealth InspectGame(Title title, GameProfile player, Library? library = null)
    {
        library ??= State;
        var past = library.Last(title, player.Name);
        if (!Store.Platform.Supports(title))
        {
            var unavailable = new ProfileCopy(title, player, "", new(false, false, false, false, []),
                [], null, null, null, null, []);
            return new(unavailable, [], ProfileStatus.NotInstalled, "Unavailable on this platform.");
        }
        var active = ProfileCopy.Inspect(title, player, "Current copy", past, true);
        var seen = new HashSet<string>(ProfileFiles.Paths);
        static string Key(GameProfile p) => p.Paths.Profiles + "\0" + p.Paths.Data + "\0" + p.Xuid;
        seen.Add(Key(player));
        var matches = new List<ProfileCopy>();
        var roots = new HashSet<string>(ProfileFiles.Paths);
        foreach (var (label, paths) in Locations(title, player, library))
        {
            if (!roots.Add(paths.Profiles + "\0" + paths.Data)) continue;
            var prior = library.Players.FirstOrDefault(x => x.Game == title.Id && Same(paths.Profiles, x.Profiles)
                && Same(x.Data, paths.Data) && x.Name.Equals(player.Name, StringComparison.OrdinalIgnoreCase));
            var catalog = new PlayerProfiles.Catalog(paths.Profiles).Read();
            foreach (var id in catalog.Ids(player.Name).Append(prior?.Id).Append(PlayerProfiles.LocalId(player.Name))
                .OfType<string>().Distinct())
            {
                var p = new GameProfile(player.Name, id, paths);
                if (!seen.Add(Key(p))) continue;
                var copy = ProfileCopy.Inspect(title, p, label, prior, false);
                if (!copy.HasProgress || !copy.Usable) continue;
                // Managed and standalone ODST can point at exactly the same files.
                // Count a second copy only when it has its own progress.
                if (copy.Files.All(f => active.Files.Any(a => Same(a.Source, f.Source)))) continue;
                if (matches.Any(other => other.Files.Select(f => f.Source).SequenceEqual(
                    copy.Files.Select(f => f.Source), ProfileFiles.Paths))) continue;
                matches.Add(copy);
            }
        }
        var others = matches.ToArray();
        GameHealth Report(ProfileStatus status, string detail) => new(active, others, status, detail);
        if (active.AccessError != null) return Report(ProfileStatus.Inaccessible, active.AccessError);
        if (active.Identity.Occupied) return Report(ProfileStatus.Inaccessible, "The local player ID belongs to a different gamertag.");
        if (title == Title.Odst && player.Name != PlayerProfiles.Default)
        {
            if (!new PlayerProfiles.Catalog(player.Paths.Profiles).Read().HasSlot(player.Name))
                return Report(ProfileStatus.Inaccessible, "ODST already has 12 local profiles. Choose a listed player. No profiles have been removed.");
            if (player.Name.ToLowerInvariant() is "player 2" or "player 3" or "player 4")
                return Report(ProfileStatus.Inaccessible, "ODST reserves this name for a local guest. Choose another gamertag.");
        }
        if (active.Damage != null) return Report(ProfileStatus.Damaged, active.Damage);
        var current = active.Remember(null);
        bool missing = past != null && ((past.HadProgress && !current.HadProgress) || (past.Settings && !current.Settings)
            || (past.Achievements && !current.Achievements) || (past.Saves && !current.Saves));
        if (others.Length > 0 && (past?.Alternatives != Report(ProfileStatus.Healthy, "").OtherStamp || missing))
        {
            bool different = !active.HasProgress;
            try { different |= others.Any(x => x.ContentHash() != active.ContentHash()); }
            catch (Exception e) when (ProfileFiles.FileProblem(e)) { different = true; }
            if (different) return Report(others.Length == 1 && !active.HasProgress ? ProfileStatus.Missing : ProfileStatus.Conflict,
                active.HasProgress ? "Different copies have progress. Choose which one to use." : "We found your progress in another folder.");
        }
        if (missing) return Report(ProfileStatus.Missing, "Previously saved progress is missing. Reconnect the drive or restore a backup.");
        if (active.Identity.Damaged || (past?.HadIdentity == true && !active.Identity.Present) ||
            (player.Name != PlayerProfiles.Default && title == Title.Odst && active.HasProgress &&
                (!active.Identity.Listed || !active.Identity.IdentityFile)))
            return Report(ProfileStatus.Metadata, "The local profile list needs to be reconnected to your existing progress.");
        return State[title].Install == null ? Report(ProfileStatus.NotInstalled, "This game is not installed.")
            : active.HasProgress || active.Identity.Present ? Report(ProfileStatus.Healthy, "Local profile found.")
            : Report(ProfileStatus.Ready, "No previous progress is expected.");
    }
}
