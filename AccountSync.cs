using System.Net;

namespace HaloReloaded;

// One account on several machines: linking them, and keeping the profile the same on each.
internal sealed partial class GameLibrary
{
    // Null for an isolated library, unless a test supplies its own.
    internal AccountServer? Accounts { get; } = accounts ?? (store.Isolated ? null : new AccountServer());
    internal SyncItem[] SyncItems { get; init; } = [new SettingsItem()];
    internal string PlatformName => Store.IsMac ? "mac" : Store.Platform == Target.Linux ? "linux" : "windows";

    private CancellationTokenSource? syncing;
    // The sync that is running, or the last one. It never fails.
    internal Task<bool> Syncing { get; private set; } = Task.FromResult(false);

    internal AccountSignIn? SignIn => AccountSignIn.Find(Store, Profiles.Halo3);

    // A new player can start here without installing either game. Simply switching profiles or opening
    // the launcher never registers a name. Existing credentials have to be verified before being shared.
    public async Task UseOnlineProfile(string requested, CancellationToken token)
    {
        if (Accounts == null || State.Offline) throw new InvalidOperationException("Go online to sign in.");
        await StopSync();
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("Another task is running.");
        try
        {
            Recovery.EnsureIdle();
            string name = Profiles.Canonical(requested.Trim());
            var player = await Task.Run(() => Recovery.CheckAccount(name), token);
            var saved = AccountSignIn.All(Store, player);
            AccountSignIn signIn;
            if (saved.Length > 0)
                signIn = await VerifySignIn(player, saved, token);
            else
            {
                if (State.Accounts.Keys.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new AccountException(HttpStatusCode.Unauthorized, "Recover your profile on this device.");
                AccountSignIn.PrepareRegistration(Store, player);
                token.ThrowIfCancellationRequested();
                // Once sent, finish saving even if the window closes. Registration must never be retried automatically.
                signIn = await Accounts.Create(name, CancellationToken.None);
            }
            signIn.Save(Store, player);
            SelectPlayer(player.Name);
            KeepAccount(Profiles.Name, signIn.Xuid);
        }
        finally { Volatile.Write(ref busy, 0); }
        await Sync(token, TimeSpan.FromSeconds(5));
    }

    private async Task<AccountSignIn> VerifySignIn(GameProfile player, AccountSignIn[] saved, CancellationToken token)
    {
        string id = saved[0].Xuid;
        AccountSignIn.CheckOwner(Store, player, id);
        if (saved.Any(s => s.Xuid != id)) throw new InvalidDataException(AccountSignIn.Taken(player));
        foreach (var candidate in saved)
        {
            try
            {
                var account = await Accounts!.Devices(candidate.Token, token);
                if (account.Xuid != id || !account.Name.Equals(player.Name, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(AccountSignIn.Taken(player));
                return candidate with { Name = account.Name };
            }
            // Only a rejected key permits trying another copy for this same account.
            catch (AccountException e) when (e.Status == HttpStatusCode.Unauthorized) { }
        }
        throw new AccountException(HttpStatusCode.Unauthorized, "Recover your profile on this device.");
    }

    // Upgrade an existing install on the first cross-game launch. Only share a verified sign-in,
    // never register an account or opt the player into progress uploads just because they clicked Play.
    internal async Task ShareForPlay(Title title, CancellationToken token)
    {
        var profiles = Profiles;
        if (Accounts == null || State.Offline || profiles.Name == PlayerProfiles.Default) return;
        var saved = AccountSignIn.All(Store, profiles.Halo3);
        if (!AccountSignIn.NeedsSharing(Store, profiles, title, saved)) return;
        AccountSignIn.Check(Store, profiles.Halo3);
        var verified = await VerifySignIn(profiles.Halo3, saved, token);
        token.ThrowIfCancellationRequested();
        if (profiles == Profiles) verified.Save(Store, profiles.Halo3);
    }

    // Brings the selected profile up to date, or leaves it as it is: a sync that cannot finish is made up for by the next.
    // True when local files or the displayed score changed.
    public Task<bool> Sync(CancellationToken token, TimeSpan? limit = null)
    {
        syncing?.Cancel();
        syncing = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (limit != null) syncing.CancelAfter(limit.Value);
        return Syncing = SyncAfter(Syncing, syncing);
    }

    private async Task<bool> SyncAfter(Task previous, CancellationTokenSource cancel)
    {
        await previous;
        try
        {
            if (Accounts == null || State.Offline || Store.NeedsLibraryRecovery || Recovery.Interrupted ||
                !State.Accounts.TryGetValue(Profiles.Name, out var account) ||
                SignIn is not { } signIn || signIn.Xuid != account.Xuid) return false;
            return await SyncAll(Profiles, signIn, false, cancel.Token);
        }
        // Whatever it was, Play and the next sync go on without this one.
        catch (Exception) { return false; }
        finally
        {
            if (syncing == cancel) syncing = null;
            cancel.Dispose();
        }
    }

    private Task StopSync()
    {
        syncing?.Cancel();
        return Syncing;
    }

    private async Task<bool> SyncAll(PlayerProfiles profiles, AccountSignIn signIn, bool share, CancellationToken token)
    {
        Recovery.EnsureIdle();
        // A profile that needs the player's attention is left as it is, with its warning.
        await Task.Run(() => Recovery.BeforePlay(profiles, Title.Halo3), token);
        if (State.Accounts[profiles.Name].Items.GetValueOrDefault("settings") is { Hash.Length: > 0 })
        {
            // Nothing on a drive that is not connected says anything about the profile.
            if (!Directory.Exists(profiles.Halo3.Paths.Data)) return false;
            // A profile that lost its files starts again from the account, like a new machine.
            if (!File.Exists(ProfileFiles.Target(Title.Halo3, profiles.Halo3, SettingsItem.FileName)))
                KeepAccount(profiles.Name, signIn.Xuid, true);
        }
        bool replaced = false;
        var server = await Accounts!.Items(signIn.Token, token);
        foreach (var item in SyncItems)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    replaced |= await SyncOne(profiles, signIn, item, server.GetValueOrDefault(item.Name), share, token);
                    break;
                }
                // Another machine got there first. Look again at what the account has now.
                catch (AccountException e) when (e.Status is HttpStatusCode.Conflict or HttpStatusCode.NotFound && attempt < 3)
                {
                    server = await Accounts.Items(signIn.Token, token);
                }
                // The server won't take or give this one now. It stays as it is here until the next sync.
                catch (AccountException e) when (e.Status is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.InsufficientStorage
                    or HttpStatusCode.TooManyRequests && !(share && item is SettingsItem))
                {
                    // Never sent before, so note that it still has to be.
                    if (share && !server.ContainsKey(item.Name)) Remember(profiles.Name, item, 0, []);
                    break;
                }
            }
        }
        return replaced;
    }

