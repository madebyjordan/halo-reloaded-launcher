using System.Buffers;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HaloReloaded;

internal readonly record struct Tag(Version Number, int Beta) : IComparable<Tag>
{
    public bool IsBeta => Beta >= 0;

    public static Tag? Parse(string value)
    {
        var m = Regex.Match(value, @"^v?(\d{1,7}\.\d{1,7}\.\d{1,7}(?:\.\d{1,7})?)(?:-beta\.(\d{1,5}))?\z",
            RegexOptions.CultureInvariant);
        if (!m.Success || !Version.TryParse(m.Groups[1].Value, out var number)) return null;
        return new Tag(new Version(number.Major, number.Minor, number.Build, Math.Max(0, number.Revision)),
            m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : -1);
    }

    public int CompareTo(Tag other)
    {
        int n = Number.CompareTo(other.Number);
        if (n != 0) return n;
        if (Beta == other.Beta) return 0;
        if (Beta < 0 || other.Beta < 0) return Beta < 0 ? 1 : -1;
        return Beta.CompareTo(other.Beta);
    }
}

internal sealed record Release(Title Title, string Version, string Asset, long Size, string? Digest)
{
    public string Url => $"https://github.com/{Title.Repo}/releases/download/{Version}/{Asset}";
    public string Page => $"https://github.com/{Title.Repo}/releases/tag/{Version}";
    public string Notes { get; init; } = "";

    public bool OfferedFor(Slot slot)
    {
        if (slot.Install is not { } game || Tag.Parse(Version) is not { } candidate) return false;
        if (candidate.IsBeta != slot.Beta) return false;
        // A standalone AppImage can lack a readable VERSION. Offer a verified
        // copy explicitly, without assuming it is newer or touching the original.
        if (Tag.Parse(game.Version) is not { } current) return !game.Managed;
        // A branch change can involve an older build. It always requires confirmation.
        return current.IsBeta != slot.Beta || candidate.CompareTo(current) > 0;
    }

    public bool SwitchesBranch(Slot slot) => slot.Install is { } game &&
        Tag.Parse(game.Version) is { } current && current.IsBeta != slot.Beta;
}

internal sealed class NoStableMacGame() : IOException("There is no complete stable Halo 3 release for this Mac yet.");
internal sealed class MacBetaAvailable(Release release) : IOException
{
    internal Release Release { get; } = release;
}

internal interface IPackages
{
    Task<Release> Find(Title title, bool beta, string? exact, CancellationToken token);
    Task Fetch(Release release, string destination, Action<double> report, CancellationToken token);
    void Unpack(Release release, string archive, string program, Target target, CancellationToken token)
    {
        if (target.IsMac())
            MacGame.Install(target, release, archive, program, token);
        else
        {
            Packages.Extract(archive, program, target == Target.Windows, token);
            Packages.Validate(program, release, target == Target.Windows);
        }
    }
}

internal sealed class Releases : IPackages
{
    private static readonly HttpClient Client = new(new HttpClientHandler { MaxAutomaticRedirections = 5 })
    {
        Timeout = TimeSpan.FromMinutes(10),
        DefaultRequestHeaders = { { "User-Agent", "Halo-Reloaded/1.0" } }
    };
    public Task<Release> Find(Title title, bool beta, string? exact, CancellationToken token) =>
        FindFor(title, beta, exact, Platforms.Current, token);

    internal static Task<Release> FindFor(Title title, bool beta, string? exact, bool windows, CancellationToken token)
        => FindFor(title, beta, exact, windows ? Target.Windows : Target.Linux, token);

