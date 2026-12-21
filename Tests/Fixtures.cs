using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace HaloReloaded.Tests;

internal sealed class Temporary : IDisposable
{
    public string Root { get; } = TempRoot();
    private static string TempRoot()
    {
        string path = Directory.CreateTempSubdirectory("HaloReloaded-tests-").FullName;
        // Resolve the system /var alias once. Production recovery correctly
        // refuses symlinked folders supplied as player data.
        return OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal)
            ? "/private" + path : path;
    }
    public string Folder(params string[] names) => Directory.CreateDirectory(Path.Combine([Root, .. names])).FullName;
    public void Dispose() => Directory.Delete(Root, true);
}

internal sealed class Fixtures : IPackages, IGameProcess
{
    public string Version = "v1.0.0";
    public string? BetaVersion;
    public TaskCompletionSource<Release>? DelayedLookup;
    public List<(Game Game, bool Beta, string? Exact)> Lookups { get; } = new();
    public List<Command> Called { get; } = new();
    public int Exit;
    public string ExitMessage = "";
    public Action? Playing;
    public bool FailNext;
    public bool InvalidPackage;
    public bool Pause;
    public string Notes = "";
    public Action<double, string>? Live;
    public Title? PauseOnly;
    public bool PauseUpdate;
    public TaskCompletionSource<bool> ResumeDownload = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static void Write(string root, string path, string value = "sample")
    {
        string destination = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllText(destination, value);
    }

    public static string Disc(string folder, Title t)
    {
        Write(folder, "default.xex");
        Write(folder, "maps/" + t.Map);
        return folder;
    }

    // Synthetic directory tables only. No retail executable or map content.
    public static void Image(string path, DiscKind kind)
    {
        var bytes = new byte[36 * 2048];
        void Entry(int at, string name, bool next, bool directory = false)
        {
            if (next) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(
                bytes.AsSpan(at + 2), (ushort)((at % 2048 + 64) / 4));
            bytes[at + 4] = 34;
            bytes[at + 9] = 8;
            bytes[at + 12] = directory ? (byte)16 : (byte)0;
            bytes[at + 13] = (byte)name.Length;
            Encoding.ASCII.GetBytes(name).CopyTo(bytes, at + 14);
        }
        int header = 32 * 2048;
        "MICROSOFT*XBOX*MEDIA"u8.CopyTo(bytes.AsSpan(header));
        bytes[header + 20] = 33;
        bytes[header + 25] = 8;
        Entry(33 * 2048, "default.xex", true);
        Entry(33 * 2048 + 64, "maps", false, true);
        if (kind == DiscKind.Mythic)
        {
            for (int i = 0; i < DiscMedia.ExtraMaps.Length; i++)
                Entry(34 * 2048 + 64 * i, DiscMedia.ExtraMaps[i], i < DiscMedia.ExtraMaps.Length - 1);
        }
        else Entry(34 * 2048, kind == DiscKind.Halo3 ? Title.Halo3.Map : Title.Odst.Map, false);
        File.WriteAllBytes(path, bytes);
    }

    public Task<Release> Find(Title title, bool beta, string? exact, CancellationToken token)
    {
        Lookups.Add((title.Id, beta, exact));
        if (DelayedLookup is { } lookup)
        {
            DelayedLookup = null;
            return lookup.Task;
        }
        string v = exact ?? (beta ? BetaVersion : null) ?? Version;
        return Task.FromResult(new Release(title, v, title.Asset(v, OperatingSystem.IsWindows()), 1024, null) { Notes = Notes });
    }

