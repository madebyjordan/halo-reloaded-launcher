using System.Text.Json;

namespace HaloReloaded;

// Programs are immutable and versioned. Only generated setup output is swapped in
// the stable data folder. A journal covers the gap between renames and library.json.
internal sealed class InstallTransaction : IDisposable
{
    private sealed record Journal(Guid Id, string Root, bool NewProgram, bool NewDisc, bool ProgramOnly = false);
    private readonly LibraryStore store;
    private readonly Title title;
    private readonly Journal job;
    private readonly string work;
    private readonly string data;
    private readonly string journal;
    private readonly string backup;
    private string Moves => Path.Combine(work, "moves.txt");
    public string Prepared => Path.Combine(work, "prepared");
    public string Archive => Path.Combine(work, store.IsMac ? "download.dmg" : "download");
    public string ProgramDir => Owned(job.Root, "games");
    public string DiscDir => Owned(job.Root, "content");
    public Guid Id => job.Id;

    private string Owned(string root, string group) => Path.Combine(root, group, title.Key, "hr-" + Id.ToString("N"));
    private string[] Outputs => store.IsMac
        ? ["default.pe", "disc-path", "shader-preparation", MacGame.ShaderPack, "dlc/odst_mythic"]
        : ["default.pe", "setup.hashes", "launcher.ini", "shaders/abi.txt", "shaders/dlc.txt",
        $"shaders/{title.Key}_shaders.pack", $"shaders/{title.Key}_shaders.pack.tsv",
        "launcher-dlc/source", "launcher-dlc/odst_mythic", "setup.ready"];

    private InstallTransaction(LibraryStore store, Title title, Journal job)
    {
        this.store = store;
        this.title = title;
        this.job = job;
        // Stage program-only downloads in the launcher's own data directory.
        // A linked game may live on an offline or read-only drive.
        data = store.Paths(title, job.ProgramOnly ? null : store.Current[title].Install).Data;
        work = Path.Combine(data, ".work-" + Id.ToString("N"));
        backup = Path.Combine(work, "previous");
        journal = JournalFile(store, title);
    }

    private static string JournalFile(LibraryStore store, Title t) => Path.Combine(store.State, "pending-" + t.Key + ".json");

    public static void Recover(LibraryStore store, Title t)
    {
        if (!File.Exists(JournalFile(store, t))) return;
        using var macLock = store.LockMacGame();
        RecoverLocked(store, t);
    }

    private static void RecoverLocked(LibraryStore store, Title t)
    {
        string path = JournalFile(store, t);
        if (!File.Exists(path)) return;
        var job = JsonSerializer.Deserialize<Journal>(File.ReadAllText(path));
        if (job == null || job.Id == Guid.Empty || !Path.IsPathFullyQualified(job.Root))
            throw new InvalidDataException("Unable to recover the previous setup.");
        new InstallTransaction(store, t, job).Dispose();
    }

    public static InstallTransaction Begin(LibraryStore store, Title title, string root, bool newProgram, bool newDisc,
        bool programOnly = false)
    {
        RecoverLocked(store, title);
        var tx = new InstallTransaction(store, title, new(Guid.NewGuid(), Path.GetFullPath(root), newProgram, newDisc, programOnly));
        if (Directory.Exists(tx.work) || Directory.Exists(tx.ProgramDir) || Directory.Exists(tx.DiscDir))
            throw new IOException("A setup destination already exists.");
        LibraryStore.AtomicText(tx.journal, JsonSerializer.Serialize(tx.job));
        try
        {
            Directory.CreateDirectory(tx.Prepared);
            if (newProgram) Directory.CreateDirectory(tx.ProgramDir);
            if (newDisc) Directory.CreateDirectory(tx.DiscDir);
            var prefs = Path.Combine(tx.data, "launcher.ini");
            if (!programOnly && !store.IsMac && File.Exists(prefs) && new FileInfo(prefs).Length < 256 * 1024)
                File.Copy(prefs, Path.Combine(tx.Prepared, "launcher.ini"));
            return tx;
        }
        catch { tx.Dispose(); throw; }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    private static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }

