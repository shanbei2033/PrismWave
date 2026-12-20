using System.Buffers;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Lyrics;

internal static class LyricsBitmapBlur
{
    // Keep Avalonia's shaped text and DIP coordinates. Skia performs both Gaussian axes
    // on premultiplied pixels, without an intermediate SKBitmap copy or managed float planes.
    internal static WriteableBitmap Create(Bitmap source, double sigma)
    {
        var size = source.PixelSize;
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var byteCount = info.BytesSize;
        var buffer = ArrayPool<byte>.Shared.Rent(byteCount);
        var result = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                var address = handle.AddrOfPinnedObject();
                source.CopyPixels(new PixelRect(size), address, byteCount, info.RowBytes);
                using var sourceImage = SKImage.FromPixels(info, address, info.RowBytes)
                    ?? throw new InvalidOperationException("Could not wrap lyrics pixels for blur.");
                using var frame = result.Lock();
                using var surface = SKSurface.Create(info, frame.Address, frame.RowBytes)
                    ?? throw new InvalidOperationException("Could not allocate lyrics blur surface.");
                using var filter = SKImageFilter.CreateBlur((float)sigma, (float)sigma, SKShaderTileMode.Decal);
                using var paint = new SKPaint { ImageFilter = filter };
                surface.Canvas.Clear(SKColors.Transparent);
                surface.Canvas.DrawImage(sourceImage, 0, 0, paint);
                surface.Canvas.Flush();
                return result;
            }
            finally { handle.Free(); }
        }
        catch
        {
            result.Dispose();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
