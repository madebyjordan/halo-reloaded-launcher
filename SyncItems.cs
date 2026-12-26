using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;

namespace HaloReloaded;

// One item's files, by the names backups use. Empty means there are none.
internal sealed class SyncFiles : SortedDictionary<string, byte[]>
{
    internal SyncFiles() : base(StringComparer.Ordinal) { }

    // Of the files, not the zip: two machines can pack the same files differently.
    internal string Hash => Count == 0 ? "" : ProfileFiles.DigestText(string.Concat(this.Select(f =>
        f.Key + "|" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f.Value)) + "\n")));

    // Account display data travels alongside settings, never as a file for the game.
    private const string ScoreEntry = "gamerscore.json";
    internal byte[] Zip(Gamerscore? score = null)
    {
        if (Count == 0 && score?.Total == null) return [];
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            foreach (var (name, data) in this)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
            if (score?.Total != null)
            {
                using var entry = zip.CreateEntry(ScoreEntry).Open();
                JsonSerializer.Serialize(entry, score);
            }
        }
        return output.ToArray();
    }

    internal static SyncFiles Unzip(byte[] data) => Unzip(data, false, out _);

    internal static SyncFiles Unzip(byte[] data, bool settings, out Gamerscore? score)
    {
        score = null;
        var files = new SyncFiles();
        if (data.Length == 0) return files;
        using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        long total = 0;
        if (zip.Entries.Count > 16) throw new InvalidDataException("Unexpected files.");
        foreach (var entry in zip.Entries)
        {
            bool points = settings && entry.FullName == ScoreEntry;
            if (points ? score != null || entry.Length > 4096 :
                !ProfileFiles.Allowed(entry.FullName) || (total += entry.Length) > 64 << 20)
                throw new InvalidDataException("Unexpected files.");
            var bytes = new byte[(int)entry.Length];
            using var input = entry.Open();
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1) throw new InvalidDataException("Unexpected files.");
            if (!points) files.Add(entry.FullName, bytes);
            else
            {
                try { score = JsonSerializer.Deserialize<Gamerscore>(bytes); }
                catch (JsonException) { throw new InvalidDataException("Invalid gamerscore."); }
                if (score is not { Valid: true }) throw new InvalidDataException("Invalid gamerscore.");
            }
        }
        return files;
    }
}

// Gone means the item was finished here, not that its files are missing.
internal sealed record LocalCopy(SyncFiles Files, long Age, bool Gone = false);

internal abstract class SyncItem(string name, TimeProvider? clock)
{
    internal string Name { get; } = name;
    // Both sides are always combined, so the other copy is needed even when only this side changed.
    internal virtual bool Combines => false;
    // Null: leave this item alone, on both sides.
    internal abstract LocalCopy? Read(GameProfile player, bool had);
    internal abstract SyncFiles? Combine(SyncFiles later, SyncFiles earlier);

    // File times and this clock agree with each other even when both are wrong.
    protected long Age(IEnumerable<FileSystemInfo> files) =>
        Math.Max(0, (long)((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime - files.Max(f => f.LastWriteTimeUtc)).TotalSeconds);
}

// Appearance, controls and the campaign record.
internal sealed class SettingsItem(TimeProvider? clock = null) : SyncItem("settings", clock)
{
    internal const string FileName = "profile/profile_settings.bin";
    internal const int Limit = 65536;
    private const uint Campaign = 0x63e83fff;
    // s_storage_block_version15 in the game's c_player_profile_storage.cpp: maps_completed, then campaign_map_unlocked,
    // campaign_map_completion, primary_skulls_found and secondary_skulls_found. All are bit flags.
    private const int BlockSize = 0x130, BlockVersion = 15;
    private static readonly (int Start, int End)[] Earned = [(40, 104), (120, 164)];

    internal override bool Combines => true;

    internal override LocalCopy? Read(GameProfile player, bool had)
    {
        var file = new FileInfo(ProfileFiles.Target(Title.Halo3, player, FileName));
        ProfileFiles.CheckPath(file.FullName);
        if (!file.Exists) return new([], 0);
        var data = ProfileFiles.Small(file.FullName, Limit);
        return Block(data) < 0 ? null : new(new() { [FileName] = data }, Age([file]));
    }

