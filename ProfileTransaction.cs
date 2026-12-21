using System.Text;
using System.Text.Json;

namespace HaloReloaded;

// Keep the exact originals locally, including damaged files that cannot go in a
// portable backup. No archive-supplied path is ever used as a write destination.
internal sealed class ProfileTransaction : IDisposable
{
    // Before is null for a new file, and After for one that is removed.
    private sealed record Change(Game Game, string Id, string Name, string Target, string? Before, string? After,
        bool Held = false);
    private sealed record Journal(Guid Id, string? Player, string[] Known, PlayerLocation[] History, Change[] Changes,
        string Affected, Game[] Titles, Gamerscore? PriorScore = null, Gamerscore? AppliedScore = null);
    private sealed record UndoSummary(string Affected);
    private const int JournalLimit = 4 * 1024 * 1024;
    private readonly LibraryStore store;
    private readonly Guid id = Guid.NewGuid();
    private readonly string folder;
    private readonly List<Change> changes = [];
    private readonly HashSet<string> targets = new(ProfileFiles.Paths);
    private int counter;
    private bool keep;
    private static string Pending(LibraryStore store) => Path.Combine(store.RecoveryFolder, "profile-pending.json");
    private static string Undo(LibraryStore store) => Path.Combine(store.RecoveryFolder, "profile-undo.json");
    private static string Folder(LibraryStore store, Guid id) => Path.Combine(store.RecoveryFolder, "edit-" + id.ToString("N"));
    private static string Original(string folder, int index) => Path.Combine(folder, index + ".original");
    // In a sync's folder until its files start to be replaced: until then nothing in it is needed.
    private static string Unused(string folder) => Path.Combine(folder, "sync.tmp");
    private string Incoming(int index) => Path.Combine(folder, index + ".incoming");
    internal static bool Interrupted(LibraryStore store) => File.Exists(Pending(store));
    internal static bool HasUndo(LibraryStore store) => File.Exists(Undo(store));

    internal static string UndoPlayer(LibraryStore store)
    {
        var summary = JsonSerializer.Deserialize<UndoSummary>(ProfileFiles.Small(Undo(store), JournalLimit));
        if (summary == null || !PlayerProfiles.ValidName(summary.Affected))
            throw new InvalidDataException("The undo record is unreadable. Choose a backup instead.");
        return summary.Affected;
    }

    // The current files changed outside the launcher. On explicit confirmation,
    // preserve the journal and originals for support without overwriting either copy.
    internal static void SetAside(LibraryStore store)
    {
        ProfileFiles.CheckPath(Pending(store), true);
        File.Move(Pending(store), Path.Combine(store.RecoveryFolder, $"unresolved-{Guid.NewGuid():N}.json"));
    }

    public ProfileTransaction(LibraryStore store, bool sync = false)
    {
        this.store = store;
        if (store.NeedsLibraryRecovery || Interrupted(store)) throw new IOException("Finish the interrupted recovery first.");
        folder = Folder(store, id);
        ProfileFiles.CheckPath(folder, true);
        Directory.CreateDirectory(folder);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead |
            UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (sync) File.WriteAllBytes(Unused(folder), []);
    }