    // share: a machine that approves another sends what it has, even if it has not changed since.
    private async Task<bool> SyncOne(PlayerProfiles profiles, AccountSignIn signIn, SyncItem item, ServerCopy? theirs,
        bool share, CancellationToken token)
    {
        var snapshot = State;
        var last = snapshot.Accounts[profiles.Name].Items.GetValueOrDefault(item.Name);
        bool had = last is { Hash.Length: > 0 };
        if (await Task.Run(() => item.Read(profiles.Halo3, had), token) is not { } mine) return false;
        bool missing = mine.Files.Count == 0 && !mine.Gone;
        bool changed = last != null && !missing && mine.Files.Hash != last.Hash;
        // Older links have no score hash. Publish the first known score even when the
        // settings never changed. A new achievement must not make old controls win.
        var score = item is SettingsItem
            ? await Task.Run(() => Gamerscore.Read(Store, snapshot, profiles), token) : null;
        bool scoreChanged = score?.SyncHash != last?.ScoreHash;

        // Without a server copy, share on approval or on the next local change.
        if (theirs == null || last == null && theirs.Deleted)
        {
            long now = theirs?.Version ?? 0;
            if (changed || share && !missing || scoreChanged && score?.Total != null)
                now = await Accounts!.Upload(signIn.Token, item.Name, now, mine.Age, mine.Files.Zip(score), token);
            else if (last != null) return false;
            return Remember(profiles.Name, item, now, mine.Files, score);
        }

        bool moved = last == null || theirs.Version != last.Version;
        if (!changed && !moved && !scoreChanged && !(missing && had)) return false;
        bool later = changed && (!moved || mine.Age < theirs.Age);
        long version = theirs.Version;
        var next = mine.Files;
        SyncFiles? copy = null;
        var publish = score;
        bool added = false;
        if (!later || item.Combines)
        {
            (version, var data) = await Accounts!.Download(signIn.Token, item.Name, token);
            if (version != theirs.Version) throw new AccountException(HttpStatusCode.Conflict, "The account has just changed.");
            copy = SyncFiles.Unzip(data, item is SettingsItem, out var received);
            // A score-only upload also advances the server version. If the settings
            // themselves didn't move, there is no competing change to resolve by time.
            if (item is SettingsItem && !missing && (copy.Count == 0 || changed && copy.Hash == last?.Hash))
                later = true;
            if ((later ? item.Combine(mine.Files, copy) : item.Combine(copy, mine.Files)) is not { } combined) return false;
            next = combined;
            if (score != null)
            {
                // Both sides keep their existing values for known IDs. A different local
                // points table cannot cause the same unlock to be sent back and forth.
                var remote = received ?? Gamerscore.Empty;
                publish = remote.Import(score);
                added = !publish.Same(remote);
                score = score.Import(remote);
            }
        }
        if (copy == null || next.Hash != copy.Hash || added)
            version = await Accounts!.Upload(signIn.Token, item.Name, version, later ? mine.Age : theirs.Age, next.Zip(publish), token);
        bool replace = next.Hash != mine.Files.Hash;
        if (replace) await Replace(profiles, item, mine.Files, next, last == null, token);
        bool scoresUpdated = Remember(profiles.Name, item, version, next, score);
        return replace || scoresUpdated;
    }

