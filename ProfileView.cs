using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static HaloReloaded.Paper;
using Games = HaloReloaded.Title;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private ProfileHealth? profileHealth;
    private bool profileJob, recoveryRequired;
    private ProfileRecovery Recovery => engine.Recovery;
    private const string AttentionColor = "#F2B74D";

    private void OpenLibrary(string? startup, bool uninstall)
    {
        var store = engine.Store;
        if (store.NeedsLibraryRecovery)
        {
            recoveryRequired = true;
            void Offer(string? error = null)
            {
                bool known = store.HasLastLibrary;
                var panel = Panel("Recover your library", error ?? (known
                    ? "The launcher could not read its library. Recover the last working copy, including your games and selected player. Your saves stay in place."
                    : "The launcher could not read its library. Rebuild the list, then reconnect your games or choose a profile backup. Your existing files will be kept."), false);
                panel.Children.Add(Row(known ? "Recover library" : "Rebuild library", () =>
                {
                    try
                    {
                        store.RecoverLibrary();
                        foreach (var title in engine.Store.Titles) InstallTransaction.Recover(store, title);
                        engine.RefreshProfiles();
                    }
                    catch (Exception e) { Offer(Explain(e)); return; }
                    Dismiss();
                    OpenLibrary(startup, uninstall);
                    if (!known && !recoveryRequired && !uninstall) BrowseBackups();
                }, true));
                panel.Children.Add(Row("Exit", Close));
                ShowModal(panel);
            }
            Offer();
            return;
        }
        if (Recovery.Interrupted)
        {
            recoveryRequired = true;
            void Resume(bool keep)
            {
                try
                {
                    if (keep) Recovery.KeepCurrentFiles();
                    else Recovery.RecoverInterrupted();
                    engine.RefreshProfiles();
                }
                catch (Exception e)
                {
                    var panel = Panel("Unfinished profile recovery", Explain(e), false);
                    panel.Children.Add(Row("Try again", () => Resume(false), true));
                    panel.Children.Add(Row("Keep current files…", () =>
                    {
                        var confirm = Panel("Keep current files?",
                            "This stops the rollback. Your current files may include part of the repair. The launcher will keep the originals in its recovery folder. Check your profile before playing.", false);
                        confirm.Children.Add(Row("Try rollback again", () => Resume(false)));
                        confirm.Children.Add(Row("Keep current files", () => Resume(true)));
                        confirm.Children.Add(Row("Exit", Close));
                        ShowModal(confirm);
                    }));
                    panel.Children.Add(Row("Exit", Close));
                    ShowModal(panel);
                    return;
                }
                Dismiss();
                OpenLibrary(startup, uninstall);
                if (keep && !uninstall) ProfileDialog();
            }
            Resume(false);
            return;
        }
        recoveryRequired = false;
        Draw();
        if (uninstall) { ConfirmUninstall(); return; }
        store.EnsureRecoveryCopy();
        Recovery.ClearSync();
        ReadPlayers();
        CheckReleases(false);
        if (startup == "--update-failed")
            Message("Launcher update failed", "Your previous launcher is still installed. Try again from Menu > Help > Launcher updates.");
        else if (store.IsMac && MacLauncher.Running is { } app && !MacLauncher.CanUpdate(app))
            Message("Install Halo Reloaded", "Drag Halo Reloaded into Applications and open it there to enable automatic launcher updates. Your games and profiles stay in place.");
        else
        {
            CheckLauncher(false);
            if (startup == "--upgraded") ShowImportedGames();
            else if (DesktopIntegration.Available && !DesktopIntegration.RunningInstalled &&
                     DesktopIntegration.Installed && DesktopIntegration.Current.InstalledVersion < LauncherRelease.Current)
                OfferLauncherInstall();
            else OfferExisting();
        }
        CheckProfileHealth();
        SyncProfile();
    }

    private void CheckProfileHealth()
    {
        if (!automatic) return;
        var profiles = engine.Profiles;
        var snapshot = State;
        Run(async () =>
        {
            var report = await Task.Run(() => Recovery.Inspect(profiles));
            if (closing || launching || engine.Busy || operation != null || profiles != engine.Profiles ||
                !ReferenceEquals(snapshot, State)) return;
            profileHealth = report;
            Recovery.RememberHealthy(report);
            Draw();
            if (modal == null && draft == null && report.Attention) RecoveryPrompt(report);
        });
    }

    private static string LocalTime(DateTimeOffset? time) => time?.ToLocalTime().ToString("dd MMM yyyy · HH:mm") ?? "Unknown";
    private static string CountText(int? number) => number is null ? "No achievement record" :
        number == 1 ? "1 achievement" : $"{number} achievements";

    private StackPanel Pair(string left, Action first, string right, Action second, bool accent = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(Row(left, first, accent, 296));
        row.Children.Add(Row(right, second, false, 296));
        return row;
    }

    private void ProfileDialog()
    {
        if (engine.Busy || operation != null || recoveryRequired) return;
        engine.RefreshProfiles();
        var player = engine.Profiles;
        ShowModal(Panel("Player profile", engine.Store.IsMac ? "Checking Halo 3 and looking for backups…" : "Checking both games and looking for backups…"));
        var loading = modal;
        Run(async () =>
        {
            var (report, backup, score, signIn) = await Task.Run(() => (Recovery.Inspect(player),
                Recovery.List(player.Name).FirstOrDefault(), Gamerscore.Read(engine.Store, State, player),
                SignInRecord.Read(player.Halo3)));
            if (closing || modal != loading || player != engine.Profiles) return;
            profileHealth = report;
            Draw();
            var panel = Panel("Player profile");
            var header = Surface(600, 63);
            header.At(Graphic("profile", 48, 48), 0, 5);
            header.At(Label(report.Name, 26, Highlight, FontWeight.Bold, width: 500), 65, 0);
            header.At(Label(backup == null ? "No local backups yet" : "Last backup   " + LocalTime(backup.Header.Created) +
                "   ·   " + backup.Header.Label, 19, "#B3C5D9", width: 532), 65, 31);
            panel.Children.Add(header);
            if (score.Total.HasValue) panel.Children.Add(Info($"Gamerscore   {score.Total}G   ·   {score.Breakdown}"));
            void Status(string name, string label, bool attention)
            {
                var row = Surface(600, 34);
                row.At(Label(name, 21, White), 0, 3);
                row.At(Label(label, 21, attention ? AttentionColor : "#B3C5D9",
                    width: 420, align: TextAlignment.Right), 180, 3);
                panel.Children.Add(row);
            }
            foreach (var title in engine.Store.Titles) Status(title.Name, report[title].Label, report[title].Attention);
            if (signIn != null) Status("Halo 3 Online", signIn.Label, !signIn.Ok);
            if (engine.Store.MirrorWarning != null) panel.Children.Add(Info(engine.Store.MirrorWarning));
            panel.Children.Add(Pair("Repair profile", SearchForProfiles, "Back up now", BackUpNow, true));
            panel.Children.Add(Pair("Restore previous backup", BrowseBackups, "Switch profile", SwitchProfile));
            panel.Children.Add(Pair("Import profile", ImportProfile, "Export profile", ExportProfile));
            panel.Children.Add(Row("Automatic backups   ·   " + (State.AutomaticProfileBackups ? "On" : "Off"), () =>
            {
                engine.Store.Save(State with { AutomaticProfileBackups = !State.AutomaticProfileBackups });
                ProfileDialog();
            }));
            panel.Children.Add(Info(State.AutomaticProfileBackups
                ? "Keep 5 automatic backups per player and all manual backups."
                : "Automatic backups are off. Recovery still makes a safety copy before changing files."));
            if (Recovery.HasUndo)
                panel.Children.Add(Pair("Trouble signing in?", SignInHelp, "Undo last recovery", ConfirmUndo));
            else panel.Children.Add(Row("Trouble signing in?", SignInHelp));
            ShowModal(panel);
        });
    }

    private void SignInHelp()
    {
        engine.RefreshProfiles();
        var record = SignInRecord.Read(engine.Profiles.Halo3);
        var panel = Panel("Trouble signing in?", record?.Explanation ??
            "Use the same profile for both games. Choose Recover profile to sign in with a code from your other device. " +
            "If your local progress is missing, choose Repair profile.");
        if (engine.Accounts != null && !State.Offline)
        {
            if (record == null)
                panel.Children.Add(Row("Sign in or create profile", () =>
                    SetUpProfile(engine.Profiles.Name == PlayerProfiles.Default ? null : engine.Profiles.Name)));
            panel.Children.Add(Row("Recover profile", () => EnterCode(), record?.Status is "taken" or "rejected"));
        }
        if (record == null)
        {
            panel.Children.Add(Row("Repair profile", SearchForProfiles, true));
            panel.Children.Add(Row("Switch profile", SwitchProfile));
        }
        else
        {
            if (record.Status == "update" && !State.Offline)
                panel.Children.Add(Row("Check for Halo 3 updates", () => { Dismiss(); CheckReleases(true, Games.Halo3); }, true));
            else if (record.Status == "storage")
                panel.Children.Add(Row("Open data folder", () => OpenGameFolder(engine.Profiles.Halo3.Paths.Data), true));
            panel.Children.Add(Row("Switch profile", SwitchProfile, record.Status is "taken" or "invalid" or "mismatch"));
            panel.Children.Add(CopyDetails());
        }
        panel.Children.Add(Row("Check my profile", ProfileDialog));
        panel.Children.Add(Row("Return to library", ReturnToLibrary));
        ShowModal(panel);
    }

    private void BackupWarning(string warning)
    {
        var panel = Panel("Check your profile", warning);
        panel.Children.Add(Row("View profile", ProfileDialog, true));
        panel.Children.Add(Row("Return to library", ReturnToLibrary));
        ShowModal(panel);
    }

    private void ProfileWork(string title, Action<ProfileRecovery, PlayerProfiles, CancellationToken> job,
        Action finished, bool refresh = true, string? detail = null, Action<Exception>? failed = null)
    {
        if (operation != null || engine.Busy || profileJob) return;
        Run(async () =>
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            operation = cancel;
            profileJob = true;
            if (refresh) repairedPlayer = null;
            checks?.Cancel();
            var panel = Panel(title, detail ?? "Keep the game closed until the file check finishes.", false);
            panel.Children.Add(Row("Cancel", cancel.Cancel));
            ShowModal(panel);
            Exception? failure = null;
            try { await engine.ProfileTask(job, cancel.Token, refresh); }
            catch (Exception e) { failure = e; }
            finally
            {
                profileJob = false;
                operation = null;
                Dismiss();
            }
            if (closing) return;
            if (Recovery.Interrupted || engine.Store.NeedsLibraryRecovery) { OpenLibrary(null, false); return; }
            if (refresh)
            {
                records.Clear();
                profileScores.Clear();
                profileDates.Clear();
                profileHealth = null;
                Draw();
                if (page == Page.Players) ReadCardScores();
                ReadPlayers();
                CheckProfileHealth();
            }
            if (failure is OperationCanceledException) { ProfileDialog(); return; }
            if (failure != null)
            {
                if (failed != null) failed(failure);
                else BackupWarning(Explain(failure));
                return;
            }
            finished();
        });
    }
}
