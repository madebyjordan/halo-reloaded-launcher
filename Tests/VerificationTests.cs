using System.Security.Cryptography;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private static void CheckVerification()
    {
        var root = Directory.CreateTempSubdirectory("halo-verification-");
        try
        {
            string PathOf(string name) => Path.Combine(root.FullName, name);
            root.CreateSubdirectory("bin");
            string[] files = ["Halo3.exe", "bin/halo3.exe", "bin/update.ps1", "VERSION", "BUILD_MANIFEST.txt"];
            var commit = new string('a', 40);
            var rows = new List<string>();
            foreach (var name in files)
            {
                File.WriteAllText(PathOf(name), "commit=" + commit + "\n");
                rows.Add(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(PathOf(name)))).ToLowerInvariant() + "  " + name);
            }
            var manifest = PathOf("bin/files.sha256");
            File.WriteAllLines(manifest, rows.Append("END"));
            Check(Verification.Commit(root.FullName) == commit, "commit");
            Check(Verification.Check(root.FullName).StartsWith("All 5"), "valid manifest");
            File.Delete(PathOf("Halo3.exe"));
            File.WriteAllText(PathOf("bin/halo3.exe"), "changed");
            Check(Verification.Check(root.FullName).StartsWith("2 missing"), "missing and modified files");
            foreach (var extra in new[] { rows[0], rows[0][..66] + "bin/../VERSION" })
            {
                File.WriteAllLines(manifest, rows.Append(extra).Append("END"));
                try { Verification.Check(root.FullName); Check(false, "bad manifest accepted"); }
                catch (InvalidDataException) { Check(true, "bad manifest rejected"); }
            }
        }
        finally { root.Delete(true); }
    }
}
