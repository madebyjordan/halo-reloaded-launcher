using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using static HaloReloaded.Paper;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private Control? padFocus;
    private Button? setupFocus;
    private (Page Page, Title Game, Draft? Setup, string? Name) canvasChoice;
    private bool usingPad, picking;
    private WindowState beforeFullscreen;
    private bool CanUsePad => IsActive && IsVisible && IsEnabled && !closing && !launching && !picking &&
        WindowState != WindowState.Minimized;
    private ScrollViewer? DialogScroll => modal?.GetLogicalDescendants().OfType<ScrollViewer>().First();

    private async Task<string?> WithPicker(Func<Task<string?>> pick)
    {
        if (picking) return null;
        picking = true;
        try { return await pick(); }
        finally { picking = false; }
    }

    private void ToggleFullscreen()
    {
        if (WindowState == WindowState.FullScreen) WindowState = beforeFullscreen;
        else
        {
            beforeFullscreen = WindowState;
            WindowState = WindowState.FullScreen;
        }
        if (padHints.IsVisible) DrawPadHints();
    }

    internal void EnableGamepads()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        Gamepads? pads = null;
        void Stop()
        {
            timer.Stop();
            pads?.Dispose();
            pads = null;
            LeaveController();
        }
        Activated += (_, _) => timer.Start();
        Deactivated += (_, _) => Stop();
        Closed += (_, _) => Stop();
        timer.Tick += (_, _) =>
        {
            if (!CanUsePad)
            {
                pads?.Dispose();
                pads = null;
                return;
            }
            Pad action;
            try
            {
                pads ??= new Gamepads();
                bool connected = pads.Connected;
                action = pads.Poll();
                if (pads.Connected != connected)
                {
                    if (pads.Connected) DrawPadHints();
                    else LeaveController();
                }
                timer.Interval = TimeSpan.FromMilliseconds(pads.Connected ? 25 : 500);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or
                BadImageFormatException or InvalidOperationException)
            {
                // A missing optional native backend must not prevent keyboard or mouse use.
                Stop();
                return;
            }
            if (action != Pad.None) Safely(() => ControllerPress(action));
        };
    }

    private void LeaveController()
    {
        if (!usingPad && !padHints.IsVisible) return;
        usingPad = padHints.IsVisible = false;
        padHints.Children.Clear();
        if (primaryGlyph != null) primaryGlyph.IsVisible = false;
        ClosePadKeyboard();
        FocusPad(null);
        canvasChoice = default;
    }

    private void FocusPad(Control? target)
    {
        var keyPrompt = KeyboardPrompt(padFocus, target);
        if (padFocus != null) AdornerLayer.SetAdorner(padFocus, null);
        padFocus = target;
        if (target == null)
        {
            if (usingPad) DrawPadHints();
            return;
        }
        if (modal == null) canvasChoice = (page, selected, draft, AutomationProperties.GetName(target));
        if (padKeyboard == null) target.Focus();
        AdornerLayer.SetAdorner(target, new Border
        {
            IsHitTestVisible = false, BorderBrush = Ink(Ice), BorderThickness = new Thickness(3),
            Background = Ink("#284BBAFF"), CornerRadius = new CornerRadius(3), Child = keyPrompt
        });
        target.BringIntoView();
        if (usingPad && padKeyboard == null) DrawPadHints();
    }

    // Include nested controls such as the device list on the Profiles page, but not template parts.
    private Control[] PadTargets() => (modal ?? canvas).GetLogicalDescendants().OfType<Control>()
        .Where(c => (c is Button or Slider or ComboBox or TextBox) && c.IsEffectivelyEnabled && c.IsEffectivelyVisible)
        .ToArray();

    private static bool InView(Control control, ScrollViewer scroll) =>
        control.TranslatePoint(default, scroll) is { Y: >= 0 } p && p.Y + control.Bounds.Height <= scroll.Viewport.Height + 1;

    private void ScrollDialog(ScrollViewer scroll, bool down)
    {
        if (down) scroll.PageDown();
        else scroll.PageUp();
        UpdateLayout();
        if (padFocus != null && InView(padFocus, scroll))
        {
            DrawPadHints();
            return;
        }
        var visible = PadTargets().Where(c => InView(c, scroll));
        FocusPad(down ? visible.FirstOrDefault() : visible.LastOrDefault());
        if (padFocus == null) modal?.Focus();
    }

    // Draw replaces the entire canvas, including on asynchronous update checks.
    private void RefreshController()
    {
        if (!usingPad && !padHints.IsVisible) return;
        if (usingPad)
        {
            var targets = PadTargets();
            Control? target = null;
            if (DialogScroll is { } scroll)
            {
                UpdateLayout();
                // Leave long messages at the top. Never arm an action the player cannot see.
                var visible = targets.Where(c => InView(c, scroll)).ToArray();
                target = visible.FirstOrDefault(c => c.Classes.Contains(EnterAction))
                    ?? visible.FirstOrDefault(c => !c.Classes.Contains(LeaveAction))
                    ?? visible.FirstOrDefault();
            }
            else if (operation == null)
            {
                if (canvasChoice.Page == page && canvasChoice.Game == selected && canvasChoice.Setup == draft &&
                    canvasChoice.Name != null)
                    target = targets.FirstOrDefault(c => AutomationProperties.GetName(c) == canvasChoice.Name);
                target ??= page switch
                {
                    Page.Players => cards.FirstOrDefault(b => AutomationProperties.GetName(b) == "Use profile " + engine.Profiles.Name)
                        ?? cards.FirstOrDefault(),
                    Page.Library when draft != null => setupFocus,
                    Page.Library => targets.FirstOrDefault(b => Equals(b.Tag, selected)),
                    _ => targets.FirstOrDefault(b => Equals(b.Tag, page))
                };
            }
            else target = targets.FirstOrDefault(c => AutomationProperties.GetName(c) == "Cancel");
            FocusPad(target);
        }
        else DrawPadHints();
    }

    internal void ControllerPress(Pad key)
    {
        if (!CanUsePad || key == Pad.None) return;
        if (!usingPad)
        {
            usingPad = true;
            RefreshController();
        }
        if (key == Pad.View) { ToggleFullscreen(); return; }
        if (padKeyboard != null) { TypeWithPad(key); return; }
        if (key == Pad.B) { Back(); return; }
        if (modal == null)
        {
            if (operation != null)
            {
                if (key == Pad.A && padFocus is Button cancel) cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
            if (recoveryRequired) return;
            if (key == Pad.Menu)
            {
                if (page == Page.Library) ShowMenu();
                else CloseMenu();
                return;
            }
            if (key == Pad.Y && page != Page.Players) { SwitchProfile(); return; }
            if (key == Pad.X && page == Page.Library && draft == null) { ShowSettings(); return; }
            if (key is Pad.LB or Pad.RB)
            {
                int step = key == Pad.LB ? -1 : 1;
                if (page == Page.Players) PageProfiles(step);
                else if (page != Page.Library)
                    OpenPage(MenuPages[(Array.IndexOf(MenuPages, page) + step + MenuPages.Length) % MenuPages.Length]);
                else if (draft == null) Select(selected.Other, false);
                return;
            }
        }
        else if (key is Pad.LB or Pad.RB || (padFocus == null && key is Pad.Up or Pad.Down))
        {
            ScrollDialog(DialogScroll!, key is Pad.RB or Pad.Down);
            return;
        }
        if (padFocus is not { IsEffectivelyEnabled: true } current) return;
        if (key == Pad.A)
        {
            if (DialogScroll is { } scroll && !InView(current, scroll))
            {
                current.BringIntoView();
                return;
            }
            if (current.Tag is Title) PrimaryAction();
            else if (current.Tag is Page) MovePad(current, Pad.Right);
            else if (current is Button button) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else if (current is TextBox text) OpenPadKeyboard(text);
            return;
        }
        if (key is Pad.Left or Pad.Right)
        {
            int step = key == Pad.Left ? -1 : 1;
            if (current is ComboBox combo)
            {
                combo.SelectedIndex = Math.Clamp(combo.SelectedIndex + step, 0, combo.ItemCount - 1);
                return;
            }
            if (current is Slider slider)
            {
                slider.Value = Math.Clamp(slider.Value + step * slider.TickFrequency, slider.Minimum, slider.Maximum);
                return;
            }
        }
        if (key is Pad.Up or Pad.Down or Pad.Left or Pad.Right) MovePad(current, key);
    }

    private void MovePad(Control current, Pad key)
    {
        UpdateLayout();
        var targets = PadTargets();
        var origin = OnStage(current);
        bool horizontal = key is Pad.Left or Pad.Right;
        bool menu = modal == null && page is not (Page.Library or Page.Players);
        bool InMenuBody(Rect rect) => rect.Top >= 180 && rect.Left >= 480;
        if (menu && current.Tag is Page && key == Pad.Right)
        {
            var first = targets.FirstOrDefault(c => InMenuBody(OnStage(c)));
            if (first != null) FocusPad(first);
            return;
        }
        if (menu && InMenuBody(origin) && key == Pad.Left &&
            !targets.Select(OnStage).Any(r => InMenuBody(r) && r.Right <= origin.Left &&
                Math.Abs(r.Center.Y - origin.Center.Y) < 20))
        {
            FocusPad(targets.First(c => Equals(c.Tag, page)));
            return;
        }

        Control? next = null;
        double best = double.PositiveInfinity;
        foreach (var candidate in targets)
        {
            if (candidate == current) continue;
            var rect = OnStage(candidate);
            // Keep vertical movement in the current menu column.
            if (menu && !horizontal && origin.Top >= 180 && rect.Top >= 180 &&
                InMenuBody(origin) != InMenuBody(rect)) continue;
            // Settings sits inside the active game's band.
            if (origin.Intersects(rect) &&
                (current.Tag is Title && key == Pad.Right || candidate.Tag is Title && key == Pad.Left))
            {
                FocusPad(candidate);
                return;
            }
            double gap = key switch
            {
                Pad.Left => origin.Left - rect.Right, Pad.Right => rect.Left - origin.Right,
                Pad.Up => origin.Top - rect.Bottom, _ => rect.Top - origin.Bottom
            };
            if (gap < -6) continue;
            double offset = horizontal ? Math.Abs(rect.Center.Y - origin.Center.Y) : Math.Abs(rect.Center.X - origin.Center.X);
            double crossGap = offset - (horizontal ? rect.Height + origin.Height : rect.Width + origin.Width) / 2;
            if (horizontal && crossGap > 0) continue;
            double score = gap + Math.Max(0, crossGap) * .6 + offset * .08;
            if (score < best) { best = score; next = candidate; }
        }
        if (next?.Tag is Title game && game != selected) Select(game, false);
        else if (next?.Tag is Page section && section != page) OpenPage(section);
        else if (next != null) FocusPad(next);
        else if (!horizontal && DialogScroll is { } scroll) ScrollDialog(scroll, key == Pad.Down);
    }
}
