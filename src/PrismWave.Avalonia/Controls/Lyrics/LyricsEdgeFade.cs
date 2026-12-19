using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace PrismWave.Avalonia.Controls.Lyrics;

internal static class LyricsEdgeFade
{
    // Two small, shared alpha textures. The viewport stretches with the window, not the text.
    private const int Size = 256;
    private const double Top = 0.14;
    private const double Bottom = 0.18;
    private const double Horizontal = 0.075;
    private const double SideBand = Horizontal / (1 + Horizontal);
    internal static readonly IBrush NormalMask = CreateMask(false);
    internal static readonly IBrush BlurMask = CreateMask(true);
    internal static readonly IBrush BottomMask = CreateBottomMask();

    internal static Rect MaskBounds(Rect viewport, Rect ink, double offset)
    {
        // Slide the left ramp in over the leading padding, before any letter crosses the clip.
        // A paused line keeps its current offset; the next line starts with the ramp outside.
        var progress = Smooth(offset / Math.Max(1, -viewport.Left));
        var extra = viewport.Width * Horizontal * (1 - progress);
        var mask = new Rect(viewport.Left - extra, viewport.Top, viewport.Width + extra, viewport.Height);
        var side = mask.Width * SideBand;
        return ink.Top < viewport.Top + viewport.Height * Top ||
               ink.Bottom > viewport.Bottom - viewport.Height * Bottom ||
               ink.Right > viewport.Right - side || (offset > 0 && ink.Left < mask.Left + side)
            ? mask : default;
    }

    private static IBrush CreateBottomMask()
    {
        // The last 2% is transparent before the stage clips its children, including at fractional DPI.
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 1 - Bottom, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 0.98, RelativeUnit.Relative)
        };
        for (var i = 0; i <= 12; i++)
        {
            var t = i / 12d;
            var alpha = (byte)Math.Round(255 * Smooth(1 - t));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 0, 0, 0), t));
        }
        return brush.ToImmutable();
    }

    private static IBrush CreateMask(bool blurred)
    {
        var bitmap = new WriteableBitmap(new PixelSize(Size, Size), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = bitmap.Lock())
        {
            var pixels = new byte[buffer.RowBytes * Size];
            for (var y = 0; y < Size; y++)
            {
                var top = Smooth(y / ((Size - 1) * Top));
                var focus = Smooth((Size - 1 - y) / ((Size - 1) * Bottom));
                for (var x = 0; x < Size; x++)
                {
                    var side = Smooth(Math.Min(x, Size - 1 - x) / ((Size - 1) * SideBand));
                    var fade = top * side;
                    // At the bottom the row only changes focus; the stage handles opacity.
                    var blur = fade * (1 - fade);
                    var alpha = blurred ? blur * focus + fade * (1 - focus) : focus * (fade - blur) / (1 - blur);
                    pixels[y * buffer.RowBytes + 4 * x + 3] = (byte)Math.Round(255 * alpha);
                }
            }
            Marshal.Copy(pixels, 0, buffer.Address, pixels.Length);
        }
        return new ImageBrush(bitmap) { Stretch = Stretch.Fill }.ToImmutable();
    }

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
