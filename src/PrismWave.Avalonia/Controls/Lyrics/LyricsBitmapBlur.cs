using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Lyrics;

internal static class LyricsBitmapBlur
{
    // Keep Avalonia's shaped text and DIP coordinates. Skia performs both Gaussian axes
    // on premultiplied pixels, without four managed float planes or per-channel kernels.
    internal static WriteableBitmap Create(Bitmap source, double sigma)
    {
        var size = source.PixelSize;
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var pixels = new SKBitmap(info);
        source.CopyPixels(new PixelRect(size), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
        var result = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using var frame = result.Lock();
            using var surface = SKSurface.Create(info, frame.Address, frame.RowBytes)
                ?? throw new InvalidOperationException("Could not allocate lyrics blur surface.");
            using var filter = SKImageFilter.CreateBlur((float)sigma, (float)sigma, SKShaderTileMode.Decal);
            using var paint = new SKPaint { ImageFilter = filter };
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.DrawBitmap(pixels, 0, 0, paint);
            surface.Canvas.Flush();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }
}