    internal static async Task<Release> FindFor(Title title, bool beta, string? exact, Target target, CancellationToken token)
    {
        target.Require(title);
        // Repair fetches the installed tag even if the player has picked a different branch since.
        if (exact != null) beta = Tag.Parse(exact)?.IsBeta ?? throw new InvalidDataException("Unknown release version.");
        string endpoint = exact != null ? "/tags/" + exact : beta ? "?per_page=30" : "/latest";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(14));
        var data = await ReadSmall($"https://api.github.com/repos/{title.Repo}/releases{endpoint}", 4 * 1024 * 1024, timeout.Token);
        using var doc = JsonDocument.Parse(data);
        var result = Choose(doc.RootElement, title, beta, target);
        if (exact != null && result.Version != exact) throw new InvalidDataException("The requested version is unavailable.");
        return result;
    }

    internal static Release Choose(JsonElement root, Title title, bool beta, bool windows)
        => Choose(root, title, beta, windows ? Target.Windows : Target.Linux);

    internal static Release Choose(JsonElement root, Title title, bool beta, Target target)
    {
        target.Require(title);
        Release? best = null;
        Tag? bestTag = null;
        IEnumerable<JsonElement> rows = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray() : [root];
        foreach (var r in rows)
        {
            if (r.GetProperty("draft").GetBoolean()) continue;
            string version = r.GetProperty("tag_name").GetString() ?? "";
            if (Tag.Parse(version) is not { } tag || tag.IsBeta != beta ||
                r.GetProperty("prerelease").GetBoolean() != beta) continue;
            if (bestTag.HasValue && tag.CompareTo(bestTag.Value) <= 0) continue;
            string name = target.GameAsset(title, version);
            var assets = r.GetProperty("assets").EnumerateArray();
            var file = assets.FirstOrDefault(a => a.GetProperty("name").GetString() == name);
            if (file.ValueKind != JsonValueKind.Object ||
                !assets.Any(a => a.GetProperty("name").GetString() == name + ".sha256")) continue;
            long size = file.GetProperty("size").GetInt64();
            if (size <= 0 || size > 512 * 1024 * 1024) continue;
            best = new(title, version, name, size, file.TryGetProperty("digest", out var d) ? d.GetString() : null)
                { Notes = r.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "" };
            bestTag = tag;
        }
        if (best == null && target.IsMac() && !beta) throw new NoStableMacGame();
        return best ?? throw new InvalidDataException(
            $"No {(beta ? "Beta" : "Stable")} build of {title.Name} is available for this platform.");
    }

    internal static async Task<byte[]> ReadSmall(string url, int limit, CancellationToken token)
    {
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(limit).WaitAsync(token);
        return await response.Content.ReadAsByteArrayAsync(token);
    }

    public async Task Fetch(Release release, string destination, Action<double> report, CancellationToken token)
    {
        var text = System.Text.Encoding.ASCII.GetString(await ReadSmall(release.Url + ".sha256", 4096, token));
        string[] parts = text.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is not (1 or 2) || (parts.Length == 2 && parts[1].TrimStart('*') != release.Asset) ||
            !Regex.IsMatch(parts[0], @"\A[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("Unrecognized package checksum.");
        if (!string.IsNullOrEmpty(release.Digest) &&
            !release.Digest.Equals("sha256:" + parts[0], StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The release file and its checksum disagree.");
        await FetchVerified(release.Url, destination, release.Size, parts[0], report, token);
    }

    internal static async Task FetchVerified(string url, string destination, long size, string digest,
        Action<double> report, CancellationToken token)
    {
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != size)
            throw new InvalidDataException("The release size changed. Try again later.");
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        await CopyVerified(source, file, size, digest, report, token);
    }

    internal static async Task CopyVerified(Stream source, Stream file, long size, string digest,
        Action<double> report, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long total = 0;
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
            while (true)
            {
                stall.CancelAfter(TimeSpan.FromSeconds(45));
                int count = await source.ReadAsync(buf.AsMemory(0, 65536), stall.Token);
                if (count == 0) break;
                total += count;
                if (total > size) throw new InvalidDataException("The download is larger than expected.");
                hash.AppendData(buf, 0, count);
                await file.WriteAsync(buf.AsMemory(0, count), token);
                report((double)total / size);
            }
            if (total != size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download did not match its SHA-256 checksum. Try downloading it again.");
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }
}

// Only consumes a verified archive inside a new, private version directory.
internal static class Packages
{
    internal static string Resolve(string root, string name)
    {
        if (name.StartsWith('/') || name.Contains('\\') || name.Contains(':') || name.Split('/').Any(s => s == ".."))
            throw new InvalidDataException("Unsafe archive path.");
        string file = Path.GetFullPath(name, root);
        if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("Archive entry outside the package.");
        return file;
    }

    public static void Extract(string archive, string dir, bool windows, CancellationToken token)
    {
        long remaining = 768L * 1024 * 1024;
        int entries = 0;
        void Write(string name, long size, Stream? input, bool executable)
        {
            token.ThrowIfCancellationRequested();
            if (size < 0 || size > remaining || ++entries > 10000)
                throw new InvalidDataException("Unexpected package size.");
            remaining -= size;
            var path = Resolve(dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (input != null) input.CopyTo(output, 65536);
                if (output.Length != size) throw new EndOfStreamException("Incomplete package entry.");
            }
            if (executable && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        if (windows)
        {
            using var zip = ZipFile.OpenRead(archive);
            foreach (var entry in zip.Entries)
            {
                if (entry.Name.Length == 0) continue;
                using var input = entry.Open();
                Write(entry.FullName, entry.Length, input, false);
            }
        }
        else
        {
            using var source = File.OpenRead(archive);
            using var gzip = new GZipStream(source, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            while (tar.GetNextEntry() is { } entry)
            {
                if (entry.EntryType == TarEntryType.Directory) continue;
                // AppDir's decorative .DirIcon symlink is unnecessary in the managed library.
                if (entry.EntryType == TarEntryType.SymbolicLink && (entry.Name is "./.DirIcon" or ".DirIcon")) continue;
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                    throw new InvalidDataException($"Unsupported package entry {entry.Name}.");
                Write(entry.Name, entry.Length, entry.DataStream, (entry.Mode & UnixFileMode.UserExecute) != 0);
            }
        }
    }

    internal static void Validate(string dir, Release release, bool win)
    {
        var t = release.Title;
        var share = win ? dir : Path.Combine(dir, "usr", "share", t.UnixName);
        var bin = win ? Path.Combine(dir, "bin") : Path.Combine(dir, "usr", "bin");
        void Require(string file)
        {
            if (!File.Exists(file) || new FileInfo(file).Length == 0)
                throw new InvalidDataException("The package is missing " + Path.GetFileName(file) + ".");
        }
        Require(Path.Combine(dir, t.EntryName(win)));
        if (!win) Require(Path.Combine(bin, t.UnixName + "-launcher"));
        var tools = new List<string> { t.UnixName, "xiso", "xex2pe", "shaderpack" };
        if (t == Title.Halo3) tools.Add("extract-odst-dlc");
        foreach (string tool in tools) Require(Path.Combine(bin, win ? tool + ".exe" : tool));
        var version = Path.Combine(share, "VERSION");
        Require(version);
        if (new FileInfo(version).Length > 128 || File.ReadAllText(version).Trim() != release.Version)
            throw new InvalidDataException("The package version does not match the selected release.");
        string manifest = Path.Combine(dir, "recomplauncher.json");
        Require(manifest);
        if (new FileInfo(manifest).Length > 512 * 1024) throw new InvalidDataException("Invalid game manifest.");
        using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
        if (doc.RootElement.GetProperty("repo").GetString() != t.Repo ||
            !doc.RootElement.GetProperty("inputs")[0].GetProperty("check").GetProperty("ids")
                .EnumerateArray().Any(id => id.GetString() == t.TitleId))
            throw new InvalidDataException($"Expected a {t.Name} package.");
    }
}