    internal override SyncFiles? Combine(SyncFiles later, SyncFiles earlier)
    {
        if (new[] { later, earlier }.Any(s => s.Count > 0 &&
            (s.Count != 1 || !s.TryGetValue(FileName, out var data) || Block(data) < 0))) return null;
        if (later.Count == 0 || earlier.Count == 0) return later.Count == 0 ? earlier : later;
        byte[] kept = later[FileName], other = earlier[FileName];
        int to = Block(kept), from = Block(other);
        var both = kept.ToArray();
        foreach (var (start, end) in Earned)
            for (int i = start; i < end; i++) both[to + i] |= other[from + i];
        BinaryPrimitives.WriteUInt32LittleEndian(both.AsSpan(16), ProfileFiles.Fnv(both.AsSpan(24)));
        return new() { [FileName] = both };
    }

    // Where the campaign record starts, or -1 for a version this launcher does not know.
    internal static int Block(ReadOnlySpan<byte> file)
    {
        if (!ProfileFiles.SettingsValid(file)) return -1;
        for (int at = 24; at < file.Length;)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(file[at..]);
            int size = BinaryPrimitives.ReadInt32LittleEndian(file[(at + 8)..]);
            at += 12;
            if (id == Campaign)
                return size == BlockSize && BinaryPrimitives.ReadInt32LittleEndian(file[at..]) == BlockVersion ? at : -1;
            at += (size + 3) & ~3;
        }
        return -1;
    }
}

// Mid-mission saves, solo and co-op. Not in GameLibrary.SyncItems yet: a save made on Windows is not known to open on
// a Mac. They can hold other players' names, so nothing here is ever logged or shown.
internal sealed class CheckpointItem(string name = "checkpoints") : SyncItem(name, null)
{
    private const string Folder = "content/00000001/";
    private static readonly (string Header, string State)[] Slots = new[] { "", "_2p", "_3p", "_4p" }
        .Select(s => ($"gamestate{s}.hdr", $"mmiof{s}.bmf")).ToArray();

    internal override LocalCopy? Read(GameProfile player, bool had)
    {
        var root = new DirectoryInfo(Path.Combine(ProfileFiles.ContentRoot(Title.Halo3, player), "00000001"));
        ProfileFiles.CheckPath(root.FullName);
        var saves = !root.Exists ? [] : root.EnumerateDirectories().Where(d => Slots.Any(s =>
            File.Exists(Path.Combine(d.FullName, s.Header)) || File.Exists(Path.Combine(d.FullName, s.State)))).ToArray();
        // Finishing a mission deletes its save. Only believe that when the rest of the profile is still here.
        if (saves.Length == 0)
            return had && root.Exists && File.Exists(ProfileFiles.Target(Title.Halo3, player, SettingsItem.FileName))
                ? new([], Age([root]), true) : new([], 0);
        if (saves.Length > 1) return null;
        var files = new SyncFiles();
        var seen = new List<FileSystemInfo> { saves[0] };
        foreach (string name in Slots.SelectMany(s => new[] { s.Header, s.State }).Select(n => saves[0].Name + "/" + n)
            .Append(saves[0].Name + ".header"))
        {
            var file = new FileInfo(Path.Combine(root.FullName, name));
            if (!file.Exists) continue;
            if (!ProfileFiles.Allowed(Folder + name)) return null;
            files.Add(Folder + name, ProfileFiles.Small(file.FullName, 16 << 20));
            seen.Add(file);
        }
        return Complete(files) ? new(files, Age(seen)) : null;
    }

    internal override SyncFiles? Combine(SyncFiles later, SyncFiles earlier) =>
        later.Count == 0 || Complete(later) ? later : null;

    // The game writes a save's first part again as its header file. A pair that differs was cut short.
    private static bool Complete(SyncFiles files)
    {
        if (files.Keys.Where(n => n.Split('/').Length == 3).ToArray() is not [var header] || !header.StartsWith(Folder)) return false;
        string save = header[..^".header".Length] + "/";
        int pairs = 0;
        foreach (var slot in Slots)
        {
            bool first = files.TryGetValue(save + slot.Header, out var start), second = files.TryGetValue(save + slot.State, out var state);
            if (first != second) return false;
            if (!first) continue;
            if (start!.Length == 0 || !state.AsSpan().StartsWith(start)) return false;
            pairs++;
        }
        return pairs > 0 && files.Count == 1 + 2 * pairs;
    }
}
