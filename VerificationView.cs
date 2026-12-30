using System.Reflection;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private void ShowVerification()
    {
        var slot = State.Halo3;
        var game = slot.Install;
        var version = typeof(LauncherWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? LauncherRelease.Current.ToString();
        var panel = Panel("About & verification", $"Halo Reloaded {version}\nHalo 3   {game?.Version ?? "Not installed"}");
        if (OperatingSystem.IsWindows() && game != null)
        {
            panel.Children.Add(Info("Game source commit\n" + Verification.Commit(game.Directory)));
            var result = Info("Checks installed program files against the local SHA-256 list. Saves, disc files and mods are outside this check.");
            var verify = Row("Verify Halo 3 files", () => { }, true);
            verify.Click += async (_, _) =>
            {
                verify.IsEnabled = false;
                result.Text = "Checking installed files…";
                try { result.Text = await Task.Run(() => Verification.Check(game.Directory)); }
                catch (Exception e) { result.Text = "Could not complete verification. " + e.Message; }
                finally { verify.IsEnabled = true; }
            };
            panel.Children.Add(verify);
            panel.Children.Add(result);
        }
        panel.Children.Add(Info("Halo 3 install history\n" + (slot.UpdateHistory.Length > 0
            ? string.Join("\n", slot.UpdateHistory)
            : slot.Previous is { } old ? "Previous version   " + old.Version : "No updates recorded yet.")));
        panel.Children.Add(Info("Updates download program packages from GitHub. Game setup extracts your selected disc and builds shader files. Profile changes and backups are stored separately from the game program."));
        panel.Children.Add(Row("Game releases and public checksums", () => Run(async () =>
        {
            var url = new Uri($"https://github.com/{HaloReloaded.Title.Halo3.Repo}/releases");
            if (State.Offline || !await openUri(url)) Message("Game releases", url.ToString());
        })));
        panel.Children.Add(Row("Launcher source", () => OpenProject()));
        panel.Children.Add(Info("Launcher dependencies include .NET (MIT), Avalonia (MIT), Skia (BSD) and SDL2 (zlib). Game packages include the build inventory and font licences in BUILD_MANIFEST.txt and bin/fonts on Windows."));
        panel.Children.Add(Row("Credits and license", ShowCredits));
        panel.Children.Add(Row("Done", Dismiss));
        ShowModal(panel);
    }
}
