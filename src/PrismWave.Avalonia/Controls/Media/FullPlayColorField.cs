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
        // Water has only broad gradients. Keep the simulation independent of
        // display DPI and spend the frame budget on interpolation, not density.
        var waterFlow = currentPalette.Length == FullPlayArtworkProcessor.FlowColorCount;
        var width = waterFlow ? 112 : 192;
        var height = Math.Clamp((int)Math.Round(width * bounds.Height / bounds.Width), width / 4, width * 4 / 3);
        var info = new SKImageInfo(width, height, SKColorType.RgbaF16, SKAlphaType.Opaque);
        var values = ArrayPool<Half>.Shared.Rent(width * height * 4);
        try
        {
            Span<Vector3> palette = stackalloc Vector3[currentPalette.Length];
            for (var i = 0; i < palette.Length; i++)
            {
                var a = previousPalette[i]; var b = currentPalette[i];
                palette[i] = new Vector3(
                    (float)((a.R + (b.R - a.R) * transition) / 255),
                    (float)((a.G + (b.G - a.G) * transition) / 255),
                    (float)((a.B + (b.B - a.B) * transition) / 255));
            }
            if (waterFlow)
                RenderWater(values, width, height, bounds, previous, current, palette, transition, seconds);
            else
                RenderRadio(values, width, height, bounds, previous, current, palette, transition, seconds);
            // Copy only the populated F16 pixels. The queued draw owns its image
            // independently of the pooled array, without an intermediate SKBitmap.
            var bytes = MemoryMarshal.AsBytes(values.AsSpan(0, width * height * 4));
            return new FullPlayColorFrame(SKImage.FromPixelCopy(info, bytes)
                ?? throw new InvalidOperationException("Could not copy full-play frame pixels."));
        }
        finally { ArrayPool<Half>.Shared.Return(values); }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void RenderWater(Span<Half> values, int width, int height, Rect bounds,
        FullPlayBackdropArtwork? previous, FullPlayBackdropArtwork? current,
        ReadOnlySpan<Vector3> palette, double transition, double seconds)
    {
        var previousScale = CoverScale(previous, bounds);
        var currentScale = CoverScale(current, bounds);
        var t = (float)seconds;
        // Advect the coordinates of the entire mesh. Countercurrents bend each
        // other so the colour boundaries stretch and fold instead of sliding.
        Span<(float Wave, float Eddy, float LyricShade)> columns = stackalloc (float, float, float)[width];
        for (var x = 0; x < width; x++)
        {
            var u = (x + .5f) / width;
            columns[x] = (MathF.Sin(5.2f * u - .38f * t + .7f), MathF.Sin(8.3f * u + .27f * t),
                (float)Ease((u - .28f) / .25f));
        }

        var shadow = new Vector3(.066f, .066f, .078f);
        for (var y = 0; y < height; y++)
        {
            var v = (y + .5f) / height;
            var drift = 4.6f * v + .31f * t;
            var ripple = 7.7f * v - .43f * t;
            var depth = .72f - .21f * v * v;
            var lyricBand = (float)Ease(1 - Math.Abs(v - .5f) * 2);
            for (var x = 0; x < width; x++)
            {
                var u = (x + .5f) / width;
                var (wave, eddy, lyricShade) = columns[x];
                var curl = MathF.Sin(drift + 1.35f * wave);
                var flowX = u + .15f * curl + .078f * MathF.Sin(ripple + 1.3f * eddy);
                var flowY = v + .21f * wave + .13f * MathF.Sin(6.8f * flowX + 2.4f * v + .29f * t);

                // Smooth interpolation across the two rows of three swatches.
                var across = flowX * 2.25f - .125f;
                var left = across < 1 ? 0 : 1;
                var mix = (float)Ease(across - left);
                var top = Vector3.Lerp(palette[left], palette[left + 1], mix);
                var bottom = Vector3.Lerp(palette[left + 3], palette[left + 4], mix);
                var field = Vector3.Lerp(top, bottom, (float)Ease((flowY - .09f) / .82f));

                var sx = (flowX - .5f) * bounds.Width;
                var sy = (flowY - .5f) * bounds.Height;
                var artwork = Sample(current, currentScale, sx, sy);
                if (transition < 1)
                    artwork = Vector3.Lerp(Sample(previous, previousScale, sx, sy), artwork, (float)transition);
                var color = Vector3.Lerp(field, artwork, .18f);

                // Soft moving crests are visible even on a monochrome cover.
                // Compress highlights so light covers don't wash out white lyrics.
                var crest = .5f + .5f * MathF.Sin(10.5f * flowY + 4.2f * flowX - .36f * t + curl);
                crest *= crest;
                var light = depth * (.74f + .29f * crest + .085f * eddy);
                var luminance = Vector3.Dot(color, new Vector3(.213f, .715f, .072f));
                light /= 1 + Math.Max(0, luminance - .45f) * 1.65f;
                color = Vector3.Lerp(shadow, color, light) + new Vector3(.052f * crest * crest);
                color *= 1 - .26f * lyricShade * lyricBand;
                color = BoostChroma(color);
                var offset = (y * width + x) * 4;
                values[offset] = (Half)color.X;
                values[offset + 1] = (Half)color.Y;
                values[offset + 2] = (Half)color.Z;
                values[offset + 3] = (Half)1;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void RenderRadio(Span<Half> values, int width, int height, Rect bounds,
        FullPlayBackdropArtwork? previous, FullPlayBackdropArtwork? current,
        ReadOnlySpan<Vector3> palette, double transition, double seconds)
    {
        var motionX = Math.Sin(seconds * .065) * .025 + Math.Sin(seconds * .031 + 1.4) * .01;
        var motionY = Math.Cos(seconds * .053 + .7) * .02 + Math.Sin(seconds * .027) * .008;
        var bendX = Math.Sin(seconds * .041 + .4) * .12;
        var bendY = Math.Cos(seconds * .037 + 1.1) * .10;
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
    }

    private static double Ease(double value)
    {
        var t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    // Counteract the gray cast from the water's shadow and lyric shading while
    // keeping the cover-derived hue and luminance. This is a few scalar ops per
    // already-low-resolution field pixel, not an image pass.
    internal static Vector3 BoostChroma(Vector3 color)
    {
        var luminance = Vector3.Dot(color, new Vector3(.213f, .715f, .072f));
        var chroma = color - new Vector3(luminance);
        return chroma.LengthSquared() < .0004f
            ? color
            : new Vector3(luminance) + chroma * 1.16f;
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
