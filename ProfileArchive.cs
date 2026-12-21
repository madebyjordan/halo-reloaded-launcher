using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HaloReloaded;

internal enum BackupReason { Manual, AfterPlay, GameUpdate, BeforeRepair, BeforeRestore, BeforeImport, BeforeUndo, GameRepair, BeforeSync,
    BeforeLink }

internal sealed record SavedGame(Game Game, string Id, DateTimeOffset? Played, int? Earned, Dictionary<string, string> Controls);
internal sealed record SavedFile(Game Game, string Name, long Size, string Sha256)
{
    [JsonIgnore] public string Entry => Title.For(Game).Key + "/" + Name;
}
internal sealed record BackupHeader(int Format, string Name, DateTimeOffset Created, BackupReason Reason,
    SavedGame[] Games, SavedFile[] Files)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Gamerscore? Scores { get; init; }
    [JsonIgnore] internal bool Automatic => Reason is not (BackupReason.Manual or BackupReason.BeforeLink);
    [JsonIgnore] internal string Label => Reason switch
    {
        BackupReason.Manual => "Manual", BackupReason.GameUpdate => "Before game update",
        BackupReason.GameRepair => "Before game repair",
        BackupReason.BeforeImport => "Before import", BackupReason.BeforeRestore => "Before restore",
        BackupReason.BeforeSync => "Before sync", BackupReason.BeforeLink => "Before linking",
        BackupReason.BeforeUndo => "Before undo", BackupReason.BeforeRepair => "Before repair", _ => "After play"
    };

}

internal sealed record ProfileBackup(string Path, BackupHeader Header, string Stamp)
{
    // Receiver-only snapshot. Never part of the archive or sent across the network.
    internal Dictionary<SavedFile, string?>? LocalFiles { get; init; }
}

