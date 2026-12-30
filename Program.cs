using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace HaloReloaded;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOSVersionAtLeast(14, 4))
        {
            Console.Error.WriteLine("Halo Reloaded supports Windows, Linux and macOS 14.4 or later.");
            return 1;
        }
        if (OperatingSystem.IsMacOS() && args is ["--relaunch-after", var oldPid])
        {
            if (!MacLauncher.WaitForExit(oldPid)) return 2;
            args = ["--updated"];
        }
        if (args is ["--check-package"] or ["--check-package", _])
        {
            // Packaging smoke test. Do not open a window, read a user library, or contact a service.
            var assembly = typeof(Program).Assembly;
            using var art = assembly.GetManifestResourceStream("!AvaloniaResources");
            using var icon = assembly.GetManifestResourceStream("HaloReloaded.svg");
            return (DesktopIntegration.Available || OperatingSystem.IsMacOS() && MacLauncher.Running != null) &&
                Environment.Is64BitProcess &&
                (args.Length == 1 || args[1] == LauncherRelease.Current.ToString()) &&
                art is { Length: > 100_000 } && icon is { Length: > 0 } ? 0 : 2;
        }
        if (args is ["--upgrade-from" or "--apply-launcher-update", ..])
        {
            try
            {
                return args[0] == "--upgrade-from" ? StandaloneUpgrade.Run(args) : LauncherUpdates.Apply(args);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.Message);
                return 1;
            }
        }
        return AppBuilder.Configure<App>().UsePlatformDetect()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] })
            .StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class App : Application
{
    private FileStream? instance;

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                instance = LibraryStore.Acquire(LibraryStore.DefaultHome);
                desktop.Exit += (_, _) => instance?.Dispose();
                var store = new LibraryStore();
                if (!store.NeedsLibraryRecovery)
                    foreach (var title in store.Titles) InstallTransaction.Recover(store, title);
                bool installed = DesktopIntegration.Available && DesktopIntegration.RunningInstalled && DesktopIntegration.Installed;
                bool interrupted = installed && DesktopIntegration.Current.ClearPending();
                ILauncherUpdates? updater = installed ? new LauncherUpdates() : null;
                if (store.IsMac && MacLauncher.Running is { } app && MacLauncher.CanUpdate(app))
                    updater = new MacLauncher(app);
                var window = new LauncherWindow(new GameLibrary(store, new Releases(), new GameProcess()),
                    desktop.Args?.Contains("--uninstall") == true, startup: interrupted ? "--update-failed" : desktop.Args?.FirstOrDefault(),
                    updater: updater);
                window.EnableGamepads();
                desktop.MainWindow = window;
            }
            catch (Exception e)
            {
                desktop.MainWindow = new Window
                {
                    Title = "Halo Reloaded", Width = 510, SizeToContent = SizeToContent.Height,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen, CanResize = false,
                    Content = new TextBlock { Text = e.Message, Margin = new Thickness(24), FontSize = 17,
                        TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Stretch }
                };
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
