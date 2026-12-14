using System.Diagnostics;
using System.Buffers.Binary;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace HaloReloaded;

// Both disk images use the Finder convention of an app next to an Applications
// symlink. Only the expected app is copied. Never traverse or copy the volume.
internal static class MacBundles
{
    internal static string Run(string tool, params string[] arguments)
    {
        var info = new ProcessStartInfo(tool)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, CreateNoWindow = true
        };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        using var child = Process.Start(info) ?? throw new IOException("Could not start " + Path.GetFileName(tool));
        child.StandardInput.Close();
        var output = child.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(120000))
        {
            child.Kill(true);
            throw new IOException($"{Path.GetFileName(tool)} timed out.");
        }
        string text = output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult();
        if (child.ExitCode != 0)
            throw new InvalidDataException($"{Path.GetFileName(tool)} failed. " + text[..Math.Min(350, text.Length)].Trim());
        return text;
    }

    internal static Dictionary<string, string> Info(string bundle)
    {
        string file = Path.Combine(bundle, "Contents", "Info.plist");
        if (!File.Exists(file) || new FileInfo(file).Length > 128 * 1024 || new DirectoryInfo(bundle).LinkTarget != null)
            throw new InvalidDataException("Choose a Halo Reloaded application bundle.");
        try
        {
            // Our released bundles contain XML plists. PlistBuddy can also convert
            // a binary plist on disk, so accept the latter on macOS via plutil.
            using var stream = File.OpenRead(file);
            string? xml = stream.ReadByte() == 'b' && OperatingSystem.IsMacOS()
                ? Run("/usr/bin/plutil", "-convert", "xml1", "-o", "-", file) : null;
            stream.Position = 0;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null,
                MaxCharactersInDocument = 256 * 1024 };
            using var reader = xml == null ? XmlReader.Create(stream, settings) : XmlReader.Create(new StringReader(xml), settings);
            var items = XDocument.Load(reader).Root?.Element("dict")?.Elements().ToArray() ?? [];
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < items.Length; i += 2)
            {
                if (i + 1 >= items.Length || items[i].Name != "key" ||
                    !result.TryAdd(items[i].Value, items[i + 1].Value))
                    throw new InvalidDataException("Invalid Mac application metadata.");
            }
            return result;
        }
        catch (XmlException error) { throw new InvalidDataException("Invalid application property list.", error); }
    }

    internal static string Version(Dictionary<string, string> info, string id, string executable)
    {
        string number = info.GetValueOrDefault("CFBundleShortVersionString", "");
        string release = info.GetValueOrDefault("Halo3ReleaseVersion", "v" + number);
        if (info.GetValueOrDefault("CFBundleIdentifier") != id || info.GetValueOrDefault("CFBundleExecutable") != executable ||
            info.GetValueOrDefault("CFBundlePackageType") != "APPL" || info.ContainsKey("Halo3PlaytestProfile") ||
            !Regex.IsMatch(number, @"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
            Tag.Parse(release) == null || release.Split('-')[0] != "v" + number)
            throw new InvalidDataException("Unexpected application or version. Choose a released Mac app.");
        return release;
    }

    internal static void VerifySignature(string app, string arch, bool downloaded = true)
    {
        string host = Environment.ProcessPath ?? throw new IOException("Unable to locate Halo Reloaded.");
        var options = new List<string> { "--verify", "--deep", "--strict", "--all-architectures" };
        // Pin public updates to the Developer ID team of the running launcher.
        // Local ad-hoc builds have no team and still require a valid code seal.
        if (downloaded && MacLauncher.BundlePath(host) != null)
        {
            string signature = Run("/usr/bin/codesign", "--display", "--verbose=4", host);
            var team = Regex.Match(signature, @"(?m)^TeamIdentifier=([A-Z0-9]{10})\r?$");
            if (team.Success)
                options.Add("-R=anchor apple generic and certificate leaf[subject.OU] = \"" + team.Groups[1].Value + "\"");
            else if (!signature.Contains("Signature=adhoc", StringComparison.Ordinal))
                throw new InvalidDataException("Unable to verify the launcher signing team.");
        }
        Run("/usr/bin/codesign", [.. options, app]);
        string exe = Info(app)["CFBundleExecutable"];
        if (!HasSlice(Path.Combine(app, "Contents", "MacOS", exe), arch))
            throw new InvalidDataException("The app does not include the requested processor.");
    }

    // lipo is part of the developer tools. Players only need macOS.
    internal static bool HasSlice(string file, string arch)
    {
        uint cpu = arch switch { "arm64" => 0x0100000c, "x86_64" => 0x01000007, _ => 0 };
        using var input = File.OpenRead(file);
        Span<byte> header = stackalloc byte[8];
        if (cpu == 0 || input.Length < 8) return false;
        input.ReadExactly(header);
        uint magic = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (magic == 0xcffaedfe) return BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == cpu;
        if (magic is not (0xcafebabe or 0xcafebabf)) return false;
        int stride = magic == 0xcafebabe ? 20 : 32;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        if (count > 32 || input.Length < 8 + count * stride) return false;
        for (int i = 0; i < count; i++)
        {
            input.Position = 8 + i * stride;
            input.ReadExactly(header);
            if (BinaryPrimitives.ReadUInt32BigEndian(header) == cpu) return true;
        }
        return false;
    }

    internal static void CopyImage(string image, string destination, Action<string> validate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("The app destination is in use.");
        string mount = Directory.CreateTempSubdirectory("halo-dmg-").FullName;
        bool attached = false;
        try
        {
            Run("/usr/bin/hdiutil", "attach", "-readonly", "-nobrowse", "-noautoopen", "-mountpoint", mount, image);
            attached = true;
            token.ThrowIfCancellationRequested();
            string source = Path.Combine(mount, Path.GetFileName(destination));
            validate(source);
            token.ThrowIfCancellationRequested();
            Run("/usr/bin/ditto", source, destination);
            validate(destination);
            token.ThrowIfCancellationRequested();
        }
        finally
        {
            if (attached) Run("/usr/bin/hdiutil", "detach", mount);
            // Never recursively remove a mount point, even after an attach error.
            if (Directory.Exists(mount) && !Directory.EnumerateFileSystemEntries(mount).Any())
                Directory.Delete(mount);
        }
    }
}
