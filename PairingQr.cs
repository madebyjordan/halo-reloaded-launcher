using System.Collections;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using QRCoder;

namespace HaloReloaded;

// Draw locally, including the encoder's four-module white border. No credentials or profile data in the URI.
internal sealed class PairingQr : Control
{
    private readonly BitArray[] rows;
    private readonly int scale;

    internal PairingQr(string code)
    {
        using var data = QRCodeGenerator.GenerateQrCode("haloreloaded://link/" + code, QRCodeGenerator.ECCLevel.M);
        rows = data.ModuleMatrix.ToArray();
        scale = 252 / rows.Length;
        Width = Height = rows.Length * scale;
        AutomationProperties.SetName(this, "Android profile link QR code");
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows.Length; x++)
                if (rows[y][x]) context.FillRectangle(Brushes.Black, new Rect(x * scale, y * scale, scale, scale));
    }
}
