using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Media;

internal sealed class FullPlayBackdropArtwork(Vector3[] pixels, PixelSize size)
{
    internal Vector3[] Pixels { get; } = pixels;
    internal PixelSize Size { get; } = size;

    internal static FullPlayBackdropArtwork Create(Bitmap source)
    {
        var size = source.PixelSize;
        var bytes = new byte[size.Width * size.Height * 4];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { source.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), bytes.Length, size.Width * 4); }
        finally { handle.Free(); }
        var pixels = new Vector3[bytes.Length / 4];
        for (var i = 0; i < bytes.Length; i += 4)
        {
            pixels[i / 4] = new Vector3(bytes[i + 2] / 255f, bytes[i + 1] / 255f, bytes[i] / 255f);
        }
        return new FullPlayBackdropArtwork(pixels, size);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Vector3 Sample(double x, double y)
    {
        x = Math.Clamp(x - .5, 0, Size.Width - 1);
        y = Math.Clamp(y - .5, 0, Size.Height - 1);
        var x0 = (int)x; var y0 = (int)y;
        var x1 = Math.Min(x0 + 1, Size.Width - 1); var y1 = Math.Min(y0 + 1, Size.Height - 1);
        var tx = (float)(x - x0); var ty = (float)(y - y0);
        // Share coordinates, clamps and interpolation weights across all three channels.
        var topLeft = Pixels[y0 * Size.Width + x0];
        var topRight = Pixels[y0 * Size.Width + x1];
        var bottomLeft = Pixels[y1 * Size.Width + x0];
        var bottomRight = Pixels[y1 * Size.Width + x1];
        return Vector3.Lerp(Vector3.Lerp(topLeft, topRight, tx), Vector3.Lerp(bottomLeft, bottomRight, tx), ty);
    }

}

