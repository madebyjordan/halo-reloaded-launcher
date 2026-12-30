using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static HaloReloaded.Paper;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    // The primary glyph participates in the caption layout. The other prompts follow
    // existing hit areas without changing their size or directional navigation.
    private readonly Canvas padHints = new() { IsHitTestVisible = false, IsVisible = false, ZIndex = 1 };
    private Button? primaryButton;
    private Border? primaryGlyph;

    private Button PrimaryWithPrompt(string text, Action action, bool small, bool enabled = true)
    {
        primaryGlyph = PadGlyph(Pad.A, small ? 34 : 44);
        primaryGlyph.IsVisible = false;
        return primaryButton = Primary(text, action, small, enabled, primaryGlyph);
    }

    private static Border PadGlyph(Pad key, double size = 30)
    {
        var (top, bottom) = key switch
        {
            Pad.A => ("#BBF68B", "#59BF50"),
            Pad.B => ("#FFA28B", "#F35848"),
            Pad.X => ("#92D7FF", "#399CEF"),
            Pad.Y => ("#FFE895", "#F3B52B"),
            _ => ("#304456", "#101B26")
        };
        bool shoulder = key is Pad.LB or Pad.RB;
        bool face = key is Pad.A or Pad.B or Pad.X or Pad.Y;
        Control content = Label(key.ToString(), size * (shoulder ? .65 : .76), face ? "#07111B" : Ice,
            FontWeight.Bold, align: TextAlignment.Center);
        if (key is Pad.Menu or Pad.View)
        {
            var icon = Surface(20, 20);
            if (key == Pad.Menu)
            {
                for (int y = 4; y <= 14; y += 5)
                    icon.At(new Border { Width = 16, Height = 2, Background = Ink(Ice) }, 2, y);
            }
            else
            {
                foreach (int shift in new[] { 0, 5 })
                    icon.At(new Border { Width = 12, Height = 10, BorderThickness = new Thickness(2),
                        BorderBrush = Ink(Ice), Background = Ink("#192632") }, 1 + shift, 2 + shift);
            }
            content = new Viewbox { Child = icon, Width = size * .7, Height = size * .7 };
        }
        return new Border
        {
            Tag = key, Width = shoulder ? size * 1.65 : size, Height = size, IsHitTestVisible = false,
            CornerRadius = new CornerRadius(shoulder ? 6 : size / 2),
            BorderBrush = Ink(face ? "#07111B" : "#B2CCE2"), BorderThickness = new Thickness(face ? 2 : 1.5),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative),
                GradientStops = [new GradientStop(Color.Parse(top), 0), new GradientStop(Color.Parse(bottom), 1)]
            },
            Child = content
        };
    }

    private static StackPanel PadCaption(Pad key, string text, double size = 28)
    {
        var caption = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        caption.Children.Add(PadGlyph(key, size));
        caption.Children.Add(Label(text, 21, Ice));
        return caption;
    }

    private Rect OnStage(Control c) => new(c.TranslatePoint(default, stage)!.Value, c.Bounds.Size);

    private void DrawPadHints()
    {
        padHints.Children.Clear();
        padHints.IsVisible = true;
        bool library = page == Page.Library && draft == null && operation == null;
        if (primaryGlyph != null)
            primaryGlyph.IsVisible = modal == null && primaryButton!.IsEffectivelyEnabled &&
                (padFocus == primaryButton || library && (padFocus == null || padFocus.Tag is Title));

        UpdateLayout();
        var targets = PadTargets();
        Button? Find(string name) => targets.OfType<Button>().FirstOrDefault(c => AutomationProperties.GetName(c) == name);
        void Before(Control target, Pad key, double size = 30)
        {
            var box = OnStage(target);
            var icon = PadGlyph(key, size);
            padHints.At(icon, box.Left - icon.Width - 7, box.Center.Y - size / 2);
        }

        if (DialogScroll is { } scroll)
        {
            if (padKeyboard != null && typing != null)
            {
                var field = OnStage(typing);
                padHints.At(PadCaption(Pad.B, "Hide", 24), field.Right - 80, field.Center.Y - 12);
                return;
            }
            var back = profileJob ? Find("Cancel") : recoveryRequired ? null :
                targets.FirstOrDefault(c => c.Classes.Contains(LeaveAction));
            if (back != null && InView(back, scroll))
            {
                if (profileJob) RowPrompt(back, Pad.B);
                else Before(back, Pad.B, 26);
            }
            if (scroll.Extent.Height > scroll.Viewport.Height)
            {
                var box = OnStage(scroll);
                padHints.At(PadGlyph(Pad.LB, 24), box.Right + 40, box.Top);
                padHints.At(PadGlyph(Pad.RB, 24), box.Right + 40, box.Bottom - 24);
            }
            if (padFocus != null && padFocus != back && InView(padFocus, scroll)) DrawFocusPrompt(padFocus);
            return;
        }

        if (operation != null)
        {
            if (Find("Cancel") is { } stop) After(stop, Pad.B);
            return;
        }
        var profile = page != Page.Players ? Find("Player profile") : null;
        if (profile != null)
        {
            var box = OnStage(profile);
            padHints.At(PadGlyph(Pad.Y, 32), box.Left + 33, box.Top + 29);
        }
        var settings = Find("Settings");
        if (settings != null) After(settings, Pad.X);
        var menu = Find("Menu") ?? Find("Close Menu");
        if (menu != null)
        {
            var box = OnStage(menu);
            if (page != Page.Players) Before(menu, page == Page.Library && draft != null ? Pad.Menu : Pad.B);
            var fullscreen = PadCaption(Pad.View, WindowState == WindowState.FullScreen ? "Windowed" : "Fullscreen");
            fullscreen.Measure(Size.Infinity);
            padHints.At(fullscreen, box.Left - fullscreen.DesiredSize.Width - 72, box.Center.Y - 14);
        }
        var cancel = page == Page.Library && draft != null ? Find("Cancel") : null;
        if (cancel != null) Before(cancel, Pad.B);
        if (page == Page.Players)
        {
            padHints.At(PadCaption(Pad.B, "Back"), 32, 646);
            if (Find("Previous") is { } previous) Before(previous, Pad.LB, 24);
            if (Find("Next") is { } next) After(next, Pad.RB, 24);
        }

        var bands = targets.Where(c => c.Tag is HaloReloaded.Title or Page).ToArray();
        if (bands.Length > 1)
        {
            var first = OnStage(bands[0]);
            var last = OnStage(bands[^1]);
            padHints.At(PadGlyph(Pad.LB, 24), first.Left + 30, first.Top - 36);
            padHints.At(PadGlyph(Pad.RB, 24), last.Left + 30, last.Bottom + 12);
        }
        // A dedicated shortcut already marks these controls. Avoid stacking two badges on one label.
        if (padFocus != null && padFocus != primaryButton && padFocus.Tag is not HaloReloaded.Title &&
            padFocus != settings && padFocus != profile && padFocus != cancel && (padFocus != menu || page == Page.Players))
            DrawFocusPrompt(padFocus);
    }

    private void After(Control target, Pad key, double size = 30)
    {
        var box = OnStage(target);
        padHints.At(PadGlyph(key, size), box.Right + 7, box.Center.Y - size / 2);
    }

    private void RowPrompt(Control target, Pad key)
    {
        var box = OnStage(target);
        padHints.At(PadGlyph(key, 28), box.Right - 36, box.Center.Y - 14);
    }

    private void DrawFocusPrompt(Control target)
    {
        var box = OnStage(target);
        if (target is Slider or ComboBox)
        {
            padHints.At(Label("‹  ›", 26, Ice, FontWeight.Bold), box.Left - 41, box.Center.Y - 16);
            return;
        }
        if (target is TextBox || target.Tag is Page || target.Classes.Contains("action-row"))
        {
            RowPrompt(target, Pad.A);
            return;
        }
        if (target is Button button && cards.Contains(button))
            padHints.At(PadGlyph(Pad.A), box.Right - 39, box.Top + 9);
        else if (target.Classes.Contains("disc"))
            padHints.At(PadGlyph(Pad.A, 40), box.Center.X - 20, box.Top + 96);
        else if (target.Classes.Contains("profile-row"))
            padHints.At(PadGlyph(Pad.A, 26), box.Left + 34, box.Top + 18);
        else if (box.Right + 36 <= stage.Width && !canvas.Children.OfType<Button>()
            .Any(c => c != target && c.Bounds.Intersects(new Rect(box.Right + 1, box.Center.Y - 13, 33, 26))))
            After(target, Pad.A, 26);
        else
            padHints.At(PadGlyph(Pad.A, 26), box.Center.X - 13, box.Top - 28);
    }
}