    public static Dictionary<string, string> Files(Title t, string version, bool win)
    {
        string share = win ? "" : "usr/share/" + t.UnixName + "/";
        string bin = win ? "bin/" : "usr/bin/";
        string ext = win ? ".exe" : "";
        var files = new Dictionary<string, string>
        {
            [share + "VERSION"] = version, [share + "SHADER_ABI"] = "1", [t.EntryName(win)] = "placeholder",
            ["recomplauncher.json"] = JsonSerializer.Serialize(new { repo = t.Repo, inputs = new[] {
                new { check = new { ids = new[] { t.TitleId } } } } })
        };
        foreach (var name in new[] { "xiso", "xex2pe", "shaderpack", t.UnixName })
            files[bin + name + ext] = "placeholder";
        if (!win) files[bin + t.UnixName + "-launcher"] = "placeholder";
        if (t == Title.Halo3) files[bin + "extract-odst-dlc" + ext] = "placeholder";
        return files;
    }

    public static void Package(string path, Dictionary<string, string> files, bool win)
    {
        if (win)
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (name, data) in files)
            {
                using var output = zip.CreateEntry(name).Open();
                output.Write(Encoding.UTF8.GetBytes(data));
            }
        }
        else
        {
            using var dest = File.Create(path);
            using var gzip = new GZipStream(dest, CompressionLevel.Fastest);
            using var tar = new TarWriter(gzip);
            foreach (var (name, data) in files)
            {
                using var content = new MemoryStream(Encoding.UTF8.GetBytes(data));
                var entry = new GnuTarEntry(TarEntryType.RegularFile, "./" + name) { DataStream = content };
                entry.Mode |= UnixFileMode.UserExecute;
                tar.WriteEntry(entry);
            }
        }
    }

    public async Task Fetch(Release release, string destination, Action<double> report, CancellationToken token)
    {
        bool win = OperatingSystem.IsWindows();
        var files = Files(release.Title, InvalidPackage ? "v99.0.0" : release.Version, win);
        Package(destination, files, win);
        if (PauseUpdate)
        {
            report(.638);
            await ResumeDownload.Task.WaitAsync(token);
        }
        report(1);
    }

    public async Task<RunResult> Run(Command command, Action<double, string>? progress, CancellationToken token)
    {
        Called.Add(command);
        token.ThrowIfCancellationRequested();
        var title = command.Program.Contains("odst", StringComparison.OrdinalIgnoreCase) ? Title.Odst : Title.Halo3;
        if (command.Arguments[0] == "extract") Disc(command.Arguments[3], title);
        if (command.Arguments[0] == "--prepare")
        {
            progress?.Invoke(.681, "Preparing");
            Live = progress;
            if (Pause && (PauseOnly == null || PauseOnly == title)) await Continue.Task.WaitAsync(token);
            if (FailNext)
            {
                FailNext = false;
                if (command.ManagedData != null) Write(command.ManagedData, "setup.log", "details");
                return new(1, "No files committed");
            }
            if (command.ManagedData != null)
            {
                string data = command.ManagedData;
                Write(data, "default.pe", Version);
                Write(data, "setup.ready", "1");
                if (title == Title.Halo3)
                {
                    Write(data, "shaders/halo3_shaders.pack", Version);
                    Write(data, "shaders/abi.txt", "1");
                    if (command.Arguments.Contains("--dlc")) Write(data, "shaders/dlc.txt", "1");
                    if (command.Arguments.Any(arg => arg.StartsWith("--odst-dlc=")))
                    {
                        foreach (string map in DiscMedia.ExtraMaps) Write(data, "launcher-dlc/odst_mythic/" + map);
                        Write(data, "launcher-dlc/source");
                    }
                }
            }
        }
        if (command.Arguments[0] == "--play" && title == Title.Halo3 && ShaderRepair)
        {
            progress?.Invoke(.1, "Unrelated output");
            progress?.Invoke(.25, "HALO3_SHADER_REPAIR");
            progress?.Invoke(1, "HALO3_SHADER_REPAIR");
        }
        if (command.Arguments[0] == "--play") Playing?.Invoke();
        return command.Arguments[0] == "--play" ? new(Exit, ExitMessage) : new(0, "");
    }
    internal bool ShaderRepair { get; set; }
}