// The archive never names an absolute destination. The manifest is checked against
// every entry, then data is streamed into numbered private files before any change.
internal static class ProfileArchive
{
    private const int MaxMetadata = 1024 * 1024;
    internal const long MaxArchive = ProfileFiles.MaxBytes + 8 * MaxMetadata;
    private static readonly JsonSerializerOptions Format = new()
    {
        MaxDepth = 10, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static string Transfer(Stream input, Stream output, long size, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long total = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int count = input.Read(buffer, 0, 65536);
                if (count == 0) break;
                if ((total += count) > size) throw new InvalidDataException("The profile data changed during transfer.");
                hash.AppendData(buffer, 0, count);
                output.Write(buffer, 0, count);
            }
            if (total != size) throw new InvalidDataException("A profile file is incomplete.");
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static ProfileBackup Write(string path, string name, BackupReason reason, IEnumerable<ProfileCopy> copies,
        CancellationToken token, Gamerscore scores, bool safety = false)
    {
        if (!PlayerProfiles.ValidName(name) || !path.EndsWith(".haloprofile", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a .haloprofile file.");
        path = Path.GetFullPath(path);
        ProfileFiles.CheckPath(path, true);
        string temp = path + "." + Guid.NewGuid().ToString("N") +
            (reason is BackupReason.BeforeSync or BackupReason.BeforeLink ? ".sync.tmp" : ".tmp");
        try
        {
            var games = new List<SavedGame>();
            var records = new List<SavedFile>();
            long total = 0;
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    foreach (var copy in copies)
                    {
                        token.ThrowIfCancellationRequested();
                        if (copy.Player.Name != name || !ProfileFiles.ValidId(copy.Player.Xuid))
                            throw new InvalidDataException("The selected player changed. Check the profile again.");
                        if (!copy.Usable && !safety) throw new InvalidDataException(copy.AccessError ?? copy.Damage ??
                            "Resolve the profile conflict before making a backup.");
                        if (copy.Identity.Occupied || copy.AccessError != null) continue;
                        var game = copy.Title;
                        var recorded = new SavedGame(game.Id, copy.Player.Xuid, copy.Played, copy.Earned,
                            ProfileFiles.Controls(copy.Player.Paths));
                        games.Add(recorded);
                        foreach (var file in copy.Files)
                        {
                            if (records.Count == ProfileFiles.MaxFiles || (total += file.Size) > ProfileFiles.MaxBytes)
                                throw new InvalidDataException("The combined profiles exceed the backup size limit.");
                            // Damaged originals are still preserved byte-for-byte in the
                            // separate undo journal. They must never enter a portable backup.
                            try { ProfileFiles.Validate(game, recorded.Id, file.Name, file.Source); }
                            catch (InvalidDataException) when (safety) { continue; }
                            using var input = new FileStream(file.Source, FileMode.Open, FileAccess.Read, FileShare.Read);
                            var entry = archive.CreateEntry(game.Key + "/" + file.Name, CompressionLevel.Fastest);
                            using var target = entry.Open();
                            records.Add(new(game.Id, file.Name, file.Size, Transfer(input, target, file.Size, token)));
                        }
                    }
                    var header = new BackupHeader(scores.Total.HasValue ? 2 : 1, name, DateTimeOffset.UtcNow,
                        reason, games.ToArray(), records.ToArray()) { Scores = scores.Total.HasValue ? scores : null };
                    using var metadata = archive.CreateEntry("profile.json").Open();
                    JsonSerializer.Serialize(metadata, header, Format);
                }
                output.Flush(true);
            }
            var verified = Read(temp, true, token);
            token.ThrowIfCancellationRequested();
            File.Move(temp, path);
            return verified with { Path = path };
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // A version-one export is a single standard ZIP without a comment. Bound
    // the directory before ZipArchive allocates an object for each entry.
    private static void CheckDirectory(FileStream file)
    {
        Span<byte> footer = stackalloc byte[22];
        if (file.Length < footer.Length || file.Length > MaxArchive)
            throw new InvalidDataException("Invalid profile backup size.");
        file.Position = file.Length - footer.Length;
        file.ReadExactly(footer);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(footer[10..]);
        long length = BinaryPrimitives.ReadUInt32LittleEndian(footer[12..]);
        long start = BinaryPrimitives.ReadUInt32LittleEndian(footer[16..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(footer) != 0x06054B50 ||
            BinaryPrimitives.ReadUInt32LittleEndian(footer[4..]) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(footer[8..]) != count ||
            BinaryPrimitives.ReadUInt16LittleEndian(footer[20..]) != 0 || count == 0 ||
            count > ProfileFiles.MaxFiles + 1 || length > 4 * MaxMetadata || start + length != file.Length - footer.Length)
            throw new InvalidDataException("This file is not a complete Halo Reloaded profile backup.");
        file.Position = 0;
    }

    public static ProfileBackup Read(string path, bool verify, CancellationToken token = default,
        Func<SavedFile, string?>? stage = null)
    {
        ProfileFiles.CheckPath(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        CheckDirectory(file);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        var metadata = archive.GetEntry("profile.json");
        if (metadata == null || metadata.Length is < 2 or > MaxMetadata || archive.Entries.Count > ProfileFiles.MaxFiles + 1)
            throw new InvalidDataException("This file is not a Halo Reloaded profile backup.");
        byte[] bytes = new byte[(int)metadata.Length];
        using (var input = metadata.Open())
        {
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1) throw new InvalidDataException("Invalid profile information.");
        }
        var header = JsonSerializer.Deserialize<BackupHeader>(bytes, Format);
        if (header == null || header.Format != (header.Scores == null ? 1 : 2)
            || (header.Scores is { } score && (!score.Valid || score.Total == null))
            || !PlayerProfiles.ValidName(header.Name) || !Enum.IsDefined(header.Reason)
            || header.Games is not { Length: 1 or 2 } || header.Files == null || header.Files.Length + 1 != archive.Entries.Count
            || header.Created == default) throw new InvalidDataException("Unsupported profile backup.");
        var games = new Dictionary<Game, SavedGame>();
        foreach (var game in header.Games)
        {
            if (game == null || !Enum.IsDefined(game.Game) || !games.TryAdd(game.Game, game) ||
                !ProfileFiles.ValidId(game.Id) || (game.Game == Game.Halo3 && game.Id != PlayerProfiles.LocalId(header.Name)) ||
                game.Controls is not { Count: <= 256 } || game.Controls.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != game.Controls.Count ||
                game.Controls.Any(pair => !ProfileFiles.IsControl(pair.Key, pair.Value)) ||
                game.Earned is < 0 or > 128 || (header.Name.Equals(PlayerProfiles.Default, StringComparison.OrdinalIgnoreCase)
                    != (game.Id == PlayerProfiles.LocalId(PlayerProfiles.Default))))
                throw new InvalidDataException("The backup has invalid player information.");
        }
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var record in header.Files)
        {
            token.ThrowIfCancellationRequested();
            if (record == null || !games.TryGetValue(record.Game, out var owner) || !ProfileFiles.Allowed(record.Name) ||
                !names.Add(record.Entry) || !ProfileFiles.Hash(record.Sha256) || record.Size is < 0 or > ProfileFiles.MaxFile ||
                (total += record.Size) > ProfileFiles.MaxBytes || archive.GetEntry(record.Entry) is not { } entry ||
                entry.Length != record.Size || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000)
                throw new InvalidDataException("A profile backup entry is invalid.");
            if (!verify && stage == null) continue;
            using var stream = entry.Open();
            string? destination = stage?.Invoke(record);
            using (var output = destination == null ? Stream.Null :
                new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (Transfer(stream, output, record.Size, token) != record.Sha256)
                    throw new InvalidDataException("The backup failed its integrity check. Choose another copy.");
            }
            if (destination != null)
            {
                int? earned = ProfileFiles.Validate(Title.For(record.Game), owner.Id, record.Name, destination);
                if (earned != null && earned != owner.Earned) throw new InvalidDataException("The achievement count does not match.");
            }
        }
        foreach (var game in header.Games)
            if (game.Earned.HasValue != header.Files.Any(f => f.Game == game.Game && f.Name == "profile/achievements.bin"))
                throw new InvalidDataException("The achievement record does not match the backup.");
        return new(path, header, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    internal static bool Unchanged(ProfileBackup last, ProfileCopy[] current, Gamerscore scores, CancellationToken token)
    {
        var header = last.Header;
        if (!scores.Same(header.Scores ?? Gamerscore.Empty)) return false;
        if (header.Games.Length != current.Length || header.Files.Length != current.Sum(x => x.Files.Count)) return false;
        var files = header.Files.ToDictionary(f => f.Entry);
        foreach (var copy in current)
        {
            if (!copy.Usable || copy.Player.Name != header.Name ||
                header.Games.FirstOrDefault(g => g.Game == copy.Title.Id) is not { } game || game.Id != copy.Player.Xuid)
                return false;
            var controls = ProfileFiles.Controls(copy.Player.Paths);
            if (controls.Count != game.Controls.Count || controls.Any(pair => game.Controls.GetValueOrDefault(pair.Key) != pair.Value))
                return false;
            foreach (var file in copy.Files)
            {
                token.ThrowIfCancellationRequested();
                if (!files.TryGetValue(copy.Title.Key + "/" + file.Name, out var saved) || saved.Size != file.Size) return false;
                using var input = new FileStream(file.Source, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (Transfer(input, Stream.Null, file.Size, token) != saved.Sha256) return false;
            }
        }
        // A damaged previous backup must be replaced even when its manifest matches.
        try { return Read(last.Path, true, token).Stamp == last.Stamp; }
        catch (Exception e) when (ProfileFiles.FileProblem(e)) { return false; }
    }
}

internal sealed partial class ProfileRecovery
{
    internal string Backups => Path.Combine(Store.RecoveryFolder, "backups");
    private static string Prefix(string name) => ProfileFiles.DigestText(name.ToUpperInvariant())[..24] + "-";

    public IReadOnlyList<ProfileBackup> List(string? player = null)
    {
        if (!Directory.Exists(Backups)) return [];
        var result = new List<ProfileBackup>();
        string pattern = player == null ? "*.haloprofile" : Prefix(player) + "*.haloprofile";
        foreach (string path in Directory.EnumerateFiles(Backups, pattern))
        {
            try
            {
                var info = ProfileArchive.Read(path, false);
                if (player == null || info.Header.Name.Equals(player, StringComparison.OrdinalIgnoreCase)) result.Add(info);
            }
            catch (Exception e) when (ProfileFiles.FileProblem(e)) { /* Preserve unreadable files for manual recovery. */ }
        }
        return result.OrderByDescending(x => x.Header.Created).ToList();
    }

    public void Delete(ProfileBackup backup)
    {
        if (!Same(Path.GetDirectoryName(Path.GetFullPath(backup.Path))!, Backups) ||
            ProfileArchive.Read(backup.Path, false).Stamp != backup.Stamp)
            throw new InvalidOperationException("The selected backup changed. Refresh the list.");
        File.Delete(backup.Path);
    }

    internal ProfileBackup? Backup(PlayerProfiles profiles, BackupReason reason, CancellationToken token = default,
        Title? required = null)
    {
        if (reason == BackupReason.Manual) EnsureIdle();
        // A sync only replaces Halo 3 files.
        bool sync = reason is BackupReason.BeforeSync or BackupReason.BeforeLink;
        bool safety = sync || reason is BackupReason.BeforeRepair or BackupReason.BeforeRestore or
            BackupReason.BeforeImport or BackupReason.BeforeUndo;
        if (!safety && reason != BackupReason.Manual && !State.AutomaticProfileBackups) return null;
        var copies = Store.Titles.Where(t => !sync || t == Title.Halo3).Select(t => ProfileCopy.Inspect(t, profiles[t], "Current copy",
            State.Last(t, profiles.Name), false)).Where(copy => required == null || copy.Title == required || copy.Usable).ToArray();
        if (reason is BackupReason.GameUpdate or BackupReason.GameRepair or BackupReason.AfterPlay &&
            copies.All(x => !x.HasProgress && !x.Identity.Present && ProfileFiles.Controls(x.Player.Paths).Count == 0))
            return null;
        ProfileFiles.CheckPath(Backups, true);
        Directory.CreateDirectory(Backups);
        var previous = List(profiles.Name);
        var scores = Gamerscore.Read(Store, State, profiles);
        // A sync that keeps failing makes one backup, not one for every try.
        if ((sync || reason == BackupReason.AfterPlay) && previous.FirstOrDefault(b => !sync || b.Header.Reason == reason) is { } last &&
            ProfileArchive.Unchanged(last, copies, scores, token)) return last;
        string path = Path.Combine(Backups, Prefix(profiles.Name) + Guid.NewGuid().ToString("N") + ".haloprofile");
        var backup = ProfileArchive.Write(path, profiles.Name, reason, copies, token, scores, safety);
        if (backup.Header.Automatic)
            // Those from syncs have no ODST in them, so they never push out the others.
            foreach (var stale in previous.Where(b => b.Header.Automatic && b.Header.Reason == BackupReason.BeforeSync == sync).Skip(4))
                Delete(stale);
        return backup;
    }

    public ProfileBackup Export(PlayerProfiles profiles, string path, CancellationToken token, bool halo3Only = false)
    {
        EnsureIdle();
        return ProfileArchive.Write(path, profiles.Name, BackupReason.Manual, Store.Titles
            .Where(t => !halo3Only || t == Title.Halo3).Select(t =>
            ProfileCopy.Inspect(t, profiles[t], "Current copy", State.Last(t, profiles.Name), false)), token,
            Gamerscore.Read(Store, State, profiles));
    }
}