    private bool Remember(string name, SyncItem item, long version, SyncFiles files, Gamerscore? score = null)
    {
        var account = State.Accounts[name];
        account = account with { Items = new(account.Items) { [item.Name] = new(version, files.Hash, score?.SyncHash) } };
        var next = score == null ? State : State.WithScore(name, score.Import(State.Score(name)));
        bool changed = next != State;
        Store.Save(next with { Accounts = new(next.Accounts) { [name] = account } });
        return changed;
    }

    private async Task Replace(PlayerProfiles profiles, SyncItem item, SyncFiles mine, SyncFiles next, bool first,
        CancellationToken token)
    {
        // Nothing else may use the profile meanwhile. If something already does, the next sync does this.
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new OperationCanceledException();
        try
        {
            if (profiles.Name != Profiles.Name) throw new OperationCanceledException();
            using var change = await Task.Run(() => Recovery.PrepareSync(profiles, item, mine, next, first, token), token);
            Recovery.CommitSync(change, profiles, first, token);
            RefreshProfiles();
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    // ---- linking

    public async Task<LinkCode> GetCode(AccountSignIn signIn, CancellationToken token)
    {
        Recovery.EnsureIdle();
        var profiles = Profiles;
        await Task.Run(() => Recovery.BeforePlay(profiles, Title.Halo3), token);
        return await Accounts!.Start(signIn.Token, PlatformName, token);
    }

    // Repeats a call through a short loss of connection. The server gives the same answer to a repeated one.
    private async Task<T> Persist<T>(Func<Task<T>> call, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return await call(); }
            catch (AccountException e) when (e.Temporary && attempt < 5) { await Task.Delay(Accounts!.Poll, token); }
        }
    }

    public async Task<Account> AwaitRequest(AccountSignIn signIn, CancellationToken token)
    {
        while (true)
        {
            await Task.Delay(Accounts!.Poll, token);
            var account = await Persist(() => Accounts.Devices(signIn.Token, token), token);
            if (account.Request != null) return account;
        }
    }

    // The new machine finds the account's progress waiting for it.
    public async Task Approve(AccountSignIn signIn, Account account, CancellationToken token)
    {
        await StopSync();
        if (account.Xuid != signIn.Xuid || SignIn != signIn)
            throw new InvalidDataException("The signed-in player changed. Get a new code.");
        AccountSignIn.CheckOwner(Store, Profiles.Halo3, account.Xuid);
        KeepAccount(Profiles.Name, signIn.Xuid);
        await Persist(() => SyncAll(Profiles, signIn, true, token), token);
        try
        {
            await Persist(async () => { await Accounts!.Answer(signIn.Token, account.Request!.Number, true, token); return true; }, token);
        }
        // The server forgets requests when it restarts, but not a machine it added.
        catch (AccountException e) when (e.Status == HttpStatusCode.NotFound)
        {
            var now = await Persist(() => Accounts!.Devices(signIn.Token, token), token);
            if (now.Machines.Length <= account.Machines.Length)
                throw new AccountException(e.Status, "The code expired. Get a new one and try again.");
        }
    }

    public async Task Decline(AccountSignIn signIn, LinkRequest request)
    {
        // The code runs out by itself if this does not arrive.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await Accounts!.Answer(signIn.Token, request.Number, false, limit.Token); }
        catch (Exception e) when (e is IOException or OperationCanceledException) { }
    }

