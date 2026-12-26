using System.Buffers.Binary;

namespace HaloReloaded;

internal sealed record PlayerRecord(string Name, int? Earned = null, int? Total = null, Dictionary<int, int>? Points = null)
{
    public int? Score => Points?.Values.Sum();
    public string Completion => Total > 0 && Earned.HasValue
        ? Math.Round(100.0 * Earned.Value / Total.Value, MidpointRounding.AwayFromZero) + "%" : "—";
    public string Achievements => Earned.HasValue
        ? Total.HasValue ? $"{Earned} of {Total}" : $"{Earned} earned" : "—";

    internal static string Catalogue(string root) => Path.Combine(root, "odst_mythic", Title.Halo3.TitleId + ".spa");

    internal static int? DiscTwoTotal(string root)
    {
        try { return ReadTable(Catalogue(root))?.Count; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static PlayerRecord Read(Title title, GameProfile player,
        Dictionary<string, Dictionary<int, int>?>? tables = null, Gamerscore? display = null)
    {
        Dictionary<int, int>? Table(string path)
        {
            if (tables == null) return ReadTable(path);
            if (!tables.TryGetValue(path, out var value)) tables[path] = value = ReadTable(path);
            return value;
        }
        var (name, id, paths) = player;
        try
        {
            string file = title == Title.Halo3 ? Path.Combine(paths.Profiles, id, "achievements.bin")
                : Path.Combine(paths.Profiles, id, title.TitleId, "achievements.bin");
            // Only the dashboard includes linked achievements. Backups, health checks and
            // the sync reader must continue to see the actual local record.
            var linked = title == Title.Halo3 ? display?.Halo3 : display?.Odst;
            var earned = File.Exists(file) && new FileInfo(file).Length <= 24 + 128 * 16
                ? EarnedIds(File.ReadAllBytes(file)) : null;
            if (earned == null && linked == null) return new(name);
            earned ??= [];
            if (linked != null) earned.UnionWith(linked.Keys);
            var table = title == Title.Halo3 ? Table(Catalogue(paths.Dlc)) : null;
            table ??= Table(Path.Combine(paths.Data, "default.pe"));
            if (table == null || !earned.All(table.ContainsKey)) return new(name, earned.Count);
            return new(name, earned.Count, table.Count, earned.ToDictionary(key => key, key => table[key]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(name); }
    }

    // Matches the local profile store in xlive_offline.cpp. No account files or service requests.
    internal static HashSet<int>? EarnedIds(ReadOnlySpan<byte> data)
    {
        if (data.Length < 24 || !data[..4].SequenceEqual("H3AC"u8) || BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != 1)
            return null;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        if (count > 128 || count * 16 != data.Length - 24 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data[12..]) != count * 16) return null;
        uint hash = 0x811c9dc5;
        foreach (byte b in data[24..]) hash = unchecked((hash ^ b) * 0x1000193);
        if (hash != BinaryPrimitives.ReadUInt32LittleEndian(data[16..])) return null;
        var ids = new HashSet<int>();
        for (int pos = 24; pos < data.Length; pos += 16)
            if ((BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 4)..]) & 0x20000) == 0 ||
                !ids.Add(BinaryPrimitives.ReadInt32LittleEndian(data[pos..]))) return null;
        return ids;
    }

    // XACH contains the title-specific ID and score pairs. Read bounded windows of
    // the prepared local metadata, without loading the game image or extracting artwork.
    internal static Dictionary<int, int>? ReadTable(string file)
    {
        if (!File.Exists(file)) return null;
        using var input = File.OpenRead(file);
        const int overlap = 14 + 128 * 36;
        var window = new byte[64 * 1024 + overlap];
        int carry = 0;
        while (input.Position < Math.Min(input.Length, 128L * 1024 * 1024))
        {
            int read = input.Read(window, carry, window.Length - carry);
            if (read <= 0) break;
            var data = window.AsSpan(0, read + carry);
            int start = 0;
            while (start < data.Length && data[start..].IndexOf("XACH"u8) is int offset && offset >= 0)
            {
                var entry = data[(start + offset)..];
                start += offset + 4;
                if (entry.Length < 14) break;
                int count = BinaryPrimitives.ReadUInt16BigEndian(entry[12..]);
                if (count is < 1 or > 128 || entry.Length < 14 + count * 36) continue;
                var pairs = new Dictionary<int, int>();
                for (int i = 0; i < count; ++i)
                {
                    var row = entry[(14 + i * 36)..];
                    int id = BinaryPrimitives.ReadUInt16BigEndian(row);
                    int score = BinaryPrimitives.ReadUInt16BigEndian(row[12..]);
                    if (id is 0 or > 255 || score > 1000 || !pairs.TryAdd(id, score)) break;
                }
                if (pairs.Count == count) return pairs;
            }
            carry = Math.Min(overlap, data.Length);
            data[^carry..].CopyTo(window);
        }
        return null;
    }
}
