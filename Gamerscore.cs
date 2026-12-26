using System.Text.Json;

namespace HaloReloaded;

// Display data only. An achievement is identified by both its title and its ID.
// Never turn a score received from another device into a native unlock.
internal sealed record Gamerscore(Dictionary<int, int>? Halo3 = null, Dictionary<int, int>? Odst = null)
{
    internal static readonly Gamerscore Empty = new();
    internal int? Total => Halo3 == null && Odst == null ? null :
        (Halo3?.Values.Sum() ?? 0) + (Odst?.Values.Sum() ?? 0);

    internal string Breakdown => string.Join("   ·   ", new[]
    {
        Halo3 == null ? null : $"Halo 3  {Halo3.Values.Sum()}G",
        Odst == null ? null : $"ODST  {Odst.Values.Sum()}G"
    }.OfType<string>());

    // Match the bounds enforced by the native record and title table readers.
    internal bool Valid => ValidEntries(Halo3) && ValidEntries(Odst);
    private static bool ValidEntries(Dictionary<int, int>? entries) => entries == null ||
        entries.Count <= 128 && entries.All(e => e.Key is >= 1 and <= 255 && e.Value is >= 0 and <= 1000);

    // The order in which two devices earned or imported the same IDs can differ.
    internal string? SyncHash => Total == null ? null : ProfileFiles.DigestText(JsonSerializer.Serialize(new
    {
        Halo3 = Halo3?.OrderBy(p => p.Key), Odst = Odst?.OrderBy(p => p.Key)
    }));

    private static Dictionary<int, int>? Combine(Dictionary<int, int>? known, Dictionary<int, int>? extra)
    {
        if (known == null) return extra;
        if (extra == null || extra.Keys.All(known.ContainsKey)) return known;
        var result = new Dictionary<int, int>(known);
        foreach (var (id, points) in extra) result.TryAdd(id, points);
        return result;
    }

    // Existing values take priority. Local game metadata wins over imported values.
    internal Gamerscore Merge(Gamerscore? extra) => extra == null ? this :
        new(Combine(Halo3, extra.Halo3), Combine(Odst, extra.Odst));

    internal Gamerscore Import(Gamerscore? extra)
    {
        var merged = Merge(extra);
        return merged.Valid ? merged : throw new InvalidDataException("Invalid combined achievement totals.");
    }

    internal bool Same(Gamerscore? other) => other != null &&
        Equal(Halo3, other.Halo3) && Equal(Odst, other.Odst);

    private static bool Equal(Dictionary<int, int>? a, Dictionary<int, int>? b) => a == b ||
        a != null && b != null && a.Count == b.Count && a.All(e => b.TryGetValue(e.Key, out int v) && v == e.Value);

    internal static Gamerscore FromRecords(Library state, string name, IReadOnlyDictionary<Game, PlayerRecord> records)
    {
        Dictionary<int, int>? Points(Game game) =>
            records.TryGetValue(game, out var record) && record.Name == name ? record.Points : null;
        var local = new Gamerscore(Points(Game.Halo3), Points(Game.Odst));
        var combined = local.Merge(state.Score(name));
        // A stale or invalid cache must never prevent the local player from loading.
        return combined.Valid ? combined : local;
    }

    internal static Gamerscore Read(LibraryStore store, Library state, PlayerProfiles profiles,
        Dictionary<string, Dictionary<int, int>?>? tables = null) =>
        FromRecords(state, profiles.Name, store.Titles.ToDictionary(t => t.Id,
            t => PlayerRecord.Read(t, profiles[t], tables)));
}
