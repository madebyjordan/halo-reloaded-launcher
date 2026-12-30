using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using SkiaSharp;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace HaloReloaded;

// Paper "launcher" page. Keep the 1280 × 720 coordinates in one viewbox.
// Only the artwork comes from the board. Text, hit areas and progress are live controls.
internal static class Paper
{
    public const string Ice = "#D8F3FF";
    public const string Gray = "#B3AEAEAE";
    public const string White = "#FFFFFF";
    public const string Blue = "#B3A8C1E1";
    public const string Gold = "#B3D2C179";
    public static FontFamily Font { get; internal set; } = new("Conduit Std,ConduitITCStd,Bahnschrift,DejaVu Sans Condensed,Liberation Sans,Arial");
    private static readonly Dictionary<string, Bitmap> Art = new();
    private static readonly Dictionary<string, IBrush> Brushes = new();
    private static readonly Cursor Hand = new(StandardCursorType.Hand);

    public static IBrush Ink(string color)
    {
        if (!Brushes.TryGetValue(color, out var brush)) Brushes[color] = brush = new SolidColorBrush(Color.Parse(color));
        return brush;
    }

    private static Stream Open(string name) => AssetLoader.Open(new Uri("avares://HaloReloaded/Art/" + name));

    public static WindowIcon WindowIcon()
    {
        using var stream = Open("HaloReloaded.ico");
        return new WindowIcon(stream);
    }

    public static Image Graphic(string name, double w, double h)
    {
        if (!Art.TryGetValue(name, out var bitmap))
        {
            using var stream = Open(name + ".png");
            Art[name] = bitmap = new Bitmap(stream);
        }
        return new Image { Source = bitmap, Width = w, Height = h, Stretch = Stretch.Fill, IsHitTestVisible = false };
    }

