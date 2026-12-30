using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    private static void CheckController(string? frames = null)
    {
        var input = new PadInput();
        Check(input.Read(Pad.A, 0, 0, 0) == Pad.None && input.Read(Pad.A, 0, 0, 500) == Pad.None,
            "ignore a button held across activation");
        Check(input.Read(Pad.None, 4000, 0, 600) == Pad.None && input.Read(Pad.None, -32768, 22000, 650) == Pad.Left,
            "ignore stick drift and use the dominant axis");
        Check(input.Read(Pad.None, -14000, 0, 800) == Pad.None && input.Read(Pad.None, -14000, 0, 1050) == Pad.Left,
            "delay direction repeat and avoid threshold chatter");
        Check(input.Read(Pad.A, 0, 0, 1100) == Pad.A && input.Read(Pad.A, 0, 0, 2100) == Pad.None,
            "never repeat confirm");
        using var temp = new Temporary();
        var fixtures = new Fixtures();
        var store = new LibraryStore(temp.Folder("test"), platform: Target.Windows);
        var engine = new GameLibrary(store, fixtures, fixtures);
        engine.SelectProfile("Copper");
        store.Save(store.Current with { Offline = true });
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var picker = new TaskCompletionSource<string?>();
        var window = new LauncherWindow(engine, automatic: false, picker: (_, _) => picker.Task);
        void Refresh()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        void Press(params Pad[] keys)
        {
            foreach (var key in keys) { window.ControllerPress(key); Refresh(); }
        }
        void Frame(string name)
        {
            if (frames == null) return;
            Directory.CreateDirectory(frames);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing software frame");
            bitmap.Save(Path.Combine(frames, name + ".png"));
        }
        Control? Focused() => window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.IsFocused);
        Border[] Glyphs(Pad key) => window.GetVisualDescendants().OfType<Border>()
            .Where(c => Equals(c.Tag, key) && c.IsEffectivelyVisible).ToArray();
        Button ActionButton(string name) => window.GetVisualDescendants().OfType<Button>()
            .First(b => AutomationProperties.GetName(b) == name);
        bool InsidePrimary(string name) => Glyphs(Pad.A) is [var glyph] &&
            ActionButton(name).GetVisualDescendants().Contains(glyph);
        void Expect(string name)
        {
            var control = Focused();
            string? actual = control == null ? null : AutomationProperties.GetName(control);
            Check(actual == name && AdornerLayer.GetAdorner(control!) is { Bounds.Width: > 0 } border && border.IsVisible,
                $"controller focus on {name}, got {actual ?? control?.GetType().Name ?? "nothing"}");
        }

        window.Show();
        Refresh();
        Check(Glyphs(Pad.A).Length == 0 && Glyphs(Pad.Y).Length == 0, "no prompts before controller input");
        Press(Pad.Down);
        Check(store.Current.Selected == Game.Odst, "D-pad selects ODST");
        Expect("INSTALL ODST");
        Check(InsidePrimary("INSTALL"), "A appears inside the highlighted game's install button");
        Frame("install");
        Press(Pad.A);
        Expect("Install DISC 1");
        Frame("discs");
        Press(Pad.Right);
        Expect("Install DISC 2");
        Press(Pad.Left, Pad.A, Pad.B, Pad.Menu);
        Expect("Install DISC 1");
        picker.SetResult(null);
        Refresh();
        Press(Pad.B, Pad.LB);
        Expect("INSTALL HALO 3");
        Press(Pad.Menu);
        Expect("General");
        Press(Pad.Right, Pad.Right, Pad.A);
        Check(store.Current.Halo3.Beta, "change a game branch via controller");
        Expect("Halo 3 Beta");
        Frame("general");
        Press(Pad.Left, Pad.Left, Pad.Down);
        Expect("Profiles");
        Press(Pad.RB);
        Expect("Games");
        Press(Pad.Down, Pad.Down, Pad.Down);
        Expect($"Launcher v{LauncherRelease.Display}");
        Press(Pad.A, Pad.Down, Pad.A);
        Expect("Back to launcher updates");
        var license = window.GetVisualDescendants().OfType<ScrollViewer>().First();
        Press(Pad.RB, Pad.A);
        Check(license.Offset.Y > 0 && license.IsAttachedToVisualTree(), "scroll long text without activating an off-screen button");
        Press(Pad.B);
        Expect($"Launcher v{LauncherRelease.Display}");
        Press(Pad.B, Pad.Y);
        Expect("Use profile Copper");
        Frame("players");
        Press(Pad.Right, Pad.Right, Pad.Right);
        Expect("Create Profile");
        Press(Pad.A, Pad.A, Pad.A, Pad.Y, Pad.Right, Pad.A, Pad.X, Pad.A);
        Check(window.GetVisualDescendants().OfType<TextBox>().Single().Text == "As", "type, shift and delete");
        Check(Glyphs(Pad.A).Length == 1 && Glyphs(Pad.Y).Length == 1 && Glyphs(Pad.X).Length == 1 &&
            Glyphs(Pad.Menu).Length == 1, "show shortcuts on the keyboard keys");
        Frame("typing");
        Press(Pad.Menu);
        Expect("Use profile");
        Press(Pad.A);
        Check(engine.Profiles.Name == "As", "create a profile without a keyboard");
        Press(Pad.View);
        Check(window.WindowState == WindowState.FullScreen, "fullscreen shortcut");
        Press(Pad.View);
        Check(window.WindowState == WindowState.Normal, "restore previous window mode");

        var game = Title.Halo3;
        Fixtures.Write(temp.Root, game.Slug);
        Fixtures.Write(temp.Root, "recomplauncher.json", $$"""
            {"repo":"{{game.Repo}}","settings":[
              {"group":"Display","label":"Window","defaults":{"display/mode":"full"},
               "choices":[{"label":"Full","set":{"display/mode":"full"} },{"label":"Window","set":{"display/mode":"win"} }]},
              {"group":"Display","label":"Brightness","defaults":{"display/value":"5"},
               "slider":{"key":"display/value","min":0,"max":10,"step":0.5} },
              {"group":"Audio","label":"Volume","defaults":{"audio/volume":"5"},
               "slider":{"key":"audio/volume","min":0,"max":10,"step":1} }
            ]}
            """);
        var install = new Installation(Path.Combine(temp.Root, game.Slug), "v1.0", false, LinkedPaths: store.Paths(game));
        store.Change(game, slot => slot with { Install = install });
        engine.RefreshProfiles();
        window.Draw();
        Refresh();
        Press(Pad.Right);
        Expect("Settings");
        Check(!InsidePrimary("PLAY"), "A leaves Play when another action has focus");
        Press(Pad.Left);
        Expect("HALO 3");
        Press(Pad.X);
        Expect("Display");
        Check(Glyphs(Pad.Y).Length == 0 && Glyphs(Pad.X).Length == 0, "no library shortcuts over a dialog");
        Frame("settings");
        Press(Pad.Right);
        Expect("Audio");
        Press(Pad.Left);
        Expect("Display");
        Press(Pad.A);
        var combo = window.GetVisualDescendants().OfType<ComboBox>().First();
        int initial = combo.SelectedIndex;
        Press(Pad.Right, Pad.Menu, Pad.Y);
        Check(combo.SelectedIndex == initial + 1 && combo.IsFocused, "adjust settings and keep modal focus");
        Press(Pad.Down, Pad.Left);
        Check(window.GetVisualDescendants().OfType<Slider>().Single().Value == 4.5, "adjust a slider by one tick");
        Press(Pad.B);
        Expect("Display");
        var saved = Ini.Read(engine.Profiles[game].Paths.Config);
        Check(saved["display/value"] == "4.5" && saved["display/mode"] == "win", "save controller changes");
        Press(Pad.B);
        Expect("HALO 3");
        Check(InsidePrimary("PLAY"), "A returns inside the play caption when closing settings");
        Check(Glyphs(Pad.Y).Single().TranslatePoint(default, ActionButton("Player profile")) is { X: >= 0 and < 64, Y: >= 0 and < 62 },
            "Y is attached to the profile avatar");
        Check(Glyphs(Pad.X).Single().TranslatePoint(default, ActionButton("Settings")) is { X: > 0 and < 130, Y: > -10 and < 10 },
            "X is beside Settings");
        Check(Glyphs(Pad.B).Single().TranslatePoint(default, ActionButton("Menu")) is { X: > -48 and < 0, Y: > -10 and < 10 },
            "B is beside Menu");
        Frame("library");
        var background = new Point(730, 360);
        window.MouseDown(background, MouseButton.Left);
        window.MouseUp(background, MouseButton.Left);
        Refresh();
        Check(Glyphs(Pad.A).Length == 0 && Glyphs(Pad.B).Length == 0 && Glyphs(Pad.X).Length == 0 &&
            Glyphs(Pad.Y).Length == 0, "mouse input clears inline prompts");
        Press(Pad.A);
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (!window.IsVisible && DateTime.UtcNow < timeout) { Thread.Sleep(5); Refresh(); }
        Check(window.IsVisible && fixtures.Called.Count == 1 && fixtures.Called[0].Arguments[0] == "--play",
            "primary action invokes the fixture process once and returns to the library");
        window.Hide();
        Press(Pad.RB);
        Check(store.Current.Selected == Game.Halo3, "ignore controller input when hidden");
        window.Close();
        CheckVirtualPad(engine);
    }

    private static void CheckVirtualPad(GameLibrary engine)
    {
        if (!OperatingSystem.IsWindows())
            NativeLibrary.SetDllImportResolver(typeof(Tests).Assembly, (name, assembly, path) =>
                name == "SDL2" ? NativeLibrary.Load("SDL2-2.0", assembly, path) : 0);
        using var pads = new Gamepads();
        var window = new LauncherWindow(engine, automatic: false);
        window.EnableGamepads();
        int index = SDL_JoystickAttachVirtual(1, 6, 15, 0);
        Check(index >= 0, "attach a virtual SDL controller");
        nint joystick = SDL_JoystickOpen(index);
        try
        {
            pads.Poll();
            Check(joystick != 0 && pads.Connected, "detect the virtual pad");
            Check(SDL_JoystickSetVirtualButton(joystick, 0, 1) == 0 && pads.Poll() == Pad.A,
                "SDL button 0 selects");
            Check(pads.Poll() == Pad.None, "holding virtual A does not select twice");
            SDL_JoystickSetVirtualButton(joystick, 0, 0);
            Check(SDL_JoystickSetVirtualAxis(joystick, 1, -28000) == 0 && pads.Poll() == Pad.Up,
                "SDL left stick moves up");
            SDL_JoystickSetVirtualAxis(joystick, 1, 0);
            window.Show();
            void WaitFor(Func<bool> condition, string message)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                timer.Tick += (_, _) => { if (condition()) timeout.Cancel(); };
                timer.Start();
                try { Dispatcher.UIThread.MainLoop(timeout.Token); }
                finally { timer.Stop(); }
                Check(condition(), message);
            }
            WaitFor(() => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Fullscreen"),
                "foreground polling detects the pad and displays prompts");
            SDL_JoystickSetVirtualButton(joystick, 12, 1);
            WaitFor(() => engine.State.Selected == Game.Odst, "virtual D-pad reaches the library through the normal input timer");
        }
        finally
        {
            window.Close();
            SDL_JoystickClose(joystick);
            SDL_JoystickDetachVirtual(index);
            pads.Poll();
        }
    }

    [DllImport("SDL2", CallingConvention = CallingConvention.Cdecl)] private static extern int SDL_JoystickAttachVirtual(int type, int axes, int buttons, int hats);
    [DllImport("SDL2", CallingConvention = CallingConvention.Cdecl)] private static extern int SDL_JoystickDetachVirtual(int index);
    [DllImport("SDL2", CallingConvention = CallingConvention.Cdecl)] private static extern nint SDL_JoystickOpen(int index);
    [DllImport("SDL2", CallingConvention = CallingConvention.Cdecl)] private static extern void SDL_JoystickClose(nint joystick);
    [DllImport("SDL2", CallingConvention = CallingConvention.Cdecl)] private static extern int SDL_JoystickSetVirtualButton(nint joystick, int button, byte value);
    [DllImport("SDL2", CallingConvention = CallingConvention.Cdecl)] private static extern int SDL_JoystickSetVirtualAxis(nint joystick, int axis, short value);
}