    // On the new machine. Returns the account once the other one approves.
    public async Task<(Account Account, string Secret)> Join(string code, Action<LinkNumber> show, CancellationToken token)
    {
        Recovery.EnsureIdle();
        string secret = AccountSignIn.NewToken(), hash = AccountSignIn.Hash(secret);
        Task<LinkNumber> Ask() => Accounts!.Join(code, PlatformName, hash, token);
        var link = await Ask();
        var player = await Task.Run(() => Recovery.CheckAccount(link.Name), token);
        AccountSignIn.CheckOwner(Store, player, link.Xuid);
        (Account, string) Confirmed(Account confirmed)
        {
            if (confirmed.Xuid != link.Xuid || confirmed.Name != link.Name)
                throw new InvalidDataException("The profile changed during approval. Start again with a new code.");
            return (confirmed, secret);
        }
        var signIns = AccountSignIn.All(Store, player);
        // Whether it still works or not.
        if (signIns.Any(old => old.Xuid != link.Xuid)) throw new InvalidDataException(AccountSignIn.Taken(player));
        foreach (var old in signIns)
        {
            try
            {
                await Persist(() => Accounts!.Devices(old.Token, token), token);
                throw new InvalidDataException("This device is already linked.");
            }
            // It was removed, so it can be linked again.
            catch (AccountException e) when (e.Status == HttpStatusCode.Unauthorized) { }
        }
        show(link);
        for (int tries = 1; ; tries++)
        {
            await Task.Delay(Accounts!.Poll, token);
            try { return Confirmed(await Accounts.Devices(secret, token)); }
            catch (AccountException e) when (e.Status == HttpStatusCode.Unauthorized || e.Temporary) { }
            // Not approved looks the same as cancelled. Joining again tells them apart.
            if (tries % 5 != 0) continue;
            try { await Ask(); }
            catch (AccountException e) when (e.Temporary) { }
            catch (AccountException e) when (e.Status == HttpStatusCode.NotFound)
            {
                try { return Confirmed(await Persist(() => Accounts.Devices(secret, token), token)); }
                catch (AccountException again) when (again.Status == HttpStatusCode.Unauthorized)
                {
                    throw new AccountException(e.Status, "The code expired or was cancelled on your other device.");
                }
            }
        }
    }

    // Adds the account's profile and signs it in. Its progress follows with the first sync.
    public async Task Add(Account account, string secret, CancellationToken token)
    {
        await StopSync();
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("Another task is running.");
        try
        {
            await Task.Run(() => Recovery.AddAccount(new(account.Xuid, account.Name, secret), token), token);
            RefreshProfiles();
        }
        finally { Volatile.Write(ref busy, 0); }
        KeepAccount(account.Name, account.Xuid, true);
        await Sync(token);
    }

    // The account's machines, or null when this profile has no account here.
    public async Task<Account?> Devices(CancellationToken token)
    {
        if (Accounts == null || State.Offline || SignIn is not { } signIn) return null;
        string name = Profiles.Name;
        var account = await Accounts.Devices(signIn.Token, token);
        if (account.Xuid != signIn.Xuid || name != Profiles.Name || SignIn != signIn) return null;
        // Covers a machine that was linked just before its launcher closed.
        if (account.Machines.Length > 1 && !Store.NeedsLibraryRecovery) KeepAccount(name, account.Xuid);
        return account;
    }

    // Repeating it is harmless, so a lost reply is asked for again.
    public async Task Remove(Machine machine, CancellationToken token)
    {
        if (SignIn is { } signIn)
            await Persist(async () => { await Accounts!.Remove(signIn.Token, machine.Id, token); return true; }, token);
    }

    private void KeepAccount(string name, string xuid, bool fresh = false)
    {
        if (!fresh && State.Accounts.GetValueOrDefault(name)?.Xuid == xuid) return;
        Store.Save(State with { Accounts = new(State.Accounts) { [name] = new(xuid) } });
    }
}

internal sealed partial class ProfileRecovery
{
    // Gets the new files ready, then backs up what is here. first: the account's copy replaces one from before linking.
    internal ProfileTransaction PrepareSync(PlayerProfiles profiles, SyncItem item, SyncFiles mine, SyncFiles next, bool first,
        CancellationToken token)
    {
        EnsureIdle();
        var player = profiles.Halo3;
        var tx = new ProfileTransaction(Store, sync: true);
        try
        {
            Identity(tx, Title.Halo3, player);
            foreach (var (name, data) in next)
            {
                string source = tx.Scratch();
                File.WriteAllBytes(source, data);
                ProfileFiles.Validate(Title.Halo3, player.Xuid, name, source);
                tx.Add(Title.Halo3, player, name, source);
            }
            foreach (string name in mine.Keys.Except(next.Keys)) tx.Remove(Title.Halo3, player, name);
            if (item.Read(player, mine.Count > 0)?.Files.Hash != mine.Hash)
                throw new IOException("The profile changed during the sync.");
            if (ProfileFiles.Enumerate(Title.Halo3, player).Count > 0)
                Backup(profiles, first ? BackupReason.BeforeLink : BackupReason.BeforeSync, token);
            return tx;
        }
        catch { tx.Dispose(); throw; }
    }

