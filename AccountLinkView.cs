using System.Diagnostics;
using System.Net;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using static HaloReloaded.Paper;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    // Play never waits longer than this for the account's progress.
    internal static readonly TimeSpan SyncLimit = TimeSpan.FromSeconds(5);
    private const string Kept = "Your progress is kept on our server.";
    private string? linkCode;
    private TextBlock? timeLeft;
    // The selected player's account, once its Profiles page has been open.
    private (string Player, Account Account)? devices;

    private void SyncProfile() => Run(async () =>
    {
        bool changed = await engine.Sync(lifetime.Token);
        if (closing || operation == null && !launching && Unfinished() || !changed) return;
        records.Clear();
        profileHealth = null;
        if (operation == null && !launching && modal == null) Draw();
        ReadPlayers();
        CheckProfileHealth();
    });

    // A sync that could neither finish nor be undone. Opening the library again finishes it, or asks the player.
    private bool Unfinished()
    {
        if (!Recovery.Interrupted && !engine.Store.NeedsLibraryRecovery) return false;
        if (!recoveryRequired) OpenLibrary(null, false);
        return true;
    }

    private void ReadDevices() => Run(async () =>
    {
        string player = engine.Profiles.Name;
        try
        {
            if (await engine.Devices(lifetime.Token) is { } account) devices = (player, account);
            else devices = null;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { devices = null; }
        if (!closing && page == Page.Profiles && operation == null) Draw();
    });

    private string MachineName(Machine machine) =>
        (machine.Platform ?? (machine.You ? engine.PlatformName : null)) switch
        {
            "windows" => "Windows PC", "mac" => "Mac", "linux" => "Linux PC", _ => "First device"
        };

    private void DrawDevices()
    {
        if (devices is not { } list || list.Player != engine.Profiles.Name || list.Account.Machines.Length < 2) return;
        var rows = new StackPanel { Spacing = 4 };
        foreach (var machine in list.Account.Machines)
        {
            string name = MachineName(machine);
            var row = Surface(410, 28);
            var label = row.At(Label(name, 20, machine.You ? Highlight : MenuBlue), 0, 2);
            if (machine.You) ToolTip.SetTip(label, "This device");
            if (machine.CanRemove) row.At(TextButton("Remove", () => ConfirmRemove(machine, name), MenuBlue, 20), 130, 2);
            rows.Children.Add(row);
        }
        canvas.At(new ScrollViewer { Content = rows, Width = 410, Height = 92 }, 480, 501);
    }

    private void ConfirmRemove(Machine machine, string name)
    {
        var panel = Panel($"Remove {name}?", "It can’t sign in as " + engine.Profiles.Name + " any more.");
        panel.Children.Add(Row("Cancel", Dismiss));
        panel.Children.Add(Row("Remove", () => Run(async () =>
        {
            Dismiss();
            await engine.Remove(machine, lifetime.Token);
            ReadDevices();
        }, "Couldn’t remove " + name)));
        ShowModal(panel);
    }

    private void EnterCode()
    {
        var panel = Panel("Enter code", "On your other device, open Menu → Profiles → Get code.");
        var input = new TextBox { MaxLength = 12, FontSize = 24, Watermark = "Six-character code" };
        panel.Children.Add(input);
        void Connect()
        {
            string code = input.Text?.Trim().ToUpperInvariant() ?? "";
            if (AccountServer.ValidCode(code)) { Join(code); return; }
            input.BorderBrush = Ink(AttentionColor);
            input.Focus();
        }
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Safely(Connect);
        };
        panel.Children.Add(Row("Connect", Connect, true));
        panel.Children.Add(Row("Cancel", Dismiss));
        ShowModal(panel);
        input.Focus();
    }

    // The same number and account on both machines.
    private StackPanel NumberPanel(string number, string account)
    {
        var panel = Panel(account, Kept, false);
        panel.Children.Add(Label(number, 42, Highlight, tracking: 4));
        return panel;
    }

    private async Task<bool> Approval(Account account, string? trouble, CancellationToken token)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel = NumberPanel(account.Request!.Number, account.Name);
        if (trouble != null) panel.Children.Add(Info(trouble));
        panel.Children.Add(Row("Approve", () => answer.TrySetResult(true), true));
        panel.Children.Add(Row("Cancel", () => answer.TrySetResult(false)));
        ShowModal(panel);
        using (token.Register(() => answer.TrySetResult(false))) return await answer.Task;
    }

    private void GetCode()
    {
        if (engine.Accounts == null || State.Offline) { Message("You’re offline", "Go online to link a device."); return; }
        if (engine.SignIn is not { } signIn)
        {
            Message("Open Halo 3 first", engine.Profiles.Name + " hasn’t signed in to Halo 3 Online on this device yet.");
            return;
        }
        Link(async cancel =>
        {
            var token = cancel.Token;
            var offer = await engine.GetCode(signIn, token);
            var life = TimeSpan.FromSeconds(Math.Clamp(offer.Seconds, 1, 3600));
            cancel.CancelAfter(life);
            linkCode = offer.Code;
            var clock = Stopwatch.StartNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            void Count()
            {
                int left = Math.Max(0, (int)Math.Ceiling((life - clock.Elapsed).TotalSeconds));
                if (timeLeft != null) timeLeft.Text = $"{left / 60}:{left % 60:00}";
            }
            timer.Tick += (_, _) => Count();
            Draw();
            Count();
            timer.Start();
            try
            {
                var account = await engine.AwaitRequest(signIn, token);
                try
                {
                    for (string? trouble = null; await Approval(account, trouble, token);)
                    {
                        Working(account.Name);
                        try { await engine.Approve(signIn, account, token); return; }
                        // The request stays open.
                        catch (AccountException e) when (e.Status == HttpStatusCode.Conflict)
                        {
                            trouble = "Too many devices. Cancel and remove one first.";
                        }
                    }
                }
                catch { await engine.Decline(signIn, account.Request!); throw; }
                await engine.Decline(signIn, account.Request!);
            }
            catch (OperationCanceledException) when (clock.Elapsed >= life)
            {
                throw new IOException("The code expired. Get a new one and try again.");
            }
            finally
            {
                timer.Stop();
                timeLeft = null;
                linkCode = null;
            }
        });
    }

    private void Join(string code)
    {
        if (engine.Accounts == null || State.Offline) { Message("You’re offline", "Go online to link a device."); return; }
        Link(async cancel =>
        {
            Working("Connecting", cancel);
            var (account, secret) = await engine.Join(code, link =>
            {
                var panel = NumberPanel(link.Number, link.Name);
                panel.Children.Add(Row("Cancel", cancel.Cancel));
                ShowModal(panel);
            }, cancel.Token);
            // Approved. From here only closing the launcher stops it.
            Working(account.Name);
            await engine.Add(account, secret, lifetime.Token);
            records.Clear();
            profileHealth = null;
            repairedPlayer = null;
        });
    }

    private void Working(string title, CancellationTokenSource? cancel = null)
    {
        var panel = Panel(title, closable: false);
        panel.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 18 });
        if (cancel != null) panel.Children.Add(Row("Cancel", cancel.Cancel));
        ShowModal(panel);
    }

    private void Link(Func<CancellationTokenSource, Task> work)
    {
        if (operation != null || engine.Busy || recoveryRequired || profileJob) return;
        Run(async () =>
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            operation = cancel;
            profileJob = true;
            checks?.Cancel();
            menuNotice = null;
            string? failure = null;
            try { await work(cancel); }
            catch (OperationCanceledException) { }
            catch (Exception e) { failure = Explain(e); }
            finally
            {
                operation = null;
                profileJob = false;
                Dismiss();
            }
            if (closing) return;
            if (!Unfinished())
            {
                Draw();
                ReadPlayers();
            }
            ReadDevices();
            if (failure != null && !recoveryRequired) Message("Couldn’t link", failure);
        });
    }
}