internal static class FullPlayColorField
{
    // Broad, asymmetric interpolation has no spotlight centers or radial contours.
    // Only the small color field is evaluated on the CPU; Skia scales it in one draw.
    // Half-float pixels preserve fractional color levels until the final dithered output.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static FullPlayColorFrame CreateFrame(Rect bounds,
        FullPlayBackdropArtwork? previous, FullPlayBackdropArtwork? current,
        Color[] previousPalette, Color[] currentPalette, double transition, double seconds)
    {
        const int width = 192;
        var height = Math.Clamp((int)Math.Round(width * bounds.Height / bounds.Width), 48, 256);
        var info = new SKImageInfo(width, height, SKColorType.RgbaF16, SKAlphaType.Opaque);
        var values = ArrayPool<Half>.Shared.Rent(width * height * 4);
        try
        {
            var motionX = Math.Sin(seconds * .065) * .025 + Math.Sin(seconds * .031 + 1.4) * .01;
            var motionY = Math.Cos(seconds * .053 + .7) * .02 + Math.Sin(seconds * .027) * .008;
            var bendX = Math.Sin(seconds * .041 + .4) * .12;
            var bendY = Math.Cos(seconds * .037 + 1.1) * .10;
            Span<Vector3> palette = stackalloc Vector3[3];
            for (var i = 0; i < 3; i++)
            {
                var a = previousPalette[i]; var b = currentPalette[i];
                palette[i] = new Vector3(
                    (float)((a.R + (b.R - a.R) * transition) / 255),
                    (float)((a.G + (b.G - a.G) * transition) / 255),
                    (float)((a.B + (b.B - a.B) * transition) / 255));
            }
            var previousScale = CoverScale(previous, bounds);
            var currentScale = CoverScale(current, bounds);
            var shadow = new Vector3(32f / 255, 33f / 255, 37f / 255);
            Span<double> columnMotion = stackalloc double[width];
            for (var x = 0; x < width; x++)
            {
                var cx = (x + .5) / width - .5;
                columnMotion[x] = motionY + (cx * cx - 1d / 12) * bendY;
            }
            for (var y = 0; y < height; y++)
            {
                var v = (y + .5) / height;
                var cy = v - .5;
                var fx = motionX + (cy * cy - 1d / 12) * bendX;
                var shade = .31 + .32 * v * v;
                for (var x = 0; x < width; x++)
                {
                    var u = (x + .5) / width;
                    var cx = u - .5;
                    var fy = columnMotion[x];
                    var sampleX = (cx + fx) * bounds.Width;
                    var sampleY = (cy + fy) * bounds.Height;
                    var across = Ease((u + fx * 2 + cy * bendX + .15) / 1.3);
                    var down = Ease((v + fy * 2 + cx * bendY - .05) / 1.35) * .55;
                    var offset = (y * width + x) * 4;
                    var b = Sample(current, currentScale, sampleX, sampleY);
                    var artwork = transition < 1
                        ? Vector3.Lerp(Sample(previous, previousScale, sampleX, sampleY), b, (float)transition) : b;
                    var field = Vector3.Lerp(palette[0], palette[1], (float)across);
                    field = Vector3.Lerp(field, palette[2], (float)down);
                    var color = Vector3.Lerp(artwork, field, .42f);
                    color = Vector3.Lerp(color, shadow, (float)shade);
                    values[offset] = (Half)color.X;
                    values[offset + 1] = (Half)color.Y;
                    values[offset + 2] = (Half)color.Z;
                    values[offset + 3] = (Half)1;
                }
            }
            // Copy only the populated F16 pixels. The queued draw owns its image
            // independently of the pooled array, without an intermediate SKBitmap.
            var bytes = MemoryMarshal.AsBytes(values.AsSpan(0, width * height * 4));
            return new FullPlayColorFrame(SKImage.FromPixelCopy(info, bytes)
                ?? throw new InvalidOperationException("Could not copy full-play frame pixels."));
        }
        finally { ArrayPool<Half>.Shared.Return(values); }
    }

    private static double Ease(double value)
    {
        var t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static double CoverScale(FullPlayBackdropArtwork? artwork, Rect bounds) => artwork is null ? 1 :
        Math.Max(bounds.Width / artwork.Size.Width, bounds.Height / artwork.Size.Height) * 1.12;

    private static Vector3 Sample(FullPlayBackdropArtwork? artwork, double scale, double x, double y) =>
        artwork?.Sample(artwork.Size.Width * .5 + x / scale, artwork.Size.Height * .5 + y / scale)
        ?? new Vector3(37f / 255, 37f / 255, 44f / 255);

}

// A cached frame and each deferred draw own one reference. Replacing the cache never
// disposes an image still queued on Avalonia's render thread.
internal sealed class FullPlayColorFrame(SKImage image) : IDisposable
{
    private int _references = 1;

    internal ICustomDrawOperation CreateOperation(Rect bounds)
    {
        Interlocked.Increment(ref _references);
        return new ColorFieldOperation(bounds, this);
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _references) == 0) image.Dispose();
    }

    private sealed class ColorFieldOperation(Rect bounds, FullPlayColorFrame frame) : ICustomDrawOperation
    {
        private bool _disposed;
        public Rect Bounds { get; } = bounds;
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            frame.Dispose();
        }

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
            if (feature is null) return;
            using var lease = feature.Lease();
            // A raw SkCanvas draw bypasses Avalonia's paint state. Apply the combined
            // ancestor opacity on every draw, including when reusing a cached frame.
            using var paint = new SKPaint
            {
                IsDither = true,
                FilterQuality = SKFilterQuality.Medium,
                Color = SKColors.White.WithAlpha((byte)Math.Round(Math.Clamp(lease.CurrentOpacity, 0, 1) * 255))
            };
            lease.SkCanvas.DrawImage(frame.Image, new SKRect((float)Bounds.Left, (float)Bounds.Top,
                (float)Bounds.Right, (float)Bounds.Bottom), paint);
        }
    }

    private SKImage Image => image;
}
