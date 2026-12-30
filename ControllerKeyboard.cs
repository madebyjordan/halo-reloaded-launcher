using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static HaloReloaded.Paper;

namespace HaloReloaded;

internal sealed partial class LauncherWindow
{
    private const string PadKeys = "1234567890" +
                                   "QWERTYUIOP" +
                                   "ASDFGHJKL<" +
                                   "^ZXCVBNM >";
    private UniformGrid? padKeyboard;
    private TextBox? typing;
    private bool uppercase;
    private int keyIndex;

    private Control? KeyboardPrompt(Control? old, Control? current)
    {
        if (padKeyboard == null) return null;
        if (old is Border { Child: TextBlock last }) last.Margin = default;
        if (current is not Border { Child: TextBlock { Text.Length: 1 } letter }) return null;
        letter.Margin = new Thickness(22, 0, 0, 0);
        var glyph = PadGlyph(Pad.A, 22);
        glyph.HorizontalAlignment = HorizontalAlignment.Left;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        glyph.Margin = new Thickness(2, 0, 0, 0);
        return glyph;
    }

    private void OpenPadKeyboard(TextBox input)
    {
        if (input.Parent is not StackPanel panel) return;
        typing = input;
        padKeyboard = new UniformGrid { Columns = 10, Rows = 4, IsHitTestVisible = false };
        panel.Children.Insert(panel.Children.IndexOf(input) + 1, padKeyboard);
        uppercase = true;
        keyIndex = PadKeys.IndexOf('A');
        foreach (char symbol in PadKeys)
        {
            string key = symbol switch
            {
                '^' => "Shift", ' ' => "Space", '<' => "Del", '>' => "Done", _ => symbol.ToString()
            };
            Pad shortcut = symbol switch { '^' => Pad.Y, '<' => Pad.X, '>' => Pad.Menu, _ => Pad.None };
            padKeyboard.Children.Add(new Border
            {
                Background = Ink("#203549"), Height = 46, Margin = new Thickness(2),
                Child = shortcut == Pad.None ? Label(key, key.Length == 1 ? 23 : 17, Ice, align: TextAlignment.Center) :
                    new Viewbox { Width = 52, StretchDirection = StretchDirection.DownOnly, Child = PadCaption(shortcut, key) }
            });
        }
        FocusPad(padKeyboard.Children[keyIndex]);
        DrawPadHints();
    }

    private void ClosePadKeyboard()
    {
        if (padKeyboard?.Parent is StackPanel panel) panel.Children.Remove(padKeyboard);
        padKeyboard = null;
        typing = null;
    }

    private void TypeWithPad(Pad key)
    {
        if (padKeyboard == null || typing == null) return;
        if (key == Pad.A) key = PadKeys[keyIndex] switch { '^' => Pad.Y, '<' => Pad.X, '>' => Pad.Menu, _ => Pad.A };
        var text = typing.Text ?? "";
        switch (key)
        {
            case Pad.Left: keyIndex += keyIndex % 10 == 0 ? 9 : -1; break;
            case Pad.Right: keyIndex += keyIndex % 10 == 9 ? -9 : 1; break;
            case Pad.Up: keyIndex = (keyIndex + 30) % 40; break;
            case Pad.Down: keyIndex = (keyIndex + 10) % 40; break;
            case Pad.X:
                if (text.Length > 0) typing.Text = text[..^1];
                break;
            case Pad.Y:
                uppercase = !uppercase;
                for (int i = 0; i < PadKeys.Length; i++)
                    if (char.IsLetter(PadKeys[i])) ((TextBlock)((Border)padKeyboard.Children[i]).Child!).Text = Letter(i);
                break;
            case Pad.A:
                if (text.Length < typing.MaxLength) typing.Text = text + Letter(keyIndex);
                break;
            case Pad.Menu:
            case Pad.B:
                var input = typing;
                ClosePadKeyboard();
                FocusPad(key == Pad.Menu ? PadTargets().SkipWhile(c => c != input).Skip(1).FirstOrDefault() ?? input : input);
                return;
        }
        typing.CaretIndex = typing.Text?.Length ?? 0;
        FocusPad(padKeyboard.Children[keyIndex]);

        string Letter(int i) => (uppercase ? PadKeys[i] : char.ToLowerInvariant(PadKeys[i])).ToString();
    }
}
