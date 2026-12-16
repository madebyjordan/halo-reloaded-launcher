using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HaloReloaded;

internal static class Verification
{
    private static string RegularFile(string root, string relative)
    {
        string current = root;
        foreach (var part in relative.Split('/'))
        {
            if (part is "" or "." or ".." || part.EndsWith('.') || !Regex.IsMatch(part, @"\A[A-Za-z0-9_.-]+\z"))
                throw new InvalidDataException("Invalid file name in the game manifest.");
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Cannot verify linked files. Check the original installation.");
        }
        return current;
    }

    public static string Commit(string root)
    {
        try
        {
            var path = RegularFile(root, "BUILD_MANIFEST.txt");
            using var reader = File.OpenText(path);
            Span<char> prefix = stackalloc char[54];
            var line = prefix[..reader.ReadBlock(prefix)].ToString().Split('\n')[0].TrimEnd('\r');
            if (Regex.IsMatch(line, @"\Acommit=[a-f0-9]{40}(-dirty)?\z")) return line[7..];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return "Unavailable for this build";
    }

    internal const string Manifest = "bin/files.sha256";

    public static string Check(string root)
    {
        var changed = Changed(root, out int total);
        return changed.Count == 0
            ? $"All {total} listed files match the local manifest. This check cannot establish the publisher or detect changes to the manifest itself."
            : $"{changed.Count} missing or changed. Check the release hashes before playing.\n" + string.Join("\n", changed.Take(10));
    }

    internal static List<string> Changed(string root, out int total)
    {
        var manifest = RegularFile(root, Manifest);
        if (new FileInfo(manifest).Length > 512 * 1024) throw new InvalidDataException("Manifest too large.");
        var lines = File.ReadAllLines(manifest);
        if (lines.Length < 2 || lines[^1] != "END") throw new InvalidDataException("Incomplete game manifest.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = new List<string>();
        foreach (var line in lines[..^1])
        {
            var match = Regex.Match(line, @"\A([a-f0-9]{64})  (Halo3\.exe|VERSION|SHADER_ABI|BUILD_MANIFEST\.txt|recomplauncher\.json|bin/[\w./-]+)\z");
            string name = match.Groups[2].Value;
            if (!match.Success || !seen.Add(name)) throw new InvalidDataException("Invalid or duplicate manifest entry.");
            try
            {
                using var stream = File.OpenRead(RegularFile(root, name));
                if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                    changed.Add(name);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { changed.Add(name); }
        }
        if (!seen.IsSupersetOf(new[] { "Halo3.exe", "bin/halo3.exe", "bin/update.ps1", "VERSION", "BUILD_MANIFEST.txt" }))
            throw new InvalidDataException("Missing core entries in the game manifest.");
        total = seen.Count;
        return changed;
    }
}
