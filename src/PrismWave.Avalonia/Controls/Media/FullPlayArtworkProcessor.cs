using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Media;

internal readonly record struct FullPlayArtworkFrame(WriteableBitmap Texture, Color[] Palette);

internal static class FullPlayArtworkProcessor
{
    internal static FullPlayArtworkFrame Create(Bitmap source, double blurSigma = 22)
    {
        var size = source.PixelSize;
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var pixels = new SKBitmap(info);
        source.CopyPixels(new PixelRect(size), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
        var palette = ExtractPalette(pixels);
        var texture = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using var frame = texture.Lock();
            using var surface = SKSurface.Create(info, frame.Address, frame.RowBytes) ?? throw new InvalidOperationException("Could not allocate artwork surface.");
            using var filter = SKImageFilter.CreateBlur((float)blurSigma, (float)blurSigma, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { ImageFilter = filter };
            surface.Canvas.Clear(SKColors.Black);
            surface.Canvas.DrawBitmap(pixels, new SKRect(0, 0, size.Width, size.Height), new SKRect(0, 0, size.Width, size.Height), paint);
            surface.Canvas.Flush();
            return new FullPlayArtworkFrame(texture, palette);
        }
        catch { texture.Dispose(); throw; }
    }

    internal static Color[] ExtractPalette(SKBitmap bitmap)
    {
        var result = new Color[3];
        var regions = new[] { new SKRect(0, 0, .55f, .55f), new SKRect(.45f, 0, 1, .58f), new SKRect(.18f, .42f, .82f, 1) };
        for (var i = 0; i < regions.Length; i++)
        {
            var r = regions[i];
            var x0 = Math.Clamp((int)(r.Left * bitmap.Width), 0, bitmap.Width - 1);
            var x1 = Math.Clamp((int)(r.Right * bitmap.Width), x0 + 1, bitmap.Width);
            var y0 = Math.Clamp((int)(r.Top * bitmap.Height), 0, bitmap.Height - 1);
            var y1 = Math.Clamp((int)(r.Bottom * bitmap.Height), y0 + 1, bitmap.Height);
            long red = 0, green = 0, blue = 0, count = 0;
            var sx = Math.Max(1, (x1 - x0) / 12); var sy = Math.Max(1, (y1 - y0) / 12);
            for (var y = y0; y < y1; y += sy)
            for (var x = x0; x < x1; x += sx)
            {
                var c = bitmap.GetPixel(x, y); if (c.Alpha < 24) continue;
                red += c.Red; green += c.Green; blue += c.Blue; count++;
            }
            var avg = count == 0 ? new SKColor(42, 45, 52) : new SKColor((byte)(red / count), (byte)(green / count), (byte)(blue / count));
            // SKColor HSL uses degrees for hue and percentages (0..100) for saturation/lightness.
            avg.ToHsl(out var hue, out var saturationPercent, out var lightnessPercent);
            var saturation = saturationPercent / 100f;
            var lightness = lightnessPercent / 100f;
            // Keep near-neutral artwork neutral; only lift color when the cover has real chroma.
            var adjustedSaturation = saturation < .08f ? 0 : Math.Clamp(saturation * 1.4f, .2f, .86f);
            var enriched = SKColor.FromHsl(hue, adjustedSaturation * 100, Math.Clamp(lightness * 1.12f, .32f, .60f) * 100);
            result[i] = Color.FromRgb(enriched.Red, enriched.Green, enriched.Blue);
        }
        return result;
    }
}