    internal static void ClearSync(LibraryStore store)
    {
        if (Interrupted(store) || !Directory.Exists(store.RecoveryFolder)) return;
        try
        {
            foreach (string folder in Directory.GetDirectories(store.RecoveryFolder, "edit-*"))
                if (File.Exists(Unused(folder))) Cleanup(folder);
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e)) { }
    }

    public string Scratch() => Path.Combine(folder, (counter++) + ".scratch");

    public void Text(Title game, GameProfile player, string name, string text)
    {
        string source = Scratch();
        File.WriteAllText(source, text, new UTF8Encoding(false));
        Add(game, player, name, source);
    }

    // A last-resort repair only renames damaged native records. Keep them next
    // to the original path even when an unrelated operation replaces Undo.
    private static string HeldPath(Change change, Guid transaction) => change.Target + $".held-{transaction:N}";

    internal void Hold(Title title, GameProfile player, string name)
    {
        if (!ProfileFiles.CanSetAside(name)) throw new InvalidDataException("Choose a backup to restore this file.");
        string target = ProfileFiles.Target(title, player, name);
        ProfileFiles.CheckPath(target, true);
        if (!targets.Add(target) || !File.Exists(target) || new FileInfo(target).Length > ProfileFiles.MaxFile) throw Changed();
        string digest = ProfileFiles.Digest(target);
        changes.Add(new(title.Id, player.Xuid, name, target, digest, digest, true));
    }

    public void Add(Title game, GameProfile player, string name, string source,
        IReadOnlyDictionary<SavedFile, string?>? reviewed = null, SavedFile? record = null)
    {
        string target = ProfileFiles.Target(game, player, name);
        if (ProfileFiles.Paths.Equals(target, source)) return;
        ProfileFiles.CheckPath(target, true);
        ProfileFiles.CheckPath(source);
        int index = changes.Count;
        string? original = null;
        if (File.Exists(target))
        {
            if (new FileInfo(target).Length > ProfileFiles.MaxFile) throw new IOException("A profile file is too large to restore safely.");
            original = ProfileFiles.Digest(target);
        }
        if (reviewed != null && (record == null || !reviewed.TryGetValue(record, out var expected) || expected != original))
            throw new IOException("Local progress changed after the preview. Import again to review the latest files.");
        if (new FileInfo(source).Length > ProfileFiles.MaxFile) throw new IOException("The incoming save is too large.");
        string next = ProfileFiles.Digest(source);
        if (next == original) return;
        if (!targets.Add(target))
        {
            if (changes.Any(x => ProfileFiles.Paths.Equals(x.Target, target) && x.After == next)) return;
            throw new InvalidDataException("The two games have conflicting changes to a shared file. Restore one game at a time.");
        }
        if (original != null) Keep(target, index, original);
        Copy(source, Incoming(index), next);
        changes.Add(new(game.Id, player.Xuid, name, target, original, next));
    }

    internal void Remove(Title title, GameProfile player, string name)
    {
        string target = ProfileFiles.Target(title, player, name);
        ProfileFiles.CheckPath(target, true);
        if (!File.Exists(target)) return;
        if (!targets.Add(target) || new FileInfo(target).Length > ProfileFiles.MaxFile) throw Changed();
        string original = ProfileFiles.Digest(target);
        Keep(target, changes.Count, original);
        changes.Add(new(title.Id, player.Xuid, name, target, original, null));
    }

    // With its date, which says when it was last played.
    private void Keep(string target, int index, string expected)
    {
        Copy(target, Original(folder, index), expected);
        File.SetLastWriteTimeUtc(Original(folder, index), File.GetLastWriteTimeUtc(target));
    }

    private static void Delete(string target, string? expected)
    {
        ProfileFiles.CheckPath(target, true);
        if (Existing(target) != expected) throw Changed();
        File.Delete(target);
    }

    private static void Copy(string source, string destination, string expected)
    {
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            input.CopyTo(output, 65536);
            output.Flush(true);
        }
        if (ProfileFiles.Digest(destination) != expected) throw new IOException("A save changed during recovery. Close both games and try again.");
    }

    private static string Partial(string target, Guid transaction) => $"{target}.{transaction:N}.tmp";

    private static void Replace(Guid transaction, string source, string target, string hash, string? expected, bool date = false)
    {
        ProfileFiles.CheckPath(target, true);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string temp = Partial(target, transaction);
        try
        {
            Copy(source, temp, hash);
            if (date) File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(source));
            if (Existing(target) != expected) throw Changed();
            File.Move(temp, target, expected != null);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string? Existing(string path) => File.Exists(path) ? ProfileFiles.Digest(path) : null;
    private static IOException Changed() => new("A file has changed since the repair. Newer progress was left untouched. Review the available backups.");

    public void Commit(Func<Library> result, CancellationToken token, Action<int>? afterWrite = null,
        string? affected = null, Game[]? titles = null, Gamerscore? scores = null, bool undo = true)
    {
        using var macLock = store.LockMacGame();
        var state = store.Current;
        var player = affected ?? state.Profile ?? PlayerProfiles.Default;
        var journal = new Journal(id, state.Profile, state.KnownProfiles, state.Players, changes.ToArray(),
            player, titles ?? changes.Select(c => c.Game).Distinct().ToArray(),
            scores == null ? null : state.Score(player), scores);
        token.ThrowIfCancellationRequested();
        Journal? previous = null;
        if (HasUndo(store))
        {
            try { previous = Read(store, Undo(store)); }
            catch (Exception e) when (ProfileFiles.FileProblem(e)) { /* Never follow an invalid cleanup record. */ }
        }
        string json = JsonSerializer.Serialize(journal);
        if (Encoding.UTF8.GetByteCount(json) > JournalLimit)
            throw new InvalidDataException("Too many long file names for a safe recovery. Restore one game at a time.");
        File.Delete(Unused(folder));
        LibraryStore.AtomicText(Pending(store), json);
        keep = true;
        try
        {
            for (int i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                if (change.Held)
                {
                    ProfileFiles.CheckPath(change.Target, true);
                    if (Existing(change.Target) != change.Before) throw Changed();
                    File.Move(change.Target, HeldPath(change, id));
                }
                else if (change.After == null) Delete(change.Target, change.Before);
                else Replace(id, Incoming(i), change.Target, change.After, change.Before);
                afterWrite?.Invoke(i);
            }
            var next = result();
            store.Save(scores == null ? next : next.WithScore(player, scores));
            if (undo) File.Move(Pending(store), Undo(store), true);
            else File.Delete(Pending(store));
        }
        catch
        {
            RecoverLocked(store);
            throw;
        }
        if (undo && previous != null && previous.Id != id) Cleanup(Folder(store, previous.Id));
        // A removed save leaves no empty folder for the game to find.
        foreach (var change in changes.Where(c => c.After == null && c.Name.Split('/').Length > 3))
        {
            try { Directory.Delete(Path.GetDirectoryName(change.Target)!); }
            catch (Exception e) when (ProfileFiles.FileProblem(e)) { }
        }
        // Keep only the originals needed for a single undo.
        Cleanup(folder, originals: !undo);
    }

    private static Journal Read(LibraryStore store, string file)
    {
        var journal = JsonSerializer.Deserialize<Journal>(ProfileFiles.Small(file, JournalLimit))
            ?? throw new InvalidDataException("Invalid profile recovery record.");
        if (journal.Id == Guid.Empty || journal.Changes is not { Length: <= ProfileFiles.MaxFiles + 8 }
            || journal.History is not { Length: <= 96 } || journal.Known == null ||
            !PlayerProfiles.ValidName(journal.Affected) || journal.Titles is not { Length: 1 or 2 } ||
            journal.Titles.Any(t => !Enum.IsDefined(t)) ||
            journal.PriorScore?.Valid == false || journal.AppliedScore?.Valid == false ||
            (journal.Player != null && !PlayerProfiles.ValidName(journal.Player)) ||
            journal.Known.Any(x => !PlayerProfiles.ValidName(x)) ||
            journal.History.Any(x => x == null || !ProfileFiles.ValidId(x.Id) || !PlayerProfiles.ValidName(x.Name)
                || !Enum.IsDefined(x.Game) || !Path.IsPathFullyQualified(x.Data) || !Path.IsPathFullyQualified(x.Profiles)))
            throw new InvalidDataException("Invalid profile recovery record.");
        foreach (var change in journal.Changes)
        {
            if (change == null || string.IsNullOrEmpty(change.Name) || string.IsNullOrEmpty(change.Target) ||
                !journal.Titles.Contains(change.Game) || !ProfileFiles.ValidId(change.Id) ||
                (change.Before ?? change.After) == null || change.After != null && !ProfileFiles.Hash(change.After) ||
                change.Before != null && !ProfileFiles.Hash(change.Before) ||
                change.Held && (!ProfileFiles.CanSetAside(change.Name) || change.Before != change.After) ||
                !change.Held && change.Name.EndsWith(".corrupt", StringComparison.Ordinal))
                throw new InvalidDataException("Invalid profile change record.");
            var title = Title.For(change.Game);
            var paths = store.Paths(title, store.Current[title].Install);
            bool Matches(GamePaths p) => ProfileFiles.Paths.Equals(change.Target,
                ProfileFiles.Target(title, new("", change.Id, p), change.Name));
            if (!Matches(paths) && !(title == Title.Odst && store.Current[title].Install is not { Managed: false }
                && Matches(paths with { Profiles = Path.Combine(paths.Data, "profiles") })))
                throw new InvalidDataException("The game location has changed. Restore a backup into the current installation.");
            ProfileFiles.CheckPath(change.Target, true);
        }
        return journal;
    }

    public static void UndoLast(LibraryStore store, string player, Action backup)
    {
        using var macLock = store.LockMacGame();
        if (Interrupted(store)) throw new InvalidOperationException("Recover the interrupted repair first.");
        var record = Read(store, Undo(store));
        if (record.Affected != player || PlayerProfiles.Discover(store).Name != player)
            throw new IOException("Switch to " + record.Affected + " before undoing this recovery.");
        VerifyRollback(store, record, true);
        backup();
        File.Move(Undo(store), Pending(store));
        // A choice made now, so the files count as new.
        RecoverLocked(store, dates: false);
    }

    private static void VerifyRollback(LibraryStore store, Journal record, bool strict)
    {
        for (int i = 0; i < record.Changes.Length; i++)
        {
            var change = record.Changes[i];
            var current = Existing(change.Target);
            if (change.Held)
            {
                var aside = HeldPath(change, record.Id);
                ProfileFiles.CheckPath(aside, true);
                if (current == null && Existing(aside) == change.Before) continue;
                if (!strict && current == change.Before && !File.Exists(aside)) continue;
                throw Changed();
            }
            if (current != change.After && (strict || current != change.Before)) throw Changed();
            if (change.Before == null) continue;
            var original = Original(Folder(store, record.Id), i);
            ProfileFiles.CheckPath(original);
            if (Existing(original) != change.Before) throw new IOException("The local undo copy is incomplete. Choose a verified backup.");
        }
    }

    public static void Recover(LibraryStore store)
    {
        if (!Interrupted(store)) return;
        using var macLock = store.LockMacGame();
        RecoverLocked(store);
    }

    private static void RecoverLocked(LibraryStore store, bool dates = true)
    {
        if (!Interrupted(store)) return;
        var record = Read(store, Pending(store));
        VerifyRollback(store, record, false);
        string folder = Folder(store, record.Id);
        for (int i = record.Changes.Length - 1; i >= 0; i--)
        {
            var change = record.Changes[i];
            if (File.Exists(Partial(change.Target, record.Id))) File.Delete(Partial(change.Target, record.Id));
            var current = Existing(change.Target);
            if (current == change.Before) continue;
            if (change.Held)
            {
                var aside = HeldPath(change, record.Id);
                if (current != null || Existing(aside) != change.Before) throw Changed();
                File.Move(aside, change.Target);
                continue;
            }
            if (current != change.After) throw Changed();
            if (change.Before == null) Delete(change.Target, change.After);
            else Replace(record.Id, Original(folder, i), change.Target, change.Before, change.After, dates);
        }
        // Another player or the other game may have been used since this edit.
        // Roll back only this player's history for the affected games.
        bool Affected(PlayerLocation p) => record.Titles.Contains(p.Game) &&
            p.Name.Equals(record.Affected, StringComparison.OrdinalIgnoreCase);
        var history = record.History.Where(Affected).Concat(store.Current.Players.Where(p => !Affected(p))).Take(96).ToArray();
        var known = record.Known.Concat(store.Current.KnownProfiles.Where(n =>
            !n.Equals(record.Affected, StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var restored = store.Current with { Profile = record.Player, KnownProfiles = known, Players = history };
        if (record.PriorScore != null && restored.Score(record.Affected).Same(record.AppliedScore))
            restored = restored.WithScore(record.Affected, record.PriorScore);
        store.Save(restored);
        File.Delete(Pending(store));
        Cleanup(folder);
    }

    private static void Cleanup(string folder, bool originals = true)
    {
        try
        {
            ProfileFiles.CheckPath(folder);
            if (!Directory.Exists(folder)) return;
            foreach (string file in Directory.EnumerateFiles(folder))
            {
                if (int.TryParse(Path.GetFileNameWithoutExtension(file), out _) &&
                    (Path.GetExtension(file) is ".incoming" or ".scratch" || (originals && Path.GetExtension(file) == ".original")))
                    File.Delete(file);
            }
            if (originals) File.Delete(Unused(folder));
            if (originals && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception e) when (ProfileFiles.FileProblem(e)) { /* Never remove unrelated files. */ }
    }

    public void Dispose() { if (!keep) Cleanup(folder); }
}
