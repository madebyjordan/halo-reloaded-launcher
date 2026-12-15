using Avalonia.Controls;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private CancellationTokenSource? launcherCheck;
    private LauncherRelease? pendingLauncher;
    private TextBlock? launcherStatus;
    private string launcherMessage = "No check yet this session.";
    private bool restartLauncher;
    private bool waitingForCleanup;

    private void OfferLauncherInstall()
    {
        var panel = Panel("Update Halo Reloaded?",
            $"Install v{LauncherRelease.Current} for this user. Your games, profiles, settings and saves stay in place. " +
            "The installed launcher can keep itself up to date. You can turn this off in Menu > General.");
        panel.Children.Add(Row("Update installed launcher", () =>
        {
            var warning = DesktopIntegration.Install(LauncherUpdates.CheckPackage);
            Message("Halo Reloaded updated", warning ?? (OperatingSystem.IsWindows()
                ? "Open Halo Reloaded from your desktop or Start menu."
                : "Open Halo Reloaded from your applications menu next time."));
        }, true));
        panel.Children.Add(Row("Use this download once", () => { Dismiss(); OfferExisting(); }));
        ShowModal(panel);
    }

    private void ShowCredits()
    {
        using var file = typeof(LauncherWindow).Assembly.GetManifestResourceStream("HaloReloaded.License");
        using var reader = new StreamReader(file ?? throw new InvalidDataException("Missing license."));
        var panel = Panel("Credits and license", "Halo 3 Reloaded by Jordan (@madebyjordan)\n" +
            "https://github.com/madebyjordan/halo-3-reloaded");
        panel.Children.Add(Row("Back to launcher updates", ShowLauncherUpdates));
        panel.Children.Add(Info(reader.ReadToEnd()));
        ShowModal(panel);
    }

    private void ShowLauncherUpdates()
    {
        if (updater == null)
        {
            var info = Panel("Launcher updates", $"Halo Reloaded v{LauncherRelease.Current}\n" +
                (engine.Store.IsMac ? "Open the launcher from Applications to enable updates." :
                 "Open the installed launcher from your applications menu to enable updates."));
            info.Children.Add(Row("View releases", () => OpenProject("/releases"), true));
            info.Children.Add(Row("Credits and license", ShowCredits));
            info.Children.Add(Row("OK", Dismiss));
            ShowModal(info);
            return;
        }
        var panel = Panel("Launcher updates", $"Halo Reloaded v{LauncherRelease.Current}\n" +
            "Automatic updates check your games and download launcher updates. The launcher updates on exit. You choose when to install game updates.");
        var status = Info(State.Offline ? "Go online to check for launcher updates." : launcherMessage);
        panel.Children.Add(status);
        if (pendingLauncher != null)
        {
            panel.Children.Add(Row("Restart and update now", () => { restartLauncher = true; Close(); }, true));
            panel.Children.Add(Row("Install when I exit", Dismiss));
        }
        else if (!State.Offline && launcherCheck == null)
            panel.Children.Add(Row("Check for launcher updates", () => CheckLauncher(true), true));
        panel.Children.Add(Row("Automatic updates   ·   " + (State.AutomaticLauncherUpdates ? "On" : "Off"), () =>
        {
            SetAutomatic(!State.AutomaticLauncherUpdates);
            ShowLauncherUpdates();
        }));
        panel.Children.Add(Row("Credits and license", ShowCredits));
        ShowModal(panel);
        launcherStatus = status;
    }

    private void CancelLauncherUpdate()
    {
        launcherCheck?.Cancel();
        launcherCheck = null;
        if (pendingLauncher != null && updater is LauncherUpdates) DesktopIntegration.Current.ClearPending();
        if (updater is MacLauncher mac) mac.Cancel();
        pendingLauncher = null;
        launcherMessage = "No update scheduled.";
        Draw();
    }

    private async void CheckLauncher(bool manual)
    {
        if (updater == null || !LauncherUpdates.Enabled(State, manual) || launcherCheck != null || pendingLauncher != null) return;
        using var check = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        launcherCheck = check;
        launcherMessage = "Checking for launcher updates…";
        if (launcherStatus != null) ShowLauncherUpdates();
        var progress = new Progress<int>(percent =>
        {
            if (launcherCheck != check || closing) return;
            launcherMessage = $"Downloading Halo Reloaded   ·   {percent}%";
            if (launcherStatus != null) launcherStatus.Text = launcherMessage;
        });
        try
        {
            int last = -1;
            var release = await Task.Run(() => updater.Check(fraction =>
            {
                int percent = (int)(fraction * 100);
                if (percent != last) ((IProgress<int>)progress).Report(last = percent);
            }, check.Token));
            if (check.IsCancellationRequested) return;
            pendingLauncher = release;
            launcherMessage = release == null ? "Halo Reloaded is up to date."
                : $"Version {release.Version} is ready to install on exit.";
        }
        catch (Exception e)
        {
            if (!check.IsCancellationRequested) launcherMessage = "Launcher update unavailable. " + Explain(e);
        }
        finally
        {
            if (launcherCheck == check && !closing)
            {
                launcherCheck = null;
                if (pendingLauncher != null) Draw();
                if (launcherStatus != null) ShowLauncherUpdates();
            }
        }
    }

    private bool FinishLauncherUpdate()
    {
        if (updater == null) return true;
        if (waitingForCleanup) return false;
        if (pendingLauncher == null || State.Offline)
        {
            if (!engine.Store.IsMac) return true;
            launcherCheck?.Cancel();
            launcherCheck = null;
            var cleanup = updater.DrainCancelledCheck();
            if (cleanup.IsCompletedSuccessfully) return true;
            waitingForCleanup = true;
            IsEnabled = false;
            CloseAfterCleanup(cleanup);
            return false;
        }
        try
        {
            updater.OnExit(pendingLauncher, restartLauncher);
            pendingLauncher = null;
            return true;
        }
        catch (Exception e)
        {
            pendingLauncher = null;
            if (!restartLauncher) return true;
            restartLauncher = false;
            launcherMessage = Explain(e);
            Draw();
            ShowLauncherUpdates();
            return false;
        }
    }

    private async void CloseAfterCleanup(Task cleanup)
    {
        try { await cleanup; }
        catch (Exception error)
        {
            Message("Launcher update cleanup failed", Explain(error));
            return;
        }
        finally
        {
            IsEnabled = true;
            waitingForCleanup = false;
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(Close);
    }
}