    // Only the first link can be undone. An ordinary sync leaves the player's own last recovery there.
    internal void CommitSync(ProfileTransaction tx, PlayerProfiles profiles, bool undo, CancellationToken token)
    {
        EnsureIdle();
        var played = new Dictionary<Game, DateTimeOffset?> { [Game.Halo3] = State.Last(Title.Halo3, profiles.Name)?.Played };
        tx.Commit(() => Reconnected(profiles.Name, new Dictionary<Title, GameProfile> { [Title.Halo3] = profiles.Halo3 }, played),
            token, affected: profiles.Name, titles: [Game.Halo3], undo: undo);
    }

    // What a sync left behind if the launcher was killed. Every name says that it was one.
    internal void ClearSync()
    {
        if (Store.NeedsLibraryRecovery || Interrupted) return;
        ProfileTransaction.ClearSync(Store);
        foreach (var (folder, files) in new[] { (Backups, "*.haloprofile.*.sync.tmp"),
            (Store.Paths(Title.Halo3).Data, "live_account.*.sync.tmp"), (Store.SharedAccounts, "live_account.*.sync.tmp") })
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (string file in Directory.GetFiles(folder, files)) File.Delete(file);
            }
            catch (Exception e) when (ProfileFiles.FileProblem(e)) { }
        }
    }

    // The account's exact spelling, because the local ID depends on it.
    private PlayerProfiles Spelled(string name)
    {
        if (!PlayerProfiles.ValidName(name) || name.Equals(PlayerProfiles.Default, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Halo Reloaded can’t use the name {name}.");
        var found = PlayerProfiles.Discover(Store, State with { Profile = name });
        return found with
        {
            Name = name, Halo3 = found.Halo3 with { Name = name, Xuid = PlayerProfiles.LocalId(name) },
            Odst = found.Odst with { Name = name }
        };
    }

    // Finds a problem with the local profile before the other machine is asked to approve.
    internal GameProfile CheckAccount(string name)
    {
        var player = Spelled(name).Halo3;
        AccountSignIn.Check(Store, player);
        var old = PlayerProfiles.Discover(Store, State with { Profile = name });
        BeforePlay(old, Title.Halo3);
        // Saved maps and checkpoints name their owner's local ID inside, so they cannot follow the account's spelling.
        string content = ProfileFiles.ContentRoot(Title.Halo3, old.Halo3);
        if (old.Name != name && Directory.Exists(content) && Directory.EnumerateFiles(content, "*", SearchOption.AllDirectories).Any())
            throw new InvalidDataException($"Your saves as {old.Name} can’t move to {name}.");
        using var tx = new ProfileTransaction(Store, sync: true);
        Identity(tx, Title.Halo3, player);
        return player;
    }

    internal void AddAccount(AccountSignIn signIn, CancellationToken token)
    {
        EnsureIdle();
        var profiles = Spelled(signIn.Name);
        var player = profiles.Halo3;
        using var tx = new ProfileTransaction(Store, sync: true);
        Identity(tx, Title.Halo3, player);
        // The same name in other capitals has another local ID. Its record moves to the account's before they are combined.
        var old = PlayerProfiles.Discover(Store, State with { Profile = signIn.Name });
        if (old.Name != signIn.Name && ProfileFiles.Enumerate(Title.Halo3, old.Halo3).Count > 0)
        {
            Backup(old, BackupReason.BeforeLink, token);
            foreach (string name in new[] { SettingsItem.FileName, "profile/achievements.bin" })
            {
                string source = ProfileFiles.Target(Title.Halo3, old.Halo3, name);
                if (!File.Exists(source) || File.Exists(ProfileFiles.Target(Title.Halo3, player, name))) continue;
                ProfileFiles.Validate(Title.Halo3, player.Xuid, name, source);
                tx.Add(Title.Halo3, player, name, source);
            }
        }
        signIn.Save(Store, player);
        CommitSync(tx, profiles, true, token);
    }
}
