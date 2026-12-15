using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using static HaloReloaded.Paper;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    internal Func<ProfileNetwork> SyncNetwork { get; init; } = () => new();
    private SyncFile? syncPreview;

    private void ClearSyncPreview()
    {
        var file = syncPreview;
        syncPreview = null;
        file?.Dispose();
    }

    private void ChooseSyncProfile()
    {
        var panel = Panel("Choose a profile to send",
            "Keep both games closed. On your new device, open Menu → Profiles → Enter code. " +
            "You’ll confirm the device before anything is copied. Online sign-in stays here.");
        var profiles = engine.Profiles;
        foreach (string name in profiles.Names.OrderByDescending(n => n == profiles.Name))
            panel.Children.Add(Row("Send " + name, () => StartSync(name, null), name == profiles.Name));
        panel.Children.Add(Row("Cancel", Dismiss));
        ShowModal(panel);
    }

    private void EnterSyncCode()
    {
        var panel = Panel("Enter code", "On your other device, open Menu → Profiles → Get code and choose your profile. Keep both devices on the same local network.");
        var input = new TextBox { MaxLength = 12, FontSize = 24, Watermark = "Six-character code" };
        var hint = Info("You’ll review the profile before importing it. Sign in to Halo 3 Online separately.");
        panel.Children.Add(input);
        panel.Children.Add(hint);
        void Connect()
        {
            string code = input.Text?.Trim().ToUpperInvariant() ?? "";
            if (!ProfileSync.Valid(code))
            {
                hint.Text = "Check the six characters shown on your other device.";
                hint.Foreground = Ink(AttentionColor);
                input.Focus();
                return;
            }
            StartSync(null, code);
        }
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Safely(Connect);
        };
        panel.Children.Add(Row("Connect", Connect, true));
        panel.Children.Add(Row("Import profile", ImportProfile));
        panel.Children.Add(Row("Cancel", Dismiss));
        ShowModal(panel);
        input.Focus();
    }

    private void StartSync(string? name, string? code)
    {
        if (operation != null || engine.Busy || recoveryRequired || profileJob) return;
        Run(async () =>
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var token = cancel.Token;
            cancel.CancelAfter(ProfileSync.Lifetime);
            operation = cancel;
            profileJob = true;
            checks?.Cancel();
            menuNotice = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            var clock = Stopwatch.StartNew();
            timer.Tick += (_, _) =>
            {
                int left = Math.Max(0, (int)Math.Ceiling((ProfileSync.Lifetime - clock.Elapsed).TotalSeconds));
                if (timeLeft != null) timeLeft.Text = $"{left / 60}:{left % 60:00}";
            };

            void Progress(string title, string text)
            {
                var panel = Panel(title, text, false);
                panel.Children.Add(Row("Cancel", cancel.Cancel));
                ShowModal(panel);
            }

            void Show(Action action) => Dispatcher.UIThread.Post(() =>
            {
                if (operation == cancel && !token.IsCancellationRequested && !closing) action();
            });

            Task<bool> Confirm(string number, bool halo3Only)
            {
                var approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Show(() =>
                {
                    var games = halo3Only || engine.Store.IsMac ? "Halo 3" : "Halo 3 and ODST";
                    var panel = Panel("Confirm your new device",
                        $"Check this number on your new device before sending {name} ({games}) and their gamerscore across all games.", false);
                    panel.Children.Add(Label(number, 42, Highlight, tracking: 4));
                    panel.Children.Add(Row("Numbers match · Send profile", () =>
                    {
                        Progress("Sending profile", "Keep both launchers open until your new device verifies the copy.");
                        approval.TrySetResult(true);
                    }, true));
                    panel.Children.Add(Row("Decline", () => approval.TrySetResult(false)));
                    ShowModal(panel);
                });
                return approval.Task;
            }

            SyncFile? file = null;
            SyncFile? received = null;
            ProfileBackup? preview = null;
            string? failure = null;
            try
            {
                Progress(name == null ? "Finding your other device" : "Creating code", "Keep both launchers open on the same local network.");
                file = new SyncFile(engine.Store);
                var snapshot = State;
                await Task.Run(async () =>
                {
                    var sync = new ProfileSync(SyncNetwork());
                    if (name != null)
                    {
                        Recovery.EnsureIdle();
                        await sync.Send(pin => Show(() =>
                        {
                            Dismiss();
                            syncCode = pin;
                            Draw();
                            timer.Start();
                        }), Confirm, (halo3Only, ct) =>
                        {
                            var profiles = PlayerProfiles.Discover(engine.Store, snapshot with { Profile = name });
                            if (profiles.Name != name) throw new IOException("The selected profile changed. Select it again.");
                            return Recovery.Export(profiles, file.Path, ct, halo3Only).Path;
                        }, token);
                    }
                    else
                    {
                        preview = await sync.Receive(code!, engine.Store.IsMac, file.Path, number => Show(() =>
                            Progress("Check the number  " + number,
                                "If the numbers match, approve on your other device. Keep both launchers open while the profile is copied.")), token);
                        preview = Recovery.ReviewImport(preview, token);
                    }
                }, token);
                token.ThrowIfCancellationRequested();
                if (preview != null)
                {
                    received = file;
                    file = null;
                }
                menuNotice = preview == null ? "Profile sent. Finish importing it on your new device." : null;
            }
            catch (OperationCanceledException)
            {
                menuNotice = clock.Elapsed >= ProfileSync.Lifetime ? "Code expired. Get a new code to try again." : "Profile sync cancelled.";
            }
            catch (Exception) when (token.IsCancellationRequested) { menuNotice = "Profile sync cancelled."; }
            catch (Exception ex)
            {
                failure = ex switch
                {
                    System.Net.Sockets.SocketException => "Check local network access on both devices, or use Export profile and Import profile.",
                    EndOfStreamException => "The connection closed. Get a new code on your other device and try again.",
                    _ => Explain(ex)
                };
            }
            finally
            {
                timer.Stop();
                timeLeft = null;
                syncCode = null;
                operation = null;
                profileJob = false;
                Dismiss();
                file?.Dispose();
            }
            if (closing) { received?.Dispose(); return; }
            Draw();
            if (failure != null) Message("Couldn’t sync profile", failure);
            else if (preview != null && received != null) PreviewBackup(preview, true, transfer: received);
        });
    }
}
