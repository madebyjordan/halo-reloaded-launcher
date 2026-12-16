using System.Buffers.Binary;
using System.Text;

namespace HaloReloaded;

// A game remembers the disc folder it was set up from and asks for a full setup when that path changes.
// A folder that only moved needs no setup, so tell the game where its disc is now. First prove it is the same
// disc: the disc's program and the one prepared from it carry the same build time and checksum.
internal static class PreparedDisc
{
    private static readonly StringComparison Paths = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // When this cannot help, the game still asks for setup by itself.
    public static void Follow(string data, string disc)
    {
        try
        {
            string prefs = Path.Combine(data, "launcher.ini");
            if (!File.Exists(prefs) || new FileInfo(prefs).Length > 256 * 1024) return;
            string now = Path.TrimEndingDirectorySeparator(Path.GetFullPath(disc));
            if (now.IndexOfAny(['\r', '\n']) >= 0) return;
            // The games leave out the path of a disc inside their own data folder.
            if (now.Equals(Path.Combine(Path.GetFullPath(data), "disc"), Paths)) now = "";
            string before = GamePaths.Preference(data, "disc_path") ?? "";
            if (before.Equals(now, Paths)) return;
            if (Stamp(Path.Combine(data, "default.pe"), Prepared) is not { } prepared ||
                Stamp(Path.Combine(disc, "default.xex"), OnDisc) != prepared) return;
            string text = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(prefs));
            string line = "disc_path=" + now;
            int at = ("\n" + text).IndexOf("\ndisc_path=", StringComparison.Ordinal);
            if (at >= 0)
            {
                int end = text.IndexOfAny(['\r', '\n'], at);
                text = text[..at] + line + (end < 0 ? "" : text[end..]);
            }
            else text += (text.Length == 0 || text.EndsWith('\n') ? "" : "\n") + line + "\n";
            LibraryStore.AtomicText(prefs, text);
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e)) { }
    }

    private static (uint Time, uint Checksum)? Stamp(string file, Func<byte[], (uint, uint)?> read)
    {
        if (!File.Exists(file)) return null;
        using var stream = File.OpenRead(file);
        var header = new byte[(int)Math.Min(stream.Length, 64 * 1024)];
        stream.ReadExactly(header);
        try { return read(header) is { } stamp && stamp != (0, 0) ? stamp : null; }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    // The Xbox 360 executable's table of optional headers. 0x18002 is the original program's checksum and time.
    private static (uint, uint)? OnDisc(byte[] file)
    {
        uint At(uint offset) => BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(checked((int)Math.Min(offset, int.MaxValue))));
        if (!file.AsSpan().StartsWith("XEX2"u8)) return null;
        uint count = Math.Min(At(0x14), 256);
        for (uint i = 0; i < count; i++)
            if (At(0x18 + 8 * i) == 0x18002)
            {
                uint at = At(0x1C + 8 * i);
                return at > int.MaxValue - 4 ? null : (At(at + 4), At(at));
            }
        return null;
    }

    private static (uint, uint)? Prepared(byte[] file)
    {
        uint At(uint offset) => BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(checked((int)Math.Min(offset, int.MaxValue))));
        if (!file.AsSpan().StartsWith("MZ"u8)) return null;
        uint pe = At(0x3C);
        return pe > int.MaxValue - 88 || At(pe) != 0x4550 ? null : (At(pe + 8), At(pe + 88));
    }
}
