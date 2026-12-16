using System.Buffers.Binary;
using System.Text;

namespace HaloReloaded;

internal enum DiscKind { Unknown, Halo3, Campaign, Mythic }

internal static class DiscMedia
{
    // Same four XDVDFS partition starts and disc markers as the native setup tools.
    // Inspect only two directory tables before downloading a package or copying a disc.
    private const int Sector = 2048;
    private readonly record struct Entry(uint Sector, uint Length, bool Directory);
    // The same 13 files that the port's extract-odst-dlc tool imports. The rest of
    // Disc 2 is never copied into the player's data directory.
    internal static readonly string[] ExtraMaps = [
        "armory.map", "bunkerworld.map", "warehouse.map", "ghosttown.map", "lockout.map",
        "sidewinder.map", "chillout.map", "descent.map", "sandbox.map", "spacecamp.map",
        "docks.map", "fortress.map", "midship.map"
    ];

    public static long Require(string image, Title title, bool maps = false)
    {
        if (maps && Directory.Exists(image))
        {
            // The native importer reads these paths relative to the extracted disc root.
            // Check before downloading anything or starting an installation transaction.
            long folderBytes = 0;
            void RequireFile(string relative)
            {
                var file = new FileInfo(Path.Combine(image, relative));
                if (!file.Exists || file.Length == 0)
                    throw new InvalidDataException($"Choose the complete extracted ODST Disc 2 folder. Missing {relative}.");
                folderBytes = checked(folderBytes + file.Length);
            }
            RequireFile("default.xex");
            foreach (var map in ExtraMaps)
            {
                var name = Path.GetFileNameWithoutExtension(map);
                RequireFile("maps/" + map);
                RequireFile("maps/info/" + name + ".mapinfo");
                var imageBase = name switch { "ghosttown" => "ghost_town", "spacecamp" => "space_camp",
                    "fortress" => "citadel", _ => name };
                foreach (var suffix in new[] { "", "_sm", "_variant", "_clip", "_film" })
                    RequireFile($"maps/images/dlc_{imageBase}{suffix}.blf");
            }
            return folderBytes;
        }
        using var file = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.Read);
        var (kind, bytes) = Identify(file);
        var expected = maps ? DiscKind.Mythic : title == Title.Halo3 ? DiscKind.Halo3 : DiscKind.Campaign;
        if (kind == expected) return bytes;
        string explanation = kind switch
        {
            DiscKind.Mythic => "Disc 2 contains Halo 3 multiplayer maps.",
            DiscKind.Campaign => "This is ODST Campaign Disc 1.",
            DiscKind.Halo3 => "This is the Halo 3 game disc.",
            _ => "This image could not be identified as a supported Xbox 360 disc."
        };
        throw new InvalidDataException(explanation + " Choose your " + (maps ? "ODST Disc 2" : title.Media) + " ISO.");
    }

    internal readonly record struct Found(string Path, DiscKind Kind, long Bytes);

    // For a dropped file or folder, where the player has not said which disc it is.
    public static Found Inspect(string path)
    {
        if (Directory.Exists(path))
        {
            foreach (var title in Title.All)
                if (GamePaths.FindDisc(title, path) is { } folder)
                    return new(folder, title == Title.Halo3 ? DiscKind.Halo3 : DiscKind.Campaign, 0);
            return File.Exists(Path.Combine(path, "maps", "docks.map")) && File.Exists(Path.Combine(path, "maps", "armory.map"))
                ? new(path, DiscKind.Mythic, Require(path, Title.Halo3, true)) : new(path, DiscKind.Unknown, 0);
        }
        if (!path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)) return new(path, DiscKind.Unknown, 0);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var (kind, bytes) = Identify(file);
        return new(path, kind, bytes);
    }

    private static (DiscKind Kind, long Bytes) Identify(Stream file)
    {
        Span<byte> header = stackalloc byte[28];
        foreach (long start in new long[] { 0, 0x0FD90000, 0x02080000, 0x18300000 })
        {
            if (start + Sector * 32 + header.Length > file.Length) continue;
            file.Position = start + Sector * 32;
            file.ReadExactly(header);
            if (!header.StartsWith("MICROSOFT*XBOX*MEDIA"u8)) continue;
            var root = ReadDirectory(file, start, new(BinaryPrimitives.ReadUInt32LittleEndian(header[20..]),
                BinaryPrimitives.ReadUInt32LittleEndian(header[24..]), true));
            if (!root.TryGetValue("default.xex", out var exe) || exe.Directory ||
                !root.TryGetValue("maps", out var maps) || !maps.Directory) continue;
            var table = ReadDirectory(file, start, maps);
            bool Has(string name) => table.TryGetValue(name, out var entry) && !entry.Directory;
            if (Has(Title.Halo3.Map)) return (DiscKind.Halo3, file.Length);
            if (Has(Title.Odst.Map)) return (DiscKind.Campaign, file.Length);
            if (Has("docks.map") && Has("armory.map"))
            {
                if (!ExtraMaps.All(Has)) throw new InvalidDataException("This ODST Disc 2 image is missing multiplayer maps.");
                return (DiscKind.Mythic, ExtraMaps.Sum(name => (long)table[name].Length));
            }
        }
        return (DiscKind.Unknown, 0);
    }

    private static Dictionary<string, Entry> ReadDirectory(Stream file, long start, Entry dir)
    {
        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        long offset = start + dir.Sector * (long)Sector;
        if (dir.Length < 14 || offset + dir.Length > file.Length) return result;
        // A directory link is a 16-bit offset in groups of four bytes.
        byte[] buffer = new byte[Math.Min(dir.Length, 65536u * 4 + 270)];
        file.Position = offset;
        file.ReadExactly(buffer);
        var pending = new Stack<int>();
        var seen = new HashSet<int>();
        pending.Push(0);
        while (pending.TryPop(out int at) && seen.Count < 4096)
        {
            if (at + 14 > buffer.Length || !seen.Add(at)) continue;
            var row = buffer.AsSpan(at);
            var len = row[13];
            if (len == 0 || len + 14 > row.Length) continue;
            result.TryAdd(Encoding.ASCII.GetString(row.Slice(14, len)),
                new(BinaryPrimitives.ReadUInt32LittleEndian(row[4..]), BinaryPrimitives.ReadUInt32LittleEndian(row[8..]),
                    (row[12] & 0x10) != 0));
            for (int i = 0; i < 4; i += 2)
            {
                ushort next = BinaryPrimitives.ReadUInt16LittleEndian(row[i..]);
                if (next is not (0 or 0xffff)) pending.Push(next * 4);
            }
        }
        return result;
    }
}
