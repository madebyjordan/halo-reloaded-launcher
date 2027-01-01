using System.Buffers.Binary;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace HaloReloaded.Tests;

internal static partial class Tests
{
    // Avalonia does not let tests implement IStorageItem. Use the type its own file manager integration creates.
    private static IStorageItem DroppedFile(string path) => (IStorageItem)Activator.CreateInstance(
        typeof(IStorageItem).Assembly.GetType("Avalonia.Platform.Storage.FileIO.BclStorageFile", true)!, new FileInfo(path))!;

    private static void CheckUxText()
    {
        const string body = "### Beta for everyone\r\n\r\n- **Anyone can try the beta now.** See the [guide](https://example.com/a).\r\n" +
            "  - **Windows:** choose `Beta`.\r\n<!-- hidden -->\r\n---\r\n### Which file do I download?\r\n\r\n- `Halo3-Setup.exe`\r\n";
        Check(ReleaseNotes.Summary(body) == "Beta for everyone\n•  Anyone can try the beta now. See the guide.\n•  Windows: choose Beta.",
            "release notes lose their markup and the download list");
        Check(ReleaseNotes.Summary(null) == "" && ReleaseNotes.Summary("## Downloads\n- a.zip") == "", "no notes, no section");
        Check(ReleaseNotes.Summary(string.Join("\n", Enumerable.Repeat("- one", 30))).Split('\n') is { Length: 5 } many && many[^1] == "…",
            "long lists are cut");
        Check(ReleaseNotes.Summary("## What's new\n- one\n### New maps\n- two") == "•  one\nNew maps\n•  two", "a heading that repeats the dialog is dropped");
        string paragraph = ReleaseNotes.Summary(string.Concat(Enumerable.Repeat("word ", 400)));
        Check(paragraph.Length is > 300 and < 365 && paragraph.EndsWith("word…"), "a long paragraph stops at a word");

        Check(GameLibrary.DescribeSpace(@"D:\", 7L << 30, 212L << 30) is (@"Needs 7.0 GB   ·   212 GB free on D:\", true) &&
            GameLibrary.DescribeSpace(@"D:\", 7L << 30, 3L << 30) is { Enough: false }, "compare the space needed with the space free");
        using (var temp = new Temporary())
        {
            var store = new LibraryStore(temp.Folder("library"));
            string copy = temp.Folder("Games", "My Halo");
            foreach (var (name, text) in Fixtures.Files(Title.Halo3, "v1.2.3", OperatingSystem.IsWindows())) Fixtures.Write(copy, name, text);
            string entry = Path.Combine(copy, Title.Halo3.EntryName(OperatingSystem.IsWindows()));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(entry, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Fixtures.Disc(Path.Combine(copy, "disc"), Title.Halo3);
            Fixtures.Image(Path.Combine(temp.Root, "Games", "odst.iso"), DiscKind.Campaign);
            Fixtures.Write(temp.Root, "Games/other/broken.iso");
            Fixtures.Disc(temp.Folder("Games", "a", "b", "c", "too deep"), Title.Odst);
            var found = FileSearch.Look(store, [temp.Root]);
            Check(found.Games is [var game] && game == (Title.Halo3, entry) && found.Discs is [{ Kind: DiscKind.Campaign, Bytes: > 0 }],
                "a folder is searched for games and discs, and a game keeps its own disc to itself");
            foreach (string direct in new[] { copy, entry })
                Check(FileSearch.Look(store, [direct]) is { Games: [var same], Discs: [] } && same.Path == entry, "a game's folder or program is enough");
            var isos = temp.Folder("Games", "ISOs");
            Fixtures.Image(Path.Combine(isos, "unknown.ISO"), DiscKind.Halo3);
            Fixtures.Image(Path.Combine(isos, "extra.iso"), DiscKind.Mythic);
            var games = Path.Combine(temp.Root, "Games");
            var detected = DiscDiscovery.Find([games, games, isos, Path.Combine(games, "gone")], default);
            Check(detected.Count == 4 && detected.Count(d => d.Kind == DiscKind.Halo3) == 2 &&
                detected.Count(d => d.Kind == DiscKind.Campaign) == 1 && detected.Count(d => d.Kind == DiscKind.Mythic) == 1,
                "passive search finds ambiguous copies and optional discs, skipping duplicates, broken images and deep folders");
        }
        CheckMovedDisc().GetAwaiter().GetResult();
        CheckPace();
        string home = OperatingSystem.IsWindows() ? @"C:\Users\Sam" : "/home/sam";
        Check(LauncherWindow.Redact($"Log: {home}/a.log", home) == "Log: ~/a.log" && LauncherWindow.Redact("/ok", "/") == "/ok",
            "copied details leave out the account folder");
        Check(LauncherWindow.Step("Halo 3, 1 of 2   ·   ", "Building shaders", TimeSpan.FromSeconds(50)) == "Halo 3, 1 of 2   ·   Building shaders" &&
            LauncherWindow.Step("", "Building shaders", TimeSpan.FromSeconds(150)) == "Building shaders   ·   2 min",
            "only a long step shows a clock");
        var report = LauncherWindow.ReportPage(Title.Odst, "v0.3.3", "Exit code 6 & more");
        Check(report.AbsoluteUri == "https://github.com/madebyjordan/odst-reloaded/issues/new?template=bug_report.yml&version=v0.3.3&logs=Exit%20code%206%20%26%20more",
            "the report form is filled in");
    }

    // Two real setups on one computer, as seconds, the game's own progress, and whether it was building shaders.
    private static void CheckPace()
    {
        (double Time, double Reported, bool Shaders)[][] runs =
        [
            // Halo 3 v1.0.0-beta.7 with Disc 2
            [(0.1, 0.02, false), (4.2, 0.14, false), (12, 0.38, false), (12.3, 0.4, true), (25.9, 0.46, true),
             (29.8, 0.55, true), (30.2, 0.61, true), (30.5, 0.65, true), (30.9, 0.7, true), (31.2, 0.75, true),
             (40.4, 0.8, true), (50.8, 0.85, true), (61.5, 0.9, true), (73.5, 0.95, true), (78.1, 1, false)],
            // Halo 3 v0.20.4
            [(0.1, 0.02, false), (0.2, 0.05, true), (13.6, 0.14, true), (16.4, 0.26, true), (17, 0.46, true),
             (17.3, 0.55, true), (17.4, 0.61, true), (62.5, 0.65, true), (137.9, 0.7, true), (197.8, 0.75, true),
             (255.3, 0.8, true), (263.1, 0.85, true), (271.2, 0.9, true), (278.6, 0.95, true), (281.7, 1, false)]
        ];
        foreach (var run in runs)
        {
            var pace = new SetupPace();
            double total = run[^1].Time, last = 0;
            foreach (var (time, reported, shaders) in run)
            {
                double shown = pace.At(reported, shaders ? "Building shaders" : "Preparing");
                Check(shown >= last && shown <= 1, "setup progress never goes back");
                Check(Math.Abs(shown - time / total) < .18, $"after {time:0} of {total:0} s the bar shows {shown:P0}");
                last = shown;
            }
            Check(last == 1, "setup ends at the end");
        }
        var odd = new SetupPace();
        Check(odd.At(1, "Building shaders") == 1 && odd.At(.5, "Building shaders") == 1 && new SetupPace().At(0, "") == 0, "unexpected reports stay on the bar");
    }

    // A disc folder that moved does not need another setup. A different disc does.
    private static async Task CheckMovedDisc()
    {
        using var temp = new Temporary();
        void Program(string folder, uint time, uint checksum)
        {
            var bytes = new byte[0x200];
            "XEX2"u8.CopyTo(bytes);
            foreach (var (at, value) in new[] { (0x14, 2u), (0x18, 0x10001u), (0x1C, 0x40u), (0x20, 0x18002u), (0x24, 0x100u), (0x100, checksum), (0x104, time) })
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), value);
            File.WriteAllBytes(Path.Combine(folder, "default.xex"), bytes);
        }
        void Prepared(string folder, uint time, uint checksum)
        {
            var bytes = new byte[0x200];
            "MZ"u8.CopyTo(bytes);
            foreach (var (at, value) in new[] { (0x3C, 0x80u), (0x80, 0x4550u), (0x88, time), (0xD8, checksum) })
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
            File.WriteAllBytes(Path.Combine(folder, "default.pe"), bytes);
        }
        string data = temp.Folder("data"), prefs = Path.Combine(data, "launcher.ini"), gone = Path.Combine(temp.Root, "gone");
        string disc = Fixtures.Disc(temp.Folder("Música", "My disc"), Title.Halo3), other = Fixtures.Disc(temp.Folder("other"), Title.Halo3);
        Program(disc, 1187677365, 8537569);
        Program(other, 1187677365, 1);
        Prepared(data, 1187677365, 8537569);
        string Saved(string path) => $"profile=Player 1\r\ndisc_path={path}\r\nchannel=beta\r\n";
        File.WriteAllText(prefs, Saved(gone));
        PreparedDisc.Follow(data, other);
        Check(File.ReadAllText(prefs) == Saved(gone), "a different disc still asks for setup");
        PreparedDisc.Follow(data, disc + Path.DirectorySeparatorChar);
        Check(File.ReadAllText(prefs) == Saved(disc), "the game is told where its disc went, and nothing else changes");
        File.WriteAllText(prefs, "disc_path=" + gone);
        PreparedDisc.Follow(data, disc);
        Check(File.ReadAllText(prefs) == "disc_path=" + disc, "a single line without an ending is replaced");
        File.WriteAllText(prefs, "profile=Player 1\n");
        PreparedDisc.Follow(data, disc);
        Check(File.ReadAllText(prefs) == "profile=Player 1\ndisc_path=" + disc + "\n", "a disc that left the data folder is recorded");
        foreach (byte[] damaged in new[] { [], "XEX2"u8.ToArray(), [.. "XEX2"u8, .. Enumerable.Repeat((byte)255, 60)] })
        {
            File.WriteAllBytes(Path.Combine(other, "default.xex"), damaged);
            PreparedDisc.Follow(data, other);
        }
        File.Delete(Path.Combine(data, "default.pe"));
        PreparedDisc.Follow(data, other);
        PreparedDisc.Follow(temp.Folder("empty"), disc);
        Check(File.ReadAllText(prefs).EndsWith(disc + "\n") && !File.Exists(Path.Combine(temp.Root, "empty", "launcher.ini")),
            "nothing is recorded without proof");

        // The same through PLAY.
        var store = new LibraryStore(temp.Folder("library"));
        var jobs = new Fixtures();
        var engine = new GameLibrary(store, jobs, jobs);
        await engine.Run(new(Title.Halo3, Operation.Install, disc), _ => { }, default);
        data = store.Paths(Title.Halo3, store.Current.Halo3.Install).Data;
        Prepared(data, 1187677365, 8537569);
        File.WriteAllText(Path.Combine(data, "launcher.ini"), "disc_path=" + disc + "\n");
        string moved = Path.Combine(temp.Root, "moved");
        Directory.Move(disc, moved);
        engine.Reconnect(Title.Halo3, moved, false);
        await engine.Play(Title.Halo3);
        Check(GamePaths.Preference(data, "disc_path") == moved && jobs.Called[^1].Arguments.Contains(moved), "PLAY works from the new folder");
    }

    private static void CheckUx(string? frames = null, string? font = null)
    {
        CheckUxText();
        using var temp = new Temporary();
        string Image(string name, DiscKind kind)
        {
            string path = Path.Combine(temp.Root, name);
            Fixtures.Image(path, kind);
            return path;
        }
        string h3Image = Image("Halo 3.iso", DiscKind.Halo3), campaign = Image("odst-1.iso", DiscKind.Campaign),
            extra = Image("odst-2.iso", DiscKind.Mythic), junk = Path.Combine(temp.Root, "notes.txt");
        File.WriteAllText(junk, "notes");
        string extracted = Fixtures.Disc(temp.Folder("Extracted"), Title.Odst);
        Check(DiscMedia.Inspect(h3Image).Kind == DiscKind.Halo3 && DiscMedia.Inspect(campaign).Kind == DiscKind.Campaign &&
            DiscMedia.Inspect(extra).Kind == DiscKind.Mythic && DiscMedia.Inspect(junk).Kind == DiscKind.Unknown &&
            DiscMedia.Inspect(temp.Root).Kind == DiscKind.Unknown && DiscMedia.Inspect(extracted).Kind == DiscKind.Campaign,
            "recognize each disc without being told which it is");

        var store = new LibraryStore(temp.Folder("library"));
        var desktop = new DesktopIntegration(temp.Folder("existing launcher"), Path.Combine(temp.Root, "shortcut.lnk"), true);
        File.WriteAllText(desktop.Target, "unowned");
        int deployments = 0;
        var jobs = new Fixtures { Pause = true };
        var engine = new GameLibrary(store, jobs, jobs);
        AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
            { UseHeadlessDrawing = false }).SetupWithoutStarting();
        if (font != null) Paper.Font = new(font);
        LauncherWindow window = null!;
        bool closed = false;
        Uri? opened = null;
        string? chosen = null;
        bool? asked = null;
        void Open()
        {
            closed = false;
            window = new LauncherWindow(engine, automatic: false, openFolder: _ => Task.FromResult(true),
                picker: (_, folder) => { asked = folder; return Task.FromResult(chosen); },
                openUri: url => { opened = url; return Task.FromResult(true); })
            {
                InstallDesktop = () => { deployments++; return desktop.Deploy("unused"); }
            };
            window.Closed += (_, _) => closed = true;
            window.Show();
            Refresh();
        }
        void Refresh()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        bool Has(string text) => window.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text?.Contains(text) == true);
        Button? ButtonFor(string name) => window.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => AutomationProperties.GetName(b) == name);
        void WaitFor(Func<bool> ready, string target)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(5))
            {
                Refresh();
                if (ready()) return;
                Thread.Sleep(5);
            }
            throw new InvalidOperationException($"Missing {target}. On screen: " + string.Join(" | ",
                window.GetVisualDescendants().OfType<TextBlock>().Select(b => b.Text)));
        }
        void Press(string name)
        {
            WaitFor(() => ButtonFor(name) != null, name);
            ButtonFor(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Refresh();
        }
        // Timers only run in the real message loop.
        void Pump(int milliseconds)
        {
            using var stop = new CancellationTokenSource(milliseconds);
            Dispatcher.UIThread.MainLoop(stop.Token);
            Refresh();
        }
        void Down(Key key, PhysicalKey physical) => window.KeyPress(key, RawInputModifiers.None, physical, null);
        void Type(Key key, PhysicalKey physical)
        {
            Down(key, physical);
            window.KeyRelease(key, RawInputModifiers.None, physical, null);
            Refresh();
        }
        void Escape() => Type(Key.Escape, PhysicalKey.Escape);
        void Enter() => Type(Key.Enter, PhysicalKey.Enter);
        // Every control must be on screen, inside its own dialog, whatever font the computer has.
        void Fits(string name)
        {
            Refresh();
            var dialog = window.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => s.Content is StackPanel);
            foreach (var button in window.GetVisualDescendants().OfType<Button>()
                .Where(b => b is not RepeatButton && AutomationProperties.GetName(b) != null))
            {
                bool inside = dialog != null && dialog.IsVisualAncestorOf(button);
                Visual area = inside ? (Visual)dialog!.Content! : window;
                var at = button.TranslatePoint(default, area)!.Value;
                Check(at.X >= 0 && button.Bounds.Width > 0 && at.X + button.Bounds.Width <= area.Bounds.Width + .5,
                    $"{AutomationProperties.GetName(button)} fits on the {name} screen ({at.X:0} + {button.Bounds.Width:0})");
            }
        }
        void Frame(string name)
        {
            Fits(name);
            if (frames == null) return;
            Directory.CreateDirectory(frames);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Refresh();
            using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing software frame");
            bitmap.Save(Path.Combine(frames, name + ".png"));
        }
        // A real drag over the window, as the file manager would send it.
        bool framed = false;
        bool Framed() => window.GetVisualDescendants().OfType<Border>().Any(b => b is { ZIndex: 1, IsVisible: true });
        void Drop(params string[] paths)
        {
            var data = new DataTransfer();
            foreach (string path in paths) data.Add(DataTransferItem.CreateFile(DroppedFile(path)));
            foreach (var step in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop })
            {
                window.DragDrop(new Point(640, 420), step, data, DragDropEffects.Copy);
                if (step == RawDragEventType.DragOver) framed = Framed();
            }
            Refresh();
            Check(!Framed(), "the drop frame goes away");
        }

        Open();
        // Only the isolated library is eligible for passive discovery in these checks.
        Directory.CreateDirectory(store.Current.Root);
        string detected = Path.Combine(store.Current.Root, "First.iso");
        string duplicate = Path.Combine(store.Current.Root, "Second.iso");
        Fixtures.Image(detected, DiscKind.Halo3);
        Press("INSTALL HALO 3");
        Press("Find discs");
        WaitFor(() => Has("First.iso") && ButtonFor("1 disc found") != null, "one match fills the right slot");
        Check(!engine.Busy && asked == null, "finding a disc neither installs it nor opens a file picker");
        Frame("setup-detected");
        Fixtures.Image(duplicate, DiscKind.Halo3);
        Press("Search again");
        WaitFor(() => ButtonFor("2 discs found") != null && Has("First.iso"), "rescan keeps chosen source");
        Press("Cancel");
        Press("INSTALL HALO 3");
        Press("Find discs");
        WaitFor(() => ButtonFor("2 discs found") != null, "both copies offered");
        Check(!Has("HALO 3 Selected"), "no automatic choice between two copies");
        Press("2 discs found");
        Press(Title.Halo3.Media + "   ·   " + duplicate);
        WaitFor(() => Has("Second.iso"), "player chooses the other image");
        Press("Cancel");
        File.Delete(detected);
        File.Delete(duplicate);

        // First installation from discs dropped in any order.
        Press("INSTALL HALO 3");
        Check(ButtonFor("Use existing files") != null && !Has("GB free"), "the setup screen is two discs and one other way in");
        Frame("setup-empty");
        Drop(extra, junk, h3Image);
        WaitFor(() => Has("HALO 3 Selected") && Has("DISC 2 Selected"), "both discs in their slots");
        Check(framed && Has("Halo 3.iso") && Has("odst-2.iso") && !Has("GB free") && ButtonFor("Use existing files") == null,
            "chosen files are named and a drive with room is not worth a mention");
        Frame("setup-chosen");
        Press("Cancel");

        // A card takes the disc it is given. The wrong slot is not the player's problem.
        Press("INSTALL HALO 3");
        chosen = extra;
        Press("Install HALO 3");
        WaitFor(() => Has("DISC 2 Selected") && Has("Install HALO 3"), "Disc 2 chosen on the first card goes to its own slot");
        chosen = campaign;
        Press("Install HALO 3");
        WaitFor(() => Has("This is ODST Campaign Disc 1."), "another game's disc is explained");
        Press("OK");
        Press("Cancel");
        Press("INSTALL HALO 3");
        chosen = extra;
        asked = null;
        Press("Install DISC 2");
        WaitFor(() => Has("DISC 2 Selected"), "Disc 2 goes straight to the file picker");
        Check(asked == false, "Disc 2 asks for a file");
        Press("DISC 2 Selected");
        Press("Clear selection");
        Check(Has("Install DISC 2"), "a chosen Disc 2 can be cleared");

        // One button for every kind of existing files. It looks inside the folder it is given.
        string shelf = temp.Folder("Shelf");
        string dump = Fixtures.Disc(temp.Folder("Shelf", "Games", "H3 dump"), Title.Halo3);
        chosen = shelf;
        Press("Use existing files");
        WaitFor(() => Has("HALO 3 Selected") && Has("H3 dump"), "a disc folder is found below the chosen folder");
        Check(asked == true, "existing files ask for a folder");
        Press("Cancel");
        string second = Fixtures.Disc(temp.Folder("Shelf", "Copy of H3"), Title.Halo3);
        Press("INSTALL HALO 3");
        Press("Use existing files");
        WaitFor(() => Has("Which Halo 3 game disc?") && ButtonFor(dump) != null && ButtonFor(second) != null, "two copies need a choice");
        Frame("choose-copy");
        Press(second);
        WaitFor(() => Has("HALO 3 Selected") && Has("Copy of H3"), "the chosen copy is used");
        Press("Cancel");
        chosen = temp.Folder("Nothing here");
        Press("INSTALL HALO 3");
        Press("Use existing files");
        WaitFor(() => Has("That can’t be used here"), "an empty folder is explained");
        Press("OK");

        Press("Install Options");
        Frame("options");
        Press("Channel   ·   Stable");
        Frame("channel");
        Press("Beta");
        Check(store.Current.Halo3.Beta && ButtonFor("Change library folder") != null, "choosing a channel returns to Install Options");
        Press("Channel   ·   Beta");
        Press("Stable");
        Drop(h3Image, extra);
        WaitFor(() => Has("HALO 3 Selected") && Has("DISC 2 Selected") && ButtonFor("Change library folder") == null,
            "discs dropped on Install Options show on the setup screen");
        Drop(campaign);
        WaitFor(() => Has("HALO 3   +   ODST"), "a second game joins the same setup");
        Frame("setup-both");

        Press("INSTALL");
        WaitFor(() => Has("INSTALLING... 65%") && Has("Halo 3, 1 of 2   ·   Preparing"), "named step");
        Check(window.Title == "65%   ·   Halo 3   ·   Halo Reloaded", "progress in the taskbar");
        jobs.Live!(.6815, "Building shaders");
        WaitFor(() => Has("Building shaders"), "a new step at the same percentage is shown");
        double Filled() => window.GetVisualDescendants().OfType<Border>().Where(b => b is { Height: 12, Transitions.Count: 1 }).Single().Bounds.Width;
        var lights = new HashSet<double>();
        var gliding = System.Diagnostics.Stopwatch.StartNew();
        while ((Filled() < 384 || lights.Count < 4) && gliding.Elapsed < TimeSpan.FromSeconds(5))
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Refresh();
            lights.Add(window.GetVisualDescendants().OfType<Border>().Single(b => b is { Width: 130, Height: 12 }).Bounds.X);
            Thread.Sleep(10);
        }
        Check(Filled() is > 384 and < 394 && lights.Count >= 4, "the bar glides to its place and a light keeps moving");
        Frame("progress");
        Escape();
        Check(Has("Stop installing Halo 3?") && ButtonFor("Close") == null && engine.Busy, "Escape asks first");
        Frame("stop");
        Enter();
        Check(!Has("Stop installing Halo 3?") && engine.Busy && Has("INSTALLING... 65%"), "Enter keeps going");
        window.ControllerPress(Pad.B);
        Refresh();
        Check(Has("Stop installing Halo 3?") && engine.Busy, "controller Back asks before cancelling setup");
        window.ControllerPress(Pad.A);
        Refresh();
        Check(!Has("Stop installing Halo 3?") && engine.Busy, "the default controller choice keeps going");
        window.ControllerPress(Pad.A);
        Refresh();
        Check(Has("Stop installing Halo 3?") && engine.Busy, "activating Cancel also asks first");
        window.ControllerPress(Pad.B);
        Refresh();
        Check(!Has("Stop installing Halo 3?") && engine.Busy, "controller Back dismisses the stop prompt");
        Press("Cancel");
        Press("Stop");
        WaitFor(() => !engine.Busy && Has("HALO 3 Selected") && Has("DISC 2 Selected") && Has("HALO 3   +   ODST") &&
            ButtonFor("INSTALL") != null, "stopping goes back to the same discs");
        Check(store.Current.Halo3.Install == null && store.Current.Odst.Install == null, "nothing was installed");
        Check(deployments == 0, "cancelled setup never attempts desktop installation");
        Press("INSTALL");
        WaitFor(() => Has("INSTALLING... 65%"), "and can start again from there");
        window.Close();
        Refresh();
        Check(!closed && ButtonFor("Stop and exit") != null && engine.Busy, "closing the window asks first");
        Press("Keep going");
        window.Close();
        Refresh();
        jobs.Continue.SetResult(true);
        WaitFor(() => !engine.Busy && Has("PLAY"), "installation completes behind the question");
        Check(!closed && ButtonFor("Stop and exit") == null && window.Title == "Halo Reloaded" && store.Current.Halo3.Install != null &&
            store.Current.Odst.Install != null, "the question goes away when there is nothing left to stop");

        WaitFor(() => Has("Game setup complete") && Has("destination is already in use"), "optional desktop conflict after both games succeed");
        Check(deployments == 1 && File.ReadAllText(desktop.Target) == "unowned" && !desktop.Exists,
            "existing launcher stays untouched and ODST installs");
        Press("OK");
        Drop(h3Image);
        WaitFor(() => Has("Halo 3 is already installed"), "an installed game does not need its disc");
        Press("OK");
        Drop(junk);
        WaitFor(() => Has("That can’t be used here"), "explain an unusable file");
        Frame("message");
        Enter();
        Check(!Has("That can’t be used here"), "Enter closes a message");

        // Settings keep changes on every way out, and Escape goes back one step.
        string config = store.Paths(Title.Halo3, store.Current.Halo3.Install).Config;
        // The same groups as the released game, so the layout is tested at its real size.
        string manifest = Path.Combine(store.Current.Halo3.Install!.Directory, "recomplauncher.json");
        object Field(string group, string key) => new Dictionary<string, object>
        {
            ["group"] = group, ["label"] = group + " option", ["defaults"] = new Dictionary<string, string> { [key] = "50" },
            ["slider"] = new { key, min = 0, max = 100, step = 1 }
        };
        File.WriteAllText(manifest, System.Text.Json.JsonSerializer.Serialize(new { repo = Title.Halo3.Repo, settings = new[] {
            new Dictionary<string, object> { ["group"] = "Display", ["label"] = "Window mode",
                ["defaults"] = new Dictionary<string, string> { ["display/window_mode"] = "fullscreen" },
                ["choices"] = new[] { "fullscreen", "borderless", "windowed" }.Select(mode => new {
                    label = char.ToUpper(mode[0]) + mode[1..], set = new Dictionary<string, string> { ["display/window_mode"] = mode } }) },
            Field("Gameplay", "camera/fov"), Field("Audio", "audio/master"), Field("Controls", "input/mouse"),
            Field("Multiplayer", "bots/skill") } }));
        Press("Settings");
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First(v => v.Content is StackPanel);
        Check(scroll.Extent.Height <= scroll.Viewport.Height + 1, "settings fit without scrolling");
        Frame("settings");
        Press("Display");
        window.GetVisualDescendants().OfType<ComboBox>().First().SelectedIndex = 1;
        Refresh();
        Check(Ini.Read(config).GetValueOrDefault("display/window_mode") == "borderless", "a choice is saved at once");
        Frame("settings-display");
        Escape();
        Press("Audio");
        var slider = window.GetVisualDescendants().OfType<Slider>().Single();
        slider.Value = 30;
        slider.Value = 40;
        Refresh();
        Check(!Ini.Read(config).ContainsKey("audio/master"), "a moving slider does not write every value");
        Pump(400);
        Check(Ini.Read(config)["audio/master"] == "40", "a slider is saved when it stops");
        slider.Value = 70;
        Escape();
        Check(Has("Halo 3 settings") && Ini.Read(config)["audio/master"] == "70", "Escape saves and goes back");
        Press("Display");
        window.GetVisualDescendants().OfType<ComboBox>().First().SelectedIndex = 1;
        window.Close();
        Check(closed && Ini.Read(config)["display/window_mode"] == "borderless", "closing the launcher saves too");
        Open();
        Press("Settings");
        Press("Display");
        window.GetVisualDescendants().OfType<ComboBox>().First().SelectedIndex = 2;
        File.SetAttributes(config, FileAttributes.ReadOnly);
        bool refused = false;
        try { using var probe = File.OpenWrite(config); }
        catch (UnauthorizedAccessException) { refused = true; }
        Escape();
        if (refused && Has("Settings weren’t saved"))
        {
            Press("OK");
            Check(!Has("Settings weren’t saved") && ButtonFor("PLAY") != null, "a failed save is reported once");
            Press("Settings");
        }
        File.SetAttributes(config, FileAttributes.Normal);
        Check(Has("Halo 3 settings"), "settings stay usable");
        Press("Remove game");
        Frame("remove");
        Enter();
        Check(Has("Remove Halo 3?") && store.Current.Halo3.Install != null, "Enter never confirms a removal");
        Escape();
        Check(Has("Halo 3 settings"), "back to Settings");

        string disc = store.Current.Halo3.Install!.Disc!;
        Press("Game files");
        WaitFor(() => Has("Some achievements missing") && ButtonFor("Choose Disc 2 ISO") != null, "a problem is named beside its fix");
        Frame("files-incomplete");
        Escape();
        var catalogue = new byte[14 + 79 * 36];
        "XACH"u8.CopyTo(catalogue);
        catalogue[13] = 79;
        for (int i = 0; i < 79; i++) catalogue[15 + i * 36] = (byte)(i + 1);
        var active = store.Paths(Title.Halo3, store.Current.Halo3.Install);
        File.WriteAllBytes(PlayerRecord.Catalogue(active.Dlc), catalogue);
        Press("Game files");
        WaitFor(() => Has("launcher-dlc") && !Has("Some achievements missing"), "file overview");
        Check(ButtonFor("Locate extracted game disc") != null && ButtonFor("Locate installed DLC") != null &&
            ButtonFor("Switch profile") != null && !Has("?") && !Has("Missing"), "named controls and no damaged characters");
        Frame("files");
        Drop(dump);
        WaitFor(() => store.Current.Halo3.Install!.Disc == dump && Has("Halo 3 files"), "a disc dropped on the overview replaces the current one");
        chosen = disc;
        Press("Locate extracted game disc");
        WaitFor(() => store.Current.Halo3.Install!.Disc == disc && Has("Halo 3 files"), "change it back");
        Escape();
        Escape();
        Check(!Has("Halo 3 settings"), "a second Escape closes Settings");
        foreach (string copy in new[] { dump, second }) Directory.Delete(copy, true);
        Directory.Move(disc, disc + "-moved");
        Press("Settings");
        Press("Game files");
        Check(!Has("Missing") && store.Current.Halo3.Install!.Disc == disc + "-moved", "a renamed disc folder is found again without a question");
        Escape();
        Escape();
        string away = Path.Combine(temp.Folder("Other drive"), "disc files");
        Directory.Move(disc + "-moved", away);
        Press("Settings");
        Press("Game files");
        WaitFor(() => Has("Missing") && ButtonFor("Choose game disc ISO") != null, "a missing disc is marked");
        Frame("files-missing");
        Press("Back");
        Press("Repair game files");
        Check(Has("Halo 3 files missing") && ButtonFor("Choose folder") != null, "repair needs the disc first");
        Escape();
        Escape();
        Press("PLAY");
        WaitFor(() => Has("Halo 3 files missing"), "Play says what is missing");
        Frame("play-missing");
        chosen = temp.Folder("Other drive");
        Press("Choose folder");
        WaitFor(() => store.Current.Halo3.Install!.Disc == away && !Has("files missing"), "the disc is found inside the chosen folder");
        string spare = temp.Folder("Spare copy");
        foreach (var (name, text) in Fixtures.Files(Title.Halo3, "v1.0.0", OperatingSystem.IsWindows())) Fixtures.Write(spare, name, text);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path.Combine(spare, Title.Halo3.EntryName(false)), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string inside = Fixtures.Disc(Path.Combine(spare, "disc"), Title.Halo3);
        Directory.Move(away, away + "-2");
        Press("PLAY");
        WaitFor(() => Has("Halo 3 files missing"), "missing again");
        chosen = spare;
        Press("Choose folder");
        WaitFor(() => store.Current.Halo3.Install!.Disc == inside && !Has("files missing"), "another copy of the game can supply its disc");
        Directory.Delete(spare, true);
        Press("PLAY");
        WaitFor(() => Has("Halo 3 files missing"), "missing again");
        Drop(h3Image);
        WaitFor(() => Has("HALO 3 Selected") && Has("DISC 2 Installed"), "a disc image dropped there opens setup");
        Press("Cancel");
        Directory.Move(away + "-2", disc);
        store.Change(Title.Halo3, s => s with { Install = s.Install! with { NeedsSetup = true, Disc = disc }, LastDisc = disc });
        Refresh();
        window.Close();
        Open();
        Press("SET UP");
        Check(Has("Halo 3 needs setup") && ButtonFor("Set up") != null && ButtonFor("Use other files") != null, "setup with the files already here");
        Frame("needs-setup");
        int callsBeforePrepare = jobs.Called.Count;
        Press("Set up");
        WaitFor(() => !engine.Busy && !store.Current.Halo3.Install!.NeedsSetup && ButtonFor("PLAY") != null,
            "preparing the existing folder returns to Play");
        Check(jobs.Called.Skip(callsBeforePrepare).Any(c => c.Arguments.Contains("--prepare")) &&
            store.Current.Halo3.Install!.Disc == disc, "setup actually prepares the selected disc");
        window.Close();
        Open();

        Press("Menu");
        Frame("menu");
        Press("Close Menu");
        Type(Key.Tab, PhysicalKey.Tab);
        Type(Key.Tab, PhysicalKey.Tab);
        Frame("keyboard-library");

        // Arrow keys reach every row, and holding Enter does not run through the next dialog.
        Press("Settings");
        Type(Key.Down, PhysicalKey.ArrowDown);
        Check(ButtonFor("Display")!.IsFocused, "Down starts at the first row");
        Frame("keyboard");
        Type(Key.Down, PhysicalKey.ArrowDown);
        Type(Key.Up, PhysicalKey.ArrowUp);
        Type(Key.Up, PhysicalKey.ArrowUp);
        Check(ButtonFor("Close")!.IsFocused, "Up reaches Close");
        Escape();

        jobs.Version = "v2.0.0";
        jobs.Notes = "### New\n- **Custom games** load faster\n- Fixed the score screen\n### Downloads\n- file.zip";
        Press("Check for Halo 3 updates");
        WaitFor(() => ButtonFor("Update Halo 3") != null, "update result");
        Type(Key.Down, PhysicalKey.ArrowDown);
        Down(Key.Enter, PhysicalKey.Enter);
        Refresh();
        Check(ButtonFor("What’s new") != null && !Has("Custom games load faster"), "the question comes first");
        Frame("update");
        Press("What’s new");
        Check(Has("•  Custom games load faster") && !Has("file.zip") && ButtonFor("What’s new") == null, "the notes open in place");
        Frame("update-notes");
        Press("Full release notes");
        Check(opened?.AbsoluteUri == "https://github.com/madebyjordan/halo-3-reloaded/releases/tag/v2.0.0", "full notes for that version");
        Type(Key.Down, PhysicalKey.ArrowDown);
        Down(Key.Enter, PhysicalKey.Enter);
        Refresh();
        Check(ButtonFor("Later") != null && !engine.Busy, "a held Enter does not start the update");
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Press("Later");

        foreach (int exit in new[] { 6, 3 })
        {
            jobs.Exit = exit;
            Press("PLAY");
            WaitFor(() => Has("Halo 3 closed unexpectedly"), "one dialog for every failed launch");
            Check(Has("Exit code " + exit) && ButtonFor("Open log folder") != null && ButtonFor("Report an issue") != null,
                "what happened and what to do");
            if (exit == 6) Frame("crash");
            Press("Copy details");
            WaitFor(() => Has("Copied"), "copy confirmation");
            string text = window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() ?? "";
            Check(text.Contains("Exit code " + exit) && text.Contains("Halo 3: v1.0.0, Stable, installed here") &&
                !text.Contains(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "useful, private support details");
            Press("Report an issue");
            Check(opened?.AbsoluteUri.StartsWith("https://github.com/madebyjordan/halo-3-reloaded/issues/new?template=bug_report.yml&version=v1.0.0&logs=") == true &&
                Uri.UnescapeDataString(opened.Query).Contains("Exit code " + exit), "the game's own report form, filled in");
            if (exit == 6) Press("Close");
            else
            {
                jobs.Exit = 0;
                Press("Play again");
                WaitFor(() => !engine.Busy && !Has("closed unexpectedly") && ButtonFor("PLAY") != null, "try again from the dialog");
            }
        }
        jobs.Exit = 0;

        // The game's own record of its last sign-in replaces the general advice.
        string signIn = Path.Combine(engine.Profiles.Halo3.Paths.Data, "signin.json"), tag = engine.Profiles.Name;
        void SignInHelp(string? profile, string online = "", string status = "")
        {
            if (profile != null) File.WriteAllText(signIn, $"{{\"profile\":\"{profile}\",\"online\":\"{online}\"," +
                $"\"status\":\"{status}\",\"detail\":\"why\"}}\n");
            Press("Menu");
            Press("Help");
            Press("Trouble signing in?");
        }
        void Leave() { Press("Return to library"); Refresh(); }
        SignInHelp(null);
        Check(Has("Repair profile"), "general advice without a record");
        Leave();
        SignInHelp(tag, "", "taken");
        Check(Has(tag + " is taken on Halo 3 Online") && Has("Switch profile") && !Has("Repair profile"),
            "a refused sign-in says why and offers what helps");
        Frame("sign-in-taken");
        Press("Copy details");
        WaitFor(() => Has("Copied"), "copied sign-in details");
        string signInText = window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() ?? "";
        Check(signInText.Contains("Halo 3 Online: refused, taken (") && !signInText.Contains(tag), "the reason, and no player name");
        Press("Check my profile");
        WaitFor(() => Has("Couldn’t sign in"), "the profile shows a failed sign-in");
        Escape();
        Press("Close Menu");
        SignInHelp(tag, "Other Name", "ok");
        Check(Has("Halo 3 signs in as Other Name"), "a different online name is explained");
        Frame("sign-in-other-name");
        Press("Check my profile");
        WaitFor(() => Has("Signed in as Other Name"), "the profile shows the online name");
        Frame("sign-in-profile");
        Escape();
        Press("Close Menu");
        SignInHelp("Somebody", "Somebody", "ok");
        Check(Has("Repair profile") && !Has("Somebody"), "another player's record is not shown");
        Leave();
        SignInHelp(tag, "", "update");
        Check(Has("Check for Halo 3 updates"), "an old game is offered its update");
        Leave();
        foreach (string bad in new[] { "{ broken", "[]", "{\"profile\":1,\"status\":\"ok\"}", new string(' ', 9000) })
        {
            File.WriteAllText(signIn, bad);
            Check(SignInRecord.Read(engine.Profiles.Halo3) == null, "an unreadable record is ignored");
        }
        File.Delete(signIn);

        // A broken program is repaired, not tried again, and the broken copy is not kept as a version to return to.
        foreach (string damage in new[] { "part", "entry", "start" })
        {
            var broken = store.Current.Halo3.Install!;
            bool windows = OperatingSystem.IsWindows();
            if (damage == "part") File.Delete(Path.Combine(broken.Directory, windows ? "bin/halo3.exe" : "usr/bin/halo3"));
            if (damage == "entry") File.Delete(broken.Entry);
            (jobs.Exit, jobs.ExitMessage) = (1, damage == "start" ? "Failed to start Halo 3 (Windows error 216)." : "");
            if (damage == "start") engine.Store.Save(store.Current with { Offline = true });
            Press("PLAY");
            WaitFor(() => Has("Halo 3 is damaged"), "a broken program is recognized: " + damage);
            Check(ButtonFor("Play again") == null && ButtonFor("Copy details") != null, "only what helps is offered");
            if (damage == "part") Frame("damaged");
            jobs.Pause = false;
            Press(damage == "start" ? "Go online and repair" : "Repair");
            WaitFor(() => !engine.Busy && ButtonFor("PLAY") != null && !Has("damaged"), "one press repairs it");
            var repaired = store.Current.Halo3;
            Check(repaired.Install!.Entry != broken.Entry && File.Exists(repaired.Install.Entry) && repaired.Previous == null &&
                !File.Exists(broken.Entry) && !store.Current.Offline, "the repaired program replaces the broken one");
        }
        (jobs.Exit, jobs.ExitMessage) = (0, "");
        store.Change(Title.Halo3, slot => slot with { Previous = slot.Install });
        Press("Settings");
        Check(!Has("Return to"), "a copy of the same version from an earlier repair is not offered");
        Escape();
        store.Change(Title.Halo3, slot => slot with { Previous = null });

        jobs.FailNext = true;
        Press("Settings");
        Press("Repair game files");
        Frame("repair");
        Press("Repair");
        WaitFor(() => Has("Halo 3 wasn’t changed") && ButtonFor("Open log folder") != null, "a failed repair keeps the game and offers its log");
        Frame("setup-failed");
        Press("Report an issue");
        Check(opened?.AbsoluteUri.StartsWith(LauncherRelease.Project + "/issues/new?body=") == true, "setup problems go to the launcher");
        Enter();
        Check(!Has("Halo 3 wasn’t changed") && ButtonFor("PLAY") != null, "back to a working library");

        // Stop and exit does both with one confirmation.
        jobs.Pause = true;
        jobs.Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Press("Settings");
        Press("Repair game files");
        Press("Repair");
        WaitFor(() => Has("REPAIRING... 55%"), "repair is named");
        var before = store.Current.Halo3;
        window.Close();
        Refresh();
        Press("Stop and exit");
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (!closed && limit.Elapsed < TimeSpan.FromSeconds(5)) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Check(closed && store.Current.Halo3 == before && File.Exists(before.Install!.Entry), "exit keeps the installed game");

        // A copy installed elsewhere is never described as an account link.
        var owned = new LibraryStore(temp.Folder("owned"));
        var game = store.Current.Halo3.Install!;
        owned.Save(owned.Current.With(Title.Halo3, new Slot(game with { Managed = false, Version = "Linked" })));
        engine = new GameLibrary(owned, jobs, jobs);
        Open();
        Check(!Has("Unknown version") && !Has("Linked"), "a missing version needs no words");
        Frame("own-copy");
        Press("Settings");
        Check(Has("Your own copy") && ButtonFor("Remove from launcher") != null && !Has("ink"), "no linking language in settings");
        Frame("own-settings");
        Press("Remove from launcher");
        Check(Has("Nothing is deleted."), "removal from the launcher is safe");
        Press("Remove from launcher");
        Check(owned.Current.Halo3.Install == null && File.Exists(game.Entry), "the copy itself stays");
        Drop(game.Directory);
        WaitFor(() => owned.Current.Halo3.Install != null && ButtonFor("PLAY") != null, "a game folder dropped on the window is added");
        Check(owned.Current.Halo3.Install is { Managed: false } added && added.Entry == game.Entry, "add the dropped copy in place");
        Drop(game.Entry);
        WaitFor(() => Has("Halo 3 is already installed"), "the same copy again changes nothing");
        Press("OK");
        window.Close();

        // Install ODST beside an existing Halo 3 even with a conflicting launcher destination.
        var original = owned.Current.Halo3.Install;
        owned.Change(Title.Odst, s => s with { LastDisc = extracted });
        jobs = new Fixtures();
        engine = new GameLibrary(owned, jobs, jobs);
        Open();
        window.BeginSetup(Title.Odst);
        Press("INSTALL");
        WaitFor(() => !engine.Busy && Has("Game setup complete") && Has("destination is already in use"),
            "ODST finishes despite a conflicting desktop launcher");
        Check(owned.Current.Odst.Install != null && owned.Current.Halo3.Install == original &&
            File.ReadAllText(desktop.Target) == "unowned", "keep Halo 3 and the unowned launcher intact");
        Press("OK");
        Check(ButtonFor("PLAY") != null, "ODST ready after optional desktop warning");
        window.Close();
    }
}