    public void Activate(Installation game, bool prepared)
    {
        if (prepared)
        {
            string[] moves = Outputs.Where(name => Exists(Path.Combine(Prepared, name))).ToArray();
            bool complete = store.IsMac
                ? moves.Contains(MacGame.ShaderPack) && moves.Contains("shader-preparation") &&
                  game.Disc != null && MacGame.Disc(Prepared) == game.Disc
                : moves.Contains("setup.ready") && (title != Title.Halo3 ||
                  (moves.Contains("shaders/abi.txt") && moves.Contains("shaders/halo3_shaders.pack")));
            if (!complete || !moves.Contains("default.pe"))
                throw new InvalidDataException("Game preparation did not produce all required files.");
            if (title == Title.Halo3 && game.Mythic != null &&
                !(new GamePaths("", "", "", Path.Combine(Prepared, store.IsMac ? "dlc" : "launcher-dlc"))).HasMaps)
                throw new InvalidDataException("The extra multiplayer maps could not be prepared.");
            LibraryStore.AtomicText(Moves, string.Join('\n', moves));
            foreach (var name in moves)
            {
                string target = Path.Combine(data, name);
                if (Exists(target)) Move(target, Path.Combine(backup, name));
                Move(Path.Combine(Prepared, name), target);
            }
        }
        var old = store.Current[title];
        // A repair replaces the same version. There is no reason to go back to the copy that needed it.
        bool repaired = job.NewProgram && old.Install is { Managed: true } was && was.Version == game.Version;
        var previous = job.NewProgram && !repaired ? old.Install : old.Previous;
        var slot = old with { Install = game, Previous = previous, Transaction = Id, LastDisc = game.Disc, LastMythic = game.Mythic };
        if (job.NewProgram)
            slot = slot with { UpdateHistory = old.UpdateHistory
                .Prepend($"{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC   {game.Version}").Take(10).ToArray() };
        store.Save(store.Current.With(title, slot) with { Selected = title.Id });
        if (repaired) Retire(title, old.Install!);
        else if (job.NewProgram && old.Previous != null) Retire(title, old.Previous);
    }

    public void Dispose()
    {
        if (!File.Exists(journal)) return;
        if (store.Current[title].Transaction != Id)
        {
            if (File.Exists(Moves))
            {
                foreach (string name in File.ReadAllLines(Moves).Reverse())
                {
                    if (!Outputs.Contains(name)) throw new InvalidDataException("Invalid setup journal.");
                    string target = Path.Combine(data, name);
                    string next = Path.Combine(Prepared, name);
                    string old = Path.Combine(backup, name);
                    if (!Exists(next) && Exists(target)) Move(target, next);
                    if (Exists(old)) Move(old, target);
                }
                File.Delete(Moves);
            }
            if (job.NewProgram && Directory.Exists(ProgramDir)) Directory.Delete(ProgramDir, true);
            if (job.NewDisc && Directory.Exists(DiscDir)) Directory.Delete(DiscDir, true);
        }
        if (Directory.Exists(work)) Directory.Delete(work, true);
        File.Delete(journal);
    }

    // Retire only known downloaded files. A user may have put saves or media next to them.
    private const string Receipt = ".reloaded-files";

    public void RecordProgram()
    {
        var paths = Directory.EnumerateFiles(ProgramDir, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(ProgramDir, path).Replace('\\', '/')).ToArray();
        if (paths.Any(p => p.Contains('\n') || p.Contains('\r') || p == Receipt))
            throw new InvalidDataException("Unexpected filename in game package.");
        LibraryStore.AtomicText(Path.Combine(ProgramDir, Receipt), title.Key + "\n" + string.Join('\n', paths));
    }

    // Whether part of a downloaded program is gone or changed, for example after a virus scanner removed it.
    public static bool Damaged(Title title, Installation game)
    {
        if (!game.Managed) return false;
        try
        {
            var receipt = Path.Combine(game.Directory, Receipt);
            if (!File.Exists(game.Entry)) return true;
            if (File.Exists(receipt) && File.ReadAllLines(receipt) is { Length: > 1 } names && names[0] == title.Key &&
                names.Skip(1).Any(name => !File.Exists(Packages.Resolve(game.Directory, name)))) return true;
            return File.Exists(Path.Combine(game.Directory, Verification.Manifest)) &&
                Verification.Changed(game.Directory, out _).Count > 0;
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e)) { return false; }
    }

    public static void Retire(Title title, Installation game)
    {
        if (!game.Managed) return;
        string dir = game.Directory;
        var root = new DirectoryInfo(dir);
        if (!root.Name.StartsWith("hr-", StringComparison.Ordinal) || !Guid.TryParseExact(root.Name[3..], "N", out _) ||
            root.Parent?.Name != title.Key || root.Parent.Parent?.Name != "games") return;
        var receipt = Path.Combine(dir, Receipt);
        if (!File.Exists(receipt)) return;
        try
        {
            string[] paths = File.ReadAllLines(receipt);
            if (paths.Length < 2 || paths[0] != title.Key || root.LinkTarget != null) return;
            var directories = new HashSet<string>();
            foreach (var name in paths.Skip(1))
            {
                var path = Packages.Resolve(dir, name);
                var parent = Path.GetDirectoryName(path)!;
                while (parent != dir)
                {
                    if (new DirectoryInfo(parent).LinkTarget != null) return;
                    directories.Add(parent);
                    parent = Path.GetDirectoryName(parent)!;
                }
                if (File.Exists(path)) File.Delete(path);
            }
            File.Delete(receipt);
            foreach (var child in directories.OrderByDescending(d => d.Length).Append(dir))
                if (Directory.Exists(child) && !Directory.EnumerateFileSystemEntries(child).Any()) Directory.Delete(child);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A locked program can be cleaned by its owner later. Never force-delete its tree.
        }
    }
}