    // Match the source's gradient, difference blend and dimmer installation layer.
    // Rasterize a static background once per state, never once per progress event.
    public static Image Backdrop(Title title, bool install)
    {
        string key = title.Key + (install ? "-setup" : "-home");
        if (!Art.TryGetValue(key, out var bitmap))
        {
            bool blue = title == Title.Halo3;
            using var stream = Open(title.Key + ".jpg");
            using var photo = SKBitmap.Decode(stream);
            using var target = new SKBitmap(new SKImageInfo(1280, 720, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(target);
            using var gradient = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, 720),
                [SKColors.Black, blue ? new SKColor(14, 26, 37) : new SKColor(9, 9, 9)], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = gradient };
            canvas.DrawRect(0, 0, 1280, 720, paint);
            byte opacity = (byte)(blue ? (install ? 65 : 125) : (install ? 28 : 59));
            using var layer = new SKPaint { Color = SKColors.White.WithAlpha(opacity), BlendMode = SKBlendMode.Difference };
            canvas.SaveLayer(layer);
            using var photoPaint = new SKPaint { FilterQuality = SKFilterQuality.Low };
            float left = blue ? -71 : -67;
            canvas.DrawBitmap(photo, new SKRect(left, -37, left + 1414, 757), photoPaint);
            canvas.DrawColor(blue ? new SKColor(30, 36, 37, 173) : new SKColor(68, 68, 68, 173), SKBlendMode.SrcOver);
            canvas.Restore();
            canvas.Flush();
            Art[key] = bitmap = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, target.GetPixels(),
                new PixelSize(1280, 720), new Vector(96, 96), target.RowBytes);
        }
        return new Image { Source = bitmap, Width = 1280, Height = 720, IsHitTestVisible = false };
    }

    public static T At<T>(this Canvas parent, T view, double x, double y) where T : Control
    {
        Canvas.SetLeft(view, x);
        Canvas.SetTop(view, y);
        parent.Children.Add(view);
        return view;
    }

    public static Canvas Surface(double width, double height) =>
        new() { Width = width, Height = height, Background = Avalonia.Media.Brushes.Transparent };

    public static TextBlock Label(string text, double size = 24, string color = White, FontWeight? weight = null,
        double tracking = 0, double? width = null, TextAlignment align = TextAlignment.Left)
    {
        var view = new TextBlock
        {
            Text = text, FontFamily = Font, FontSize = size, FontWeight = weight ?? FontWeight.Normal,
            Foreground = Ink(color), LetterSpacing = tracking, TextAlignment = align,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        if (width.HasValue) view.Width = width.Value;
        return view;
    }

    // Players without Conduit get a wider font. Keep the board position unless the text would pass the edge.
    public static T Within<T>(this Canvas parent, T view, double x, double y, double right = 1248) where T : Control =>
        parent.At(view, Math.Min(x, right - Breadth(view)), y);

    // A button has no size until it joins the window. Measure what is inside it.
    public static double Breadth(Control view)
    {
        if (view is Button { Content: Control content }) view = content;
        view.Measure(Size.Infinity);
        return Math.Ceiling(view.DesiredSize.Width);
    }

    public static Button Hit(string accessibleName, Control child, Action action, bool enabled = true)
    {
        var button = new Button
        {
            Content = child, Padding = new Thickness(0), Background = Avalonia.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch, Cursor = enabled ? Hand : Cursor.Default,
            IsEnabled = enabled, Focusable = enabled,
            // Shown for keyboard use only. Text gets a little room, larger shapes are outlined at their edge.
            FocusAdorner = new FuncTemplate<Control>(() =>
            {
                var outline = new Border
                {
                    BorderBrush = Ink("#99D8F3FF"), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(3),
                    Margin = child is TextBlock ? new Thickness(-7, -2) : default
                };
                // Clipping to the button would hide an outline that sits around it.
                AdornerLayer.SetIsClipEnabled(outline, false);
                return outline;
            }),
            Template = new FuncControlTemplate<Button>((b, _) =>
                new ContentPresenter { Content = b.Content, Background = Avalonia.Media.Brushes.Transparent })
        };
        AutomationProperties.SetName(button, accessibleName);
        button.Click += (_, _) => action();
        if (enabled)
        {
            button.PointerEntered += (_, _) => child.Opacity = .78;
            button.PointerExited += (_, _) => child.Opacity = 1;
            button.GotFocus += (_, e) =>
            {
                if (e.NavigationMethod == NavigationMethod.Tab && child is Panel p)
                    p.Background = Ink("#204AA6E2");
            };
            button.LostFocus += (_, _) => { if (child is Panel p) p.Background = Avalonia.Media.Brushes.Transparent; };
        }
        return button;
    }

    public static Button TextButton(string text, Action action, string color = Ice, double size = 24, bool enabled = true) =>
        Hit(text, Label(text, size, color), action, enabled);

    // A soft light that crosses the bar while work goes on, even when the bar itself waits.
    // The style stops with the view, so nothing keeps running after the screen changes.
    public static Control Shimmer(double width, double height)
    {
        const double band = 130;
        var light = new Border
        {
            Width = band, Height = height, Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, .5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, .5, RelativeUnit.Relative),
                GradientStops = [new(Color.Parse("#004AA6E2"), 0), new(Color.Parse("#704AA6E2"), .5), new(Color.Parse("#004AA6E2"), 1)]
            }
        };
        light.Styles.Add(new Style(x => x.OfType<Border>())
        {
            Animations =
            {
                new Animation
                {
                    Duration = TimeSpan.FromSeconds(2.2), IterationCount = IterationCount.Infinite,
                    Children =
                    {
                        new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Canvas.LeftProperty, -band) } },
                        new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Canvas.LeftProperty, width) } }
                    }
                }
            }
        });
        var view = new Canvas { Width = width, Height = height, ClipToBounds = true, IsHitTestVisible = false };
        view.Children.Add(light);
        return view;
    }

    // Drawn, because not every computer has a font with a tick.
    public static Control Tick(string color) => new ShapePath
    {
        Data = StreamGeometry.Parse("M1,7 L6,12 L15,1"), Stroke = Ink(color), StrokeThickness = 2.4, IsHitTestVisible = false
    };

    private static ShapePath Polygon(string path, string fill, string? stroke = null, double thickness = 0) =>
        new() { Data = StreamGeometry.Parse(path), Fill = Ink(fill), Stroke = stroke == null ? null : Ink(stroke), StrokeThickness = thickness };

    public static Button Primary(string text, Action action, bool small, bool enabled = true, Control? prompt = null)
    {
        var view = Surface(small ? 226 : 314, small ? 93 : 129);
        view.At(Polygon(small ? "M2.5,2.5 H223.5 V66 L199,90.5 H2.5 Z" :
            "M2.5,2.5 H311.5 V94 L279,126.5 H2.5 Z", "#00000000", Ice, small ? 4 : 4.6), 0, 0);
        double size = small ? 34 : 44;
        if (text.Length > 10) size = small ? 26 : 32;
        var caption = new StackPanel { Orientation = Orientation.Horizontal, Spacing = small ? 10 : 14 };
        if (prompt != null) caption.Children.Add(prompt);
        caption.Children.Add(Label(text, size, Ice, FontWeight.Bold, size * .1));
        view.At(new Viewbox
        {
            Width = view.Width - 32, Height = view.Height - 16,
            StretchDirection = StretchDirection.DownOnly, Child = caption
        }, 16, 8);
        return Hit(text, view, action, enabled);
    }

    public static Button CheckGameUpdates(Title game, Slot slot, Action action, bool offline)
    {
        const string steel = "#7D97A2";
        var view = Surface(48, 48);
        view.At(Polygon("M1,9 L9,1 H47 V39 L39,47 H1 Z", "#00000000", steel, 2), 0, 0);
        view.At(Polygon("M14.5,14 V20 H20.5 M14.5,20 C16.4,16.6 19.2,14.6 23,14.6 C28.9,14.6 33.5,19.3 33.5,25 " +
            "M33.5,34 V28 H27.5 M33.5,28 C31.6,31.4 28.8,33.4 25,33.4 C19.1,33.4 14.5,28.7 14.5,23",
            "#00000000", steel, 2), 0, 0);
        if (offline) view.Opacity = .4;
        string name = $"Check for {game.Name} updates";
        var button = Hit(name, view, action, !offline);
        ToolTip.SetTip(button, name + " · " + slot.Branch);
        return button;
    }

    public static Button Update(string version, Action action, Action<Action<double>>? bind = null, bool switching = false)
    {
        string name = (switching ? "Switch to " : "Update ") + version;
        var caption = Label(name.ToUpperInvariant(), 20, "#000000");
        caption.Measure(Size.Infinity);
        // Leave space for the check button even with a long beta tag. Progress uses the entire row.
        double width = bind == null ? Math.Clamp(Math.Ceiling(caption.DesiredSize.Width) + 40, 162, 248) : 290;
        string outline = FormattableString.Invariant($"M1,1 H{width - 1} V34 L{width - 15},54 H1 Z");
        var view = Surface(width, 55);
        view.At(Polygon(outline, "#EDAB32", "#FFBC6B", 2), 0, 0);
        if (bind != null)
        {
            var fill = view.At(Polygon(outline, "#FFC66B"), 0, 0);
            view.At(Label($"UPDATING TO {version} ...", 19, "#000000", width: 211), 22, 16);
            var number = view.At(Label("", 20, "#000000", width: 48, align: TextAlignment.Right), 222, 16);
            bind(amount =>
            {
                fill.Clip = new RectangleGeometry(new Rect(0, 0, 290 * amount, 55));
                number.Text = $"{(int)(100 * amount)}%";
            });
        }
        else view.At(new Viewbox { Width = width - 24, Height = 43, StretchDirection = StretchDirection.DownOnly,
            Child = caption }, 11, 6);
        return Hit(name, view, action, bind == null);
    }

    public static Button Disc(string text, bool filled, bool blue, Action action)
    {
        var tile = Surface(232, 282);
        var ink = blue ? "#B3628499" : "#B37C765E";
        tile.At(Polygon("M41,0 H230 V282 H0 V34 Z", blue ? "#E61A242F" : "#E61D1C18"), 0, 0);
        const string ring = "M96,2 A94,94 0 1 1 95.99,2 Z M96,63 A33,33 0 1 0 96.01,63 Z";
        tile.At(Polygon(ring, filled ? ink : "#00000000", ink, 4), 20, 20);
        tile.At(Label(text, 24, blue ? Blue : Gold, width: 222, align: TextAlignment.Center), 5, 232);
        var button = Hit(text, tile, action);
        button.Classes.Add("disc");
        return button;
    }

    public static Border ProfileBackdrop() => new()
    {
        Width = 1280, Height = 720,
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative),
            GradientStops = [new GradientStop(Color.Parse("#060709"), .25), new GradientStop(Color.Parse("#0E171E"), 1)]
        }
    };

    public static Border SelectedRow() => new()
    {
        Width = 474, Height = 71,
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, .5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, .5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse("#1AD8F3FF"), .4014),
                new GradientStop(Color.Parse("#0000557B"), .8726)
            ]
        }
    };
}
