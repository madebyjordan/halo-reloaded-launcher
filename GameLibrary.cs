using System.Diagnostics;

namespace HaloReloaded;

internal enum Operation { Install, Update, Repair, Prepare, Maps }
internal sealed record Job(Title Title, Operation Mode, string? Source = null, string? Mythic = null, Release? Target = null);
internal sealed record Work(double Fraction, string Detail);

internal sealed partial class GameLibrary(LibraryStore store, IPackages packages, IGameProcess processes,
    AccountServer? accounts = null)
{
    private int busy;
    public LibraryStore Store { get; } = store;
    public Library State => Store.Current;
    public PlayerProfiles Profiles { get; private set; } = store.LoadProfiles();
    public ProfileRecovery Recovery { get; } = new(store);
    public bool Busy => Volatile.Read(ref busy) != 0;
    private static bool Windows => OperatingSystem.IsWindows();

    public void RefreshProfiles() => Profiles = Store.LoadProfiles();

    public async Task ProfileTask(Action<ProfileRecovery, PlayerProfiles, CancellationToken> task, CancellationToken token,
        bool refresh = true)
    {
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("Another task is running.");
        try
        {
            await Task.Run(() => task(Recovery, Profiles, token), token);
            if (refresh) RefreshProfiles();
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    public void SelectProfile(string name)
    {
        if (Busy) throw new InvalidOperationException("Wait for the current task to finish.");
        SelectPlayer(name);
    }

    private void SelectPlayer(string name)
    {
        name = name.Trim();
        if (!PlayerProfiles.ValidName(name))
            throw new InvalidDataException("Start with a letter. Use up to 15 letters, digits and single spaces.");
        name = Profiles.Canonical(name);
        var known = State.KnownProfiles.Append(State.Profile).Append(name)
            .OfType<string>().Where(tag => tag != PlayerProfiles.Default)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var next = State with { Profile = name, KnownProfiles = known };
        if (!Profiles.Names.Contains(name, StringComparer.OrdinalIgnoreCase))
            next = next with { ProfileCreated = new(State.ProfileCreated ?? []) { [name] = DateTimeOffset.UtcNow } };
        Store.Save(next);
        RefreshProfiles();
    }

    public async Task<Release> Latest(Title t, CancellationToken token)
    {
        Store.Platform.Require(t);
        if (State.Offline) throw new InvalidOperationException("Go online to check for updates.");
        return await packages.Find(t, State[t].Beta, null, token);
    }

    public void Link(Title t, string path)
    {
        if (State[t].Install != null || Busy) throw new InvalidOperationException("Remove the current installation first.");
        var game = Store.Link(t, path);
        var slot = Store.LinkedSlot(t, State[t], game) with { Previous = null };
        Store.Save(State.With(t, slot) with { Selected = t.Id });
        RefreshProfiles();
    }

    // A disc folder that was moved or renamed, and that the library can identify by itself, needs no question.
    public string? Reclaim(Title t)
    {
        string? disc = Store.ResolveDisc(t);
        if (disc != null && State[t].Install is { Managed: true } game && disc != game.Disc && !Busy &&
            !Store.IsMac && !Store.NeedsLibraryRecovery && !Recovery.Interrupted)
            Store.Change(t, slot => slot with { Install = game with { Disc = disc }, LastDisc = disc });
        return disc;
    }

    public void Reconnect(Title t, string folder, bool maps)
    {
        if (Busy || Store.NeedsLibraryRecovery || Recovery.Interrupted || Store.IsMac)
            throw new InvalidOperationException("Finish the current operation before changing folders.");
        var game = State[t].Install ?? throw new InvalidOperationException("Install the game first.");
        if (maps)
        {
            if (t != Title.Halo3) throw new InvalidOperationException("Disc 2 maps are for Halo 3.");
            string dlc = GamePaths.FindDlc(folder) ?? (GamePaths.HasMarketplacePackages(folder)
                ? Path.GetFullPath(folder) : throw new InvalidDataException(
                    "Choose a folder with Marketplace packages or all 13 installed odst_mythic maps. For an extracted Disc 2, use Add DLC."));
            game = game with { LinkedPaths = Store.Paths(t, game) with { Dlc = dlc }, Mythic = null };
        }
        else
        {
            string disc = GamePaths.FindDisc(t, folder) ?? t.RequireDisc(folder);
            game = game with { Disc = disc };
        }
        // Let the native readiness check decide whether a rebuild is needed.
        Store.Change(t, slot => slot with { Install = game with { NeedsSetup = false },
            LastDisc = game.Disc, LastMythic = game.Mythic });
        RefreshProfiles();
    }

    public void Remove(Title t)
    {
        Store.Platform.Require(t);
        if (Busy) throw new InvalidOperationException("Wait for the current task to finish.");
        var slot = State[t];
        if (slot.Install is not { } game) return;
        using var macLock = game.Managed ? Store.LockMacGame() : null;
        // A linked install can be the only source of a game's points table.
        // Snapshot each player's unlocks before we lose that path.
        var next = State;
        var tables = new Dictionary<string, Dictionary<int, int>?>();
        foreach (var name in Profiles.Names)
        {
            var player = PlayerProfiles.Discover(Store, State with { Profile = name });
            var record = PlayerRecord.Read(t, player[t], tables);
            if (record.Points != null)
                next = next.WithScore(player.Name, Gamerscore.FromRecords(next, player.Name,
                    new Dictionary<Game, PlayerRecord> { [t.Id] = record }));
        }
        Store.Save(next.With(t, slot with { Install = null, Previous = null }));
        RefreshProfiles();
        InstallTransaction.Retire(t, game);
        if (slot.Previous != null) InstallTransaction.Retire(t, slot.Previous);
    }

    public void Rollback(Title t)
    {
        Store.Platform.Require(t);
        if (Busy) throw new InvalidOperationException("Wait for the current task to finish.");
        var slot = State[t];
        if (slot.Previous is not { } old || slot.Install is not { } active || (!old.Managed && !active.Managed) ||
            !File.Exists(old.Entry)) throw new InvalidOperationException("The previous version is unavailable.");
        using var macLock = Store.LockMacGame();
        Store.Change(t, s => s with
        {
            Install = !old.Managed || !active.Managed ? old :
                old with { Disc = active.Disc, Mythic = active.Mythic, LinkedPaths = active.LinkedPaths, NeedsSetup = false },
            Previous = active
        });
        RefreshProfiles();
    }

    public async Task Run(Job job, Action<Work> progress, CancellationToken token)
    {
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("Another task is running.");
        try
        {
            await Task.Run(() => RunWorker(job, progress, token), token);
            RefreshProfiles();
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    private async Task RunWorker(Job job, Action<Work> progress, CancellationToken token)
    {
        var t = job.Title;
        Store.Platform.Require(t);
        var slot = State[t];
        var installed = slot.Install;
        bool initial = job.Mode == Operation.Install;
        bool update = job.Mode == Operation.Update;
        if (initial != (installed == null)) throw new InvalidOperationException("The installation has changed. Try again.");
        if (Recovery.Interrupted || Store.NeedsLibraryRecovery)
            throw new InvalidOperationException("Finish profile recovery first.");
        if (installed is { Managed: false } && !update)
        {
            if (job.Mode is not (Operation.Prepare or Operation.Repair))
                throw new InvalidOperationException("This installation is managed externally.");
            var disc = job.Source ?? Store.Paths(t, installed).SavedDisc(t, installed);
            bool prepare = t == Title.Odst && job.Mode == Operation.Prepare && disc != null;
            var cmd = Store.IsMac ? MacGame.Launch(installed, Profiles[t], setup: true) :
                prepare ? Command.Prepare(t, installed, t.RequireDisc(disc!), "", Profiles[t]) :
                Command.Maintenance(t, installed, Profiles[t]);
            progress(new(0, prepare ? "Preparing the existing disc" : "Complete setup in the game window"));
            // The external window owns its Cancel and Play buttons. It can be hosting
            // a running game, so cancellation must never kill that process tree.
            var result = await processes.Run(cmd, (f, msg) => progress(new(f, msg)),
                prepare ? token : CancellationToken.None);
            result.RequireSuccess($"Unable to prepare {t.Name}.");
            var paths = Store.Paths(t, installed);
            if (!prepare) disc = paths.SavedDisc(t, installed with { Disc = null }) ?? disc;
            bool needsSetup = !prepare && t == Title.Odst && disc != null && !File.Exists(Path.Combine(paths.Data, "setup.ready"));
            Store.Change(t, s => s with { Install = installed with { NeedsSetup = needsSetup, Disc = disc } });
            progress(new(1, "Ready"));
            return;
        }
        var pathsForGame = Store.Paths(t, installed);
        var source = job.Source ?? (installed == null ? null : Store.ResolveDisc(t) ?? installed.Disc);
        bool iso = !update && source != null && File.Exists(source) && source.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);
        var mythic = job.Mythic ?? (Store.IsMac && !update && pathsForGame.HasMaps ? null : installed?.Mythic);
        string? reuse = null;
        if (!update && !Store.IsMac && t == Title.Halo3 && job.Mythic == null)
        {
            if (pathsForGame.HasMaps && !File.Exists(mythic) && !Directory.Exists(mythic))
                reuse = GamePaths.FindDlc(pathsForGame.Dlc);
            if (reuse != null) mythic = null;
        }
        if (mythic != null && t != Title.Halo3) throw new InvalidDataException("Disc 2 supplies Halo 3 multiplayer maps.");
        if (job.Mode == Operation.Maps && mythic == null) throw new InvalidDataException("Choose an ODST Disc 2 ISO or extracted folder.");
        if (!update && !iso) t.RequireDisc(source ?? "");
        long discBytes = iso ? DiscMedia.Require(source!, t) : 0;
        long mapBytes = 0;
        if (!update && mythic != null)
        {
            if (!Directory.Exists(mythic) && (!File.Exists(mythic) || !mythic.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Choose your ODST Disc 2 ISO or extracted folder again to keep your multiplayer maps.");
            mapBytes = DiscMedia.Require(mythic, t, true);
        }

        bool replace = initial || update || (job.Mode == Operation.Repair && !State.Offline);
        if (replace && State.Offline) throw new InvalidOperationException("Go online to download this game.");
        if (!replace && !File.Exists(installed!.Entry)) throw new IOException("Go online to restore the missing program.");
        string root = State.Root;
        string detail = t.Name;
        int last = -1;
        void Report(double amount, string message)
        {
            // Finer than the percentage on screen, so the bar keeps moving through a long step.
            int step = (int)Math.Clamp(amount * 1000, 0, 1000);
            if (step == last && detail == message) return;
            last = step;
            detail = message;
            progress(new(Math.Clamp(amount, 0, 1), message));
        }
        Report(0, "Checking game files");
        using var macLock = Store.LockMacGame();
        if ((update || job.Mode == Operation.Repair) && State.AutomaticProfileBackups)
        {
            Report(0, "Backing up player profiles");
            Recovery.BeforeMaintenance(t, update ? BackupReason.GameUpdate : BackupReason.GameRepair, token);
        }
        Release? release = null;
        if (replace)
        {
            if (job.Mode == Operation.Repair)
                release = await packages.Find(t, Tag.Parse(installed!.Version)?.IsBeta == true, installed.Version, token);
            else
            {
                try { release = job.Target ?? await Latest(t, token); }
                catch (NoStableMacGame) when (initial && Store.IsMac && !slot.Beta)
                {
                    // A new platform may have betas before its first stable release.
                    // Offer a real, verified listing without changing the user's channel.
                    release = await packages.Find(t, true, null, token);
                    if (Tag.Parse(release.Version)?.Beta >= 0) throw new MacBetaAvailable(release);
                }
            }
            if (release.Title != t || (update && !release.OfferedFor(slot)) ||
                (initial && Tag.Parse(release.Version)?.IsBeta != slot.Beta))
                throw new InvalidOperationException("Check for updates again before installing.");
        }
        token.ThrowIfCancellationRequested();
        // Reserve space for the unpacked program on the library volume and for setup
        // output next to the profiles. The archive remains in staging until activation.
        CheckSpace((root, discBytes + (replace ? 160L << 20 : 0)),
            (update ? Store.Paths(t).Data : pathsForGame.Data, mapBytes + (release?.Size ?? 0) + (update ? 0 : 256L << 20)));
        using var tx = InstallTransaction.Begin(Store, t, root, replace, iso, programOnly: update);
        string program = replace ? tx.ProgramDir : installed!.Directory;
        var next = new Installation(Path.Combine(program, Store.Platform.Entry(t)), release?.Version ?? installed!.Version,
            true, iso ? tx.DiscDir : source, mythic, LinkedPaths: installed?.Managed == false ? pathsForGame : installed?.LinkedPaths);
        if (job.Mythic != null && next.LinkedPaths != null && !Store.IsMac)
            next = next with { LinkedPaths = pathsForGame with { Dlc = Path.Combine(pathsForGame.Data, "launcher-dlc") } };
        if (release != null)
        {
            Report(.01, "Downloading " + t.Name);
            await packages.Fetch(release, tx.Archive, f => Report(.01 + f * (update ? .80 : .05), "Downloading " + t.Name), token);
            Report(update ? .83 : .065, "Opening verified package");
            packages.Unpack(release, tx.Archive, program, Store.Platform, token);
            tx.RecordProgram();
        }

        // The games themselves check the prepared data ABI at Play. A program-only update
        // must remain possible with the original image on a disconnected drive.
        if (!update)
        {
            // Halo 3 builds its shaders after the copy, which takes longer. ODST comes with them.
            double copied = t == Title.Odst ? .90 : .28;
            if (iso)
            {
                Report(.07, "Extracting disc");
                var extract = Store.IsMac ? new Command(MacGame.Tool(program, "xiso"), ["extract", "--progress", source!, tx.DiscDir])
                    : Command.Extract(t, program, source!, tx.DiscDir);
                var extracted = await processes.Run(extract,
                    (f, _) => Report(.07 + (copied - .07) * f, "Extracting disc"), token);
                extracted.RequireSuccess($"Choose a valid {t.Media} image.");
            }
            string folder = t.RequireDisc(next.Disc!);
            if (!Store.IsMac && t == Title.Halo3 && mythic == null && reuse == null && pathsForGame.HasMaps)
                throw new InvalidDataException("Choose your Disc 2 ISO or extracted folder so setup can keep the installed maps.");
            double start = iso ? copied : replace ? .07 : .02;
            var pace = new SetupPace();
            Report(start, "Preparing " + t.Name);
            var setup = Store.IsMac ? MacGame.Launch(next, Profiles[t], tx.Prepared, folder)
                : Command.Prepare(t, next, folder, tx.Prepared, Profiles[t], reuse);
            var result = await processes.Run(setup,
                (f, msg) => Report(start + (.98 - start) * pace.At(f, msg), msg), token);
            result.RequirePrepared(t, tx.Prepared, pathsForGame.Data);
            if (reuse != null)
            {
                string stamp = Path.Combine(tx.Prepared, "shaders", "dlc.txt");
                if (!File.Exists(stamp) || File.ReadAllText(stamp).Trim() != "1")
                    throw new InvalidDataException("Update Halo 3 to reuse installed DLC during setup. Your existing files were kept.");
            }
        }
        token.ThrowIfCancellationRequested();
        Report(.99, "Saving installation");
        tx.Activate(next with { NeedsSetup = update && (installed!.NeedsSetup || next.Disc == null) }, !update);
        Report(1, "Ready");
    }

    private static DriveInfo? Volume(string path, DriveInfo[] drives)
    {
        string canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        return drives.Where(d => canonical.StartsWith(d.Name, Windows
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).MaxBy(d => d.Name.Length);
    }

    // An estimate for the setup screen. It creates nothing, unlike the check that runs before an installation.
    internal static (string Text, bool Enough)? DescribeSpace(string library, long disc, string saves, long data)
    {
        try
        {
            var drives = DriveInfo.GetDrives();
            if (Volume(library, drives) is not { IsReady: true } drive) return null;
            long needed = disc + (Volume(saves, drives)?.Name == drive.Name ? data : 0);
            return DescribeSpace(drive.Name, needed, drive.AvailableFreeSpace);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static (string Text, bool Enough) DescribeSpace(string drive, long needed, long free)
    {
        static string Gb(long bytes) => bytes < 100L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes >> 30:N0} GB";
        return ($"Needs {Gb(needed)}   ·   {Gb(free)} free on {drive}", needed <= free);
    }

    private static void CheckSpace(params (string Path, long Bytes)[] folders)
    {
        var drives = DriveInfo.GetDrives();
        var required = new List<(string Drive, long Bytes)>();
        foreach (var (path, bytes) in folders)
        {
            if (bytes == 0) continue;
            Directory.CreateDirectory(path);
            var drive = Volume(path, drives);
            if (drive != null && drive.IsReady) required.Add((drive.Name, bytes));
        }
        RequireSpace(required, drive => new DriveInfo(drive).AvailableFreeSpace);
    }

    internal static void RequireSpace(IEnumerable<(string Drive, long Bytes)> folders, Func<string, long> available)
    {
        foreach (var volume in folders.GroupBy(f => f.Drive))
        {
            long missing = volume.Sum(f => f.Bytes) - available(volume.Key);
            if (missing > 0)
                throw new IOException($"Free about {Math.Ceiling(missing / 1048576d):N0} more MB on {volume.Key} before installing.");
        }
    }

    public async Task<RunResult> Play(Title t, Action<double>? preparingShaders = null)
    {
        Store.Platform.Require(t);
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("Another task is running.");
        try
        {
            var slot = State[t];
            var game = slot.Install ?? throw new InvalidOperationException("Install this game first.");
            if (game.Managed && !t.ValidDisc(game.Disc) && Store.ResolveDisc(t) is { } recovered)
            {
                game = game with { Disc = recovered };
                Store.Change(t, s => s with { Install = game, LastDisc = recovered });
            }
            if (game.NeedsSetup || (game.Managed && !t.ValidDisc(game.Disc)))
                return new(78, "Select the original disc folder or prepare the game again.");
            RefreshProfiles();
            if (game.Managed && !Store.IsMac) PreparedDisc.Follow(Profiles[t].Paths.Data, game.Disc!);
            await Task.Run(() => Recovery.BeforePlay(Profiles, t));
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                try { await ShareForPlay(t, limit.Token); }
                // A service outage must not lock anyone out of their installed game.
                catch (AccountException e) when (e.Status != System.Net.HttpStatusCode.Unauthorized) { }
                catch (OperationCanceledException) when (limit.IsCancellationRequested) { }
            }
            var command = Store.IsMac ? MacGame.Launch(game, Profiles[t]) : Command.Play(t, game, Profiles[t]);
            var stopwatch = Stopwatch.StartNew();
            var result = await processes.Run(command, (fraction, detail) =>
            {
                if (t != Title.Halo3 || detail != "HALO3_SHADER_REPAIR") return;
                // The bootstrap retries startup once after repairing the shader pack.
                // Do not include setup time in the player's game statistics.
                if (fraction >= 1) stopwatch.Restart();
                else stopwatch.Reset();
                preparingShaders?.Invoke(fraction);
            }, CancellationToken.None);
            stopwatch.Stop();
            if (result.ExitCode == 78)
                Store.Change(t, s => s with { Install = game with { NeedsSetup = true } });
            else if (result.ExitCode == 0)
            {
                Store.Change(t, s => s with { Seconds = s.Seconds + (long)stopwatch.Elapsed.TotalSeconds });
                await Task.Run(() => Recovery.AfterPlay(Profiles, t));
            }
            RefreshProfiles();
            return result;
        }
        finally { Volatile.Write(ref busy, 0); }
    }
}
