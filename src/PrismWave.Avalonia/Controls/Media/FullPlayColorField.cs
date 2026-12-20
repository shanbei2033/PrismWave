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

internal sealed class FullPlayBackdropArtwork
{
    internal Vector3[] Pixels { get; }
    internal PixelSize Size { get; }
    internal RetainedBackdropTexture? GpuTexture { get; }

    internal FullPlayBackdropArtwork(Vector3[] pixels, PixelSize size, RetainedBackdropTexture? gpuTexture = null)
    {
        Pixels = pixels;
        Size = size;
        GpuTexture = gpuTexture;
    }

    internal static FullPlayBackdropArtwork Create(Bitmap source)
    {
        var size = source.PixelSize;
        var byteCount = size.Width * size.Height * 4;
        var bytes = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            SKImage? gpuImage;
            try
            {
                var address = handle.AddrOfPinnedObject();
                source.CopyPixels(new PixelRect(size), address, byteCount, size.Width * 4);
                var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                gpuImage = SKImage.FromPixelCopy(info, address, size.Width * 4);
            }
            finally { handle.Free(); }
            var pixels = new Vector3[byteCount / 4];
            for (var i = 0; i < byteCount; i += 4)
            {
                pixels[i / 4] = new Vector3(bytes[i + 2] / 255f, bytes[i + 1] / 255f, bytes[i] / 255f);
            }
            var texture = gpuImage is not null ? new RetainedBackdropTexture(gpuImage) : null;
            return new FullPlayBackdropArtwork(pixels, size, texture);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    internal void ReleaseGpuTexture() => GpuTexture?.Dispose();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Vector3 Sample(float x, float y)
    {
        var maxX = Size.Width - 1;
        var maxY = Size.Height - 1;
        var fx = Math.Clamp(x - .5f, 0f, maxX);
        var fy = Math.Clamp(y - .5f, 0f, maxY);
        var x0 = (int)fx; var y0 = (int)fy;
        var x1 = x0 < maxX ? x0 + 1 : maxX;
        var y1 = y0 < maxY ? y0 + 1 : maxY;
        var tx = fx - x0; var ty = fy - y0;
        var row0 = y0 * Size.Width;
        var row1 = y1 * Size.Width;
        var topLeft = Pixels[row0 + x0];
        var topRight = Pixels[row0 + x1];
        var bottomLeft = Pixels[row1 + x0];
        var bottomRight = Pixels[row1 + x1];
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
        // Water has only low-frequency waves (<=1.7 cycles across screen); 64px is >19x Nyquist
        // and bilinear+dither upscaling is visually indistinguishable at ~3x lower CPU & upload cost.
        var width = waterFlow ? 64 : 160;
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
        var previousInvScale = 1f / (float)CoverScale(previous, bounds);
        var currentInvScale = 1f / (float)CoverScale(current, bounds);
        var boundsW = (float)bounds.Width;
        var boundsH = (float)bounds.Height;
        var blendTransition = (float)transition;
        var hasTransition = transition < 1;
        var t = (float)seconds;
        var invWidth = 1f / width;
        var invHeight = 1f / height;

        Span<(float Wave, float Eddy, float LyricShade)> columns = stackalloc (float, float, float)[width];
        for (var x = 0; x < width; x++)
        {
            var u = (x + .5f) * invWidth;
            columns[x] = (
                FastSinScalar(5.2f * u - .38f * t + .7f),
                FastSinScalar(8.3f * u + .27f * t),
                EaseFloat((u - .28f) * 4f));
        }

        var p0 = palette[0]; var p1 = palette[1]; var p2 = palette[2];
        var p3 = palette[3]; var p4 = palette[4]; var p5 = palette[5];
        var p1m0 = p1 - p0; var p2m1 = p2 - p1;
        var p4m3 = p4 - p3; var p5m4 = p5 - p4;
        var shadow = new Vector3(.066f, .066f, .078f);
        var lumaWeights = new Vector3(.213f, .715f, .072f);
        var halfOne = (Half)1;

        for (var y = 0; y < height; y++)
        {
            var v = (y + .5f) * invHeight;
            var drift = 4.6f * v + .31f * t;
            var ripple = 7.7f * v - .43f * t;
            var depth = .72f - .21f * v * v;
            var lyricFactor = .26f * EaseFloat(1f - MathF.Abs(v - .5f) * 2f);
            var flowYPhase = 2.4f * v + .29f * t;
            var crestPhase = -.36f * t;
            var rowOffset = y * width * 4;

            for (var x = 0; x < width; x++)
            {
                var u = (x + .5f) * invWidth;
                var (wave, eddy, lyricShade) = columns[x];
                var curl = FastSinScalar(drift + 1.35f * wave);
                var flowX = u + .15f * curl + .078f * FastSinScalar(ripple + 1.3f * eddy);
                var flowY = v + .21f * wave + .13f * FastSinScalar(6.8f * flowX + flowYPhase);

                var across = flowX * 2.25f - .125f;
                Vector3 top, bottom;
                if (across < 1f)
                {
                    var mix = EaseFloat(across);
                    top = p0 + p1m0 * mix;
                    bottom = p3 + p4m3 * mix;
                }
                else
                {
                    var mix = EaseFloat(across - 1f);
                    top = p1 + p2m1 * mix;
                    bottom = p4 + p5m4 * mix;
                }
                var field = Vector3.Lerp(top, bottom, EaseFloat((flowY - .09f) * (1f / .82f)));

                var sx = (flowX - .5f) * boundsW;
                var sy = (flowY - .5f) * boundsH;
                var artwork = SampleFloat(current, currentInvScale, sx, sy);
                if (hasTransition)
                    artwork = Vector3.Lerp(SampleFloat(previous, previousInvScale, sx, sy), artwork, blendTransition);
                var color = Vector3.Lerp(field, artwork, .18f);

                var crest = .5f + .5f * FastSinScalar(10.5f * flowY + 4.2f * flowX + crestPhase + curl);
                crest *= crest;
                var light = depth * (.74f + .29f * crest + .085f * eddy);
                var luminance = Vector3.Dot(color, lumaWeights);
                if (luminance > .45f) light /= 1f + (luminance - .45f) * 1.65f;
                color = (Vector3.Lerp(shadow, color, light) + new Vector3(.052f * crest * crest)) * (1f - lyricFactor * lyricShade);
                color = BoostChroma(color);

                var offset = rowOffset + x * 4;
                values[offset] = (Half)color.X;
                values[offset + 1] = (Half)color.Y;
                values[offset + 2] = (Half)color.Z;
                values[offset + 3] = halfOne;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float FastSinScalar(float x)
    {
        const float invTau = 1f / (2f * MathF.PI);
        const float tau = 2f * MathF.PI;
        const float halfPi = MathF.PI * .5f;
        x -= MathF.Round(x * invTau) * tau;
        if (x > halfPi) x = MathF.PI - x;
        else if (x < -halfPi) x = -MathF.PI - x;
        var x2 = x * x;
        return x * (1f + x2 * (-0.1666665464f + x2 * (0.0083321608f + x2 * -0.0001951529f)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float EaseFloat(float value)
    {
        var t = Math.Clamp(value, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 SampleFloat(FullPlayBackdropArtwork? artwork, float invScale, float x, float y) =>
        artwork?.Sample(artwork.Size.Width * .5f + x * invScale, artwork.Size.Height * .5f + y * invScale)
        ?? new Vector3(37f / 255f, 37f / 255f, 44f / 255f);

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

    internal static double CoverScale(FullPlayBackdropArtwork? artwork, Rect bounds) => artwork is null ? 1 :
        Math.Max(bounds.Width / artwork.Size.Width, bounds.Height / artwork.Size.Height) * 1.12;

    private static Vector3 Sample(FullPlayBackdropArtwork? artwork, double scale, double x, double y) =>
        artwork?.Sample((float)(artwork.Size.Width * .5 + x / scale), (float)(artwork.Size.Height * .5 + y / scale))
        ?? new Vector3(37f / 255, 37f / 255, 44f / 255);

    private static int _warmedUp;

    internal static void WarmUp()
    {
        if (Interlocked.Exchange(ref _warmedUp, 1) != 0) return;
        try
        {
            var pixels = new Vector3[16];
            var artwork = new FullPlayBackdropArtwork(pixels, new PixelSize(4, 4));
            var palette = new[]
            {
                Color.Parse("#384148"), Color.Parse("#433D42"), Color.Parse("#303B42"),
                Color.Parse("#303B42"), Color.Parse("#384148"), Color.Parse("#433D42")
            };
            using var frame = CreateFrame(new Rect(0, 0, 640, 360), artwork, artwork, palette, palette, 1, 0);
            _ = FullPlayGpuShader.IsSupported;
        }
        catch
        {
            // Warmup is best-effort and must never affect startup.
        }
    }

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

        [ThreadStatic] private static SKPaint? s_paint;

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
            if (feature is null) return;
            using var lease = feature.Lease();
            // A raw SkCanvas draw bypasses Avalonia's paint state. Apply the combined
            // ancestor opacity on every draw, including when reusing a cached frame.
            var paint = s_paint ??= new SKPaint
            {
                IsDither = true,
                // Low uses bilinear filtering without allocating mipmaps on a newly uploaded low-res F16 image.
                FilterQuality = SKFilterQuality.Low
            };
            paint.Color = SKColors.White.WithAlpha((byte)Math.Round(Math.Clamp(lease.CurrentOpacity, 0, 1) * 255));
            lease.SkCanvas.DrawImage(frame.Image, new SKRect((float)Bounds.Left, (float)Bounds.Top,
                (float)Bounds.Right, (float)Bounds.Bottom), paint);
        }
    }

    private SKImage Image => image;
}

// Ref-counted 96x96 blurred cover SKImage + persistent SKShader so Skia caches the
// uploaded GPU texture once per track instead of uploading a new bitmap every frame.
internal sealed class RetainedBackdropTexture : IDisposable
{
    private readonly SKImage _image;
    private readonly SKShader _shader;
    private int _references = 1;

    internal RetainedBackdropTexture(SKImage image)
    {
        _image = image;
        _shader = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
    }

    internal SKShader Shader => _shader;

    internal bool TryAddRef()
    {
        while (true)
        {
            var current = Volatile.Read(ref _references);
            if (current <= 0) return false;
            if (Interlocked.CompareExchange(ref _references, current + 1, current) == current) return true;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _references) == 0)
        {
            _shader.Dispose();
            _image.Dispose();
        }
    }
}

// SkSL GPU implementation of FullPlayColorField (WaterFlow & Radio) executed directly on
// Skia's GPU backend (ANGLE/D3D11/Metal/OpenGL) when a GRContext is active, eliminating
// per-frame CPU pixel loops, ThreadPool dispatches, and RgbaF16 texture uploads.
internal static class FullPlayGpuShader
{
    private static readonly SKShader FallbackArtShader = SKShader.CreateColor(new SKColor(37, 37, 44, 255));

    // Skia M88 SkSL dialect (SkiaSharp 2.88): `in shader` + `sample(shader, coord)`.
    private const string WaterSksl = """
        uniform float2 u_size;
        uniform float u_time;
        uniform float u_transition;
        uniform float u_hasTransition;
        uniform float2 u_currArtSize;
        uniform float u_currInvScale;
        uniform float u_hasCurrArt;
        uniform float2 u_prevArtSize;
        uniform float u_prevInvScale;
        uniform float u_hasPrevArt;
        uniform float3 u_p0;
        uniform float3 u_p1;
        uniform float3 u_p2;
        uniform float3 u_p3;
        uniform float3 u_p4;
        uniform float3 u_p5;
        uniform float u_opacity;
        in shader u_currArt;
        in shader u_prevArt;

        float ease(float v) {
            float t = clamp(v, 0.0, 1.0);
            return t * t * (3.0 - 2.0 * t);
        }

        half4 main(float2 p) {
            float u = p.x / u_size.x;
            float v = p.y / u_size.y;
            float t = u_time;

            float wave = sin(5.2 * u - 0.38 * t + 0.7);
            float eddy = sin(8.3 * u + 0.27 * t);
            float lyricShade = ease((u - 0.28) * 4.0);

            float drift = 4.6 * v + 0.31 * t;
            float ripple = 7.7 * v - 0.43 * t;
            float depth = 0.72 - 0.21 * v * v;
            float lyricFactor = 0.26 * ease(1.0 - abs(v - 0.5) * 2.0);
            float curl = sin(drift + 1.35 * wave);
            float flowX = u + 0.15 * curl + 0.078 * sin(ripple + 1.3 * eddy);
            float flowY = v + 0.21 * wave + 0.13 * sin(6.8 * flowX + 2.4 * v + 0.29 * t);

            float across = flowX * 2.25 - 0.125;
            float3 topColor;
            float3 bottomColor;
            if (across < 1.0) {
                float m = ease(across);
                topColor = mix(u_p0, u_p1, m);
                bottomColor = mix(u_p3, u_p4, m);
            } else {
                float m = ease(across - 1.0);
                topColor = mix(u_p1, u_p2, m);
                bottomColor = mix(u_p4, u_p5, m);
            }
            float3 field = mix(topColor, bottomColor, ease((flowY - 0.09) * (1.0 / 0.82)));

            float sx = (flowX - 0.5) * u_size.x;
            float sy = (flowY - 0.5) * u_size.y;
            float3 fallbackArt = float3(37.0 / 255.0, 37.0 / 255.0, 44.0 / 255.0);
            float2 coord = clamp(u_currArtSize * 0.5 + float2(sx, sy) * u_currInvScale, float2(0.5), u_currArtSize - float2(0.5));
            float3 currSample = float3(sample(u_currArt, coord).rgb);
            float3 art = mix(fallbackArt, currSample, u_hasCurrArt);
            float2 pcoord = clamp(u_prevArtSize * 0.5 + float2(sx, sy) * u_prevInvScale, float2(0.5), u_prevArtSize - float2(0.5));
            float3 prevSample = float3(sample(u_prevArt, pcoord).rgb);
            float3 prev = mix(fallbackArt, prevSample, u_hasPrevArt);
            art = mix(art, mix(prev, art, u_transition), u_hasTransition);
            float3 color = mix(field, art, 0.18);

            float crest = 0.5 + 0.5 * sin(10.5 * flowY + 4.2 * flowX - 0.36 * t + curl);
            crest = crest * crest;
            float light = depth * (0.74 + 0.29 * crest + 0.085 * eddy);
            float3 lumaWeights = float3(0.213, 0.715, 0.072);
            float luminance = dot(color, lumaWeights);
            if (luminance > 0.45) {
                light = light / (1.0 + (luminance - 0.45) * 1.65);
            }
            float3 shadow = float3(0.066, 0.066, 0.078);
            color = (mix(shadow, color, light) + float3(0.052 * crest * crest)) * (1.0 - lyricFactor * lyricShade);

            float luma2 = dot(color, lumaWeights);
            float3 chroma = color - float3(luma2);
            if (dot(chroma, chroma) >= 0.0004) {
                color = float3(luma2) + chroma * 1.16;
            }
            color = clamp(color, 0.0, 1.0) * u_opacity;
            return half4(half3(color), half(u_opacity));
        }
        """;

    private const string RadioSksl = """
        uniform float2 u_size;
        uniform float4 u_motion;
        uniform float u_transition;
        uniform float u_hasTransition;
        uniform float2 u_currArtSize;
        uniform float u_currInvScale;
        uniform float u_hasCurrArt;
        uniform float2 u_prevArtSize;
        uniform float u_prevInvScale;
        uniform float u_hasPrevArt;
        uniform float3 u_p0;
        uniform float3 u_p1;
        uniform float3 u_p2;
        uniform float u_opacity;
        in shader u_currArt;
        in shader u_prevArt;

        float ease(float v) {
            float t = clamp(v, 0.0, 1.0);
            return t * t * (3.0 - 2.0 * t);
        }

        half4 main(float2 p) {
            float u = p.x / u_size.x;
            float v = p.y / u_size.y;
            float cx = u - 0.5;
            float cy = v - 0.5;
            float fx = u_motion.x + (cy * cy - (1.0 / 12.0)) * u_motion.z;
            float fy = u_motion.y + (cx * cx - (1.0 / 12.0)) * u_motion.w;
            float sx = (cx + fx) * u_size.x;
            float sy = (cy + fy) * u_size.y;
            float across = ease((u + fx * 2.0 + cy * u_motion.z + 0.15) / 1.3);
            float down = ease((v + fy * 2.0 + cx * u_motion.w - 0.05) / 1.35) * 0.55;

            float3 fallbackArt = float3(37.0 / 255.0, 37.0 / 255.0, 44.0 / 255.0);
            float2 coord = clamp(u_currArtSize * 0.5 + float2(sx, sy) * u_currInvScale, float2(0.5), u_currArtSize - float2(0.5));
            float3 currSample = float3(sample(u_currArt, coord).rgb);
            float3 art = mix(fallbackArt, currSample, u_hasCurrArt);
            float2 pcoord = clamp(u_prevArtSize * 0.5 + float2(sx, sy) * u_prevInvScale, float2(0.5), u_prevArtSize - float2(0.5));
            float3 prevSample = float3(sample(u_prevArt, pcoord).rgb);
            float3 prev = mix(fallbackArt, prevSample, u_hasPrevArt);
            art = mix(art, mix(prev, art, u_transition), u_hasTransition);
            float3 field = mix(mix(u_p0, u_p1, across), u_p2, down);
            float3 color = mix(art, field, 0.42);
            float3 shadow = float3(32.0 / 255.0, 33.0 / 255.0, 37.0 / 255.0);
            color = mix(color, shadow, 0.31 + 0.32 * v * v);
            color = clamp(color, 0.0, 1.0) * u_opacity;
            return half4(half3(color), half(u_opacity));
        }
        """;

    private static readonly Lazy<SKRuntimeEffect?> WaterEffectLazy = new(() => Compile(WaterSksl, "water"));
    private static readonly Lazy<SKRuntimeEffect?> RadioEffectLazy = new(() => Compile(RadioSksl, "radio"));

    internal static SKRuntimeEffect? WaterEffect => WaterEffectLazy.Value;
    internal static SKRuntimeEffect? RadioEffect => RadioEffectLazy.Value;
    internal static bool IsSupported => WaterEffect is not null && RadioEffect is not null;

    private static SKRuntimeEffect? Compile(string sksl, string label)
    {
        try
        {
            var effect = SKRuntimeEffect.Create(sksl, out var errors);
            if (effect is null && !string.IsNullOrWhiteSpace(errors))
                PrismWave_WinUI.Infrastructure.StartupLog.Write($"fullplay.gpu.shader.{label}.failed: {errors}");
            return effect;
        }
        catch (Exception error)
        {
            PrismWave_WinUI.Infrastructure.StartupLog.Write($"fullplay.gpu.shader.{label}.exception", error);
            return null;
        }
    }

    internal static ICustomDrawOperation CreateOperation(
        Rect bounds,
        bool waterFlow,
        FullPlayBackdropArtwork? previous,
        FullPlayBackdropArtwork? current,
        Color[] previousPalette,
        Color[] currentPalette,
        double transition,
        double seconds,
        FullPlayColorFrame? fallbackFrame,
        Action<bool>? onBackendObserved)
    {
        var prevTex = previous?.GpuTexture;
        if (prevTex is not null && !prevTex.TryAddRef()) prevTex = null;
        var currTex = current?.GpuTexture;
        if (currTex is not null && !currTex.TryAddRef()) currTex = null;
        var retainedFallback = fallbackFrame?.CreateOperation(bounds);
        var prevSize = previous?.Size ?? new PixelSize(1, 1);
        var currSize = current?.Size ?? new PixelSize(1, 1);
        var prevInvScale = 1f / (float)FullPlayColorField.CoverScale(previous, bounds);
        var currInvScale = 1f / (float)FullPlayColorField.CoverScale(current, bounds);
        var palette = new Vector3[waterFlow ? FullPlayArtworkProcessor.FlowColorCount : 3];
        for (var i = 0; i < palette.Length; i++)
        {
            var a = previousPalette[i];
            var b = currentPalette[i];
            palette[i] = new Vector3(
                (float)((a.R + (b.R - a.R) * transition) / 255d),
                (float)((a.G + (b.G - a.G) * transition) / 255d),
                (float)((a.B + (b.B - a.B) * transition) / 255d));
        }
        return new GpuColorFieldOperation(
            bounds, waterFlow,
            prevTex, prevSize, prevInvScale,
            currTex, currSize, currInvScale,
            palette, (float)transition, transition < 1, seconds,
            retainedFallback, onBackendObserved);
    }

    // Helper for unit tests to render the SkSL shader onto an explicit SKCanvas and compare against CPU.
    internal static bool TryRenderToCanvas(
        SKCanvas canvas,
        Rect bounds,
        bool waterFlow,
        FullPlayBackdropArtwork? previous,
        FullPlayBackdropArtwork? current,
        Color[] previousPalette,
        Color[] currentPalette,
        double transition,
        double seconds,
        float opacity = 1f)
    {
        var effect = waterFlow ? WaterEffect : RadioEffect;
        if (effect is null) return false;
        var palette = new Vector3[waterFlow ? FullPlayArtworkProcessor.FlowColorCount : 3];
        for (var i = 0; i < palette.Length; i++)
        {
            var a = previousPalette[i];
            var b = currentPalette[i];
            palette[i] = new Vector3(
                (float)((a.R + (b.R - a.R) * transition) / 255d),
                (float)((a.G + (b.G - a.G) * transition) / 255d),
                (float)((a.B + (b.B - a.B) * transition) / 255d));
        }
        return DrawWithEffect(
            canvas, effect, bounds, waterFlow,
            previous?.GpuTexture, previous?.Size ?? new PixelSize(1, 1), 1f / (float)FullPlayColorField.CoverScale(previous, bounds),
            current?.GpuTexture, current?.Size ?? new PixelSize(1, 1), 1f / (float)FullPlayColorField.CoverScale(current, bounds),
            palette, (float)transition, transition < 1, seconds, opacity);
    }

    [ThreadStatic] private static SKRuntimeEffectUniforms? s_waterUniforms;
    [ThreadStatic] private static SKRuntimeEffectChildren? s_waterChildren;
    [ThreadStatic] private static SKRuntimeEffectUniforms? s_radioUniforms;
    [ThreadStatic] private static SKRuntimeEffectChildren? s_radioChildren;
    [ThreadStatic] private static SKPaint? s_paint;
    [ThreadStatic] private static float[]? s_vec2;
    [ThreadStatic] private static float[]? s_vec3;
    [ThreadStatic] private static float[]? s_vec4;

    private static bool DrawWithEffect(
        SKCanvas canvas,
        SKRuntimeEffect effect,
        Rect bounds,
        bool waterFlow,
        RetainedBackdropTexture? prevTex, PixelSize prevSize, float prevInvScale,
        RetainedBackdropTexture? currTex, PixelSize currSize, float currInvScale,
        Vector3[] palette,
        float transition,
        bool hasTransition,
        double seconds,
        float opacity)
    {
        SKRuntimeEffectUniforms uniforms;
        SKRuntimeEffectChildren children;
        if (waterFlow)
        {
            uniforms = s_waterUniforms ??= new SKRuntimeEffectUniforms(effect);
            children = s_waterChildren ??= new SKRuntimeEffectChildren(effect);
        }
        else
        {
            uniforms = s_radioUniforms ??= new SKRuntimeEffectUniforms(effect);
            children = s_radioChildren ??= new SKRuntimeEffectChildren(effect);
        }

        var v2 = s_vec2 ??= new float[2];
        var v3 = s_vec3 ??= new float[3];

        v2[0] = (float)bounds.Width; v2[1] = (float)bounds.Height;
        uniforms["u_size"] = v2;
        uniforms["u_transition"] = transition;
        uniforms["u_hasTransition"] = hasTransition ? 1f : 0f;
        v2[0] = currSize.Width; v2[1] = currSize.Height;
        uniforms["u_currArtSize"] = v2;
        uniforms["u_currInvScale"] = currInvScale;
        uniforms["u_hasCurrArt"] = currTex is not null ? 1f : 0f;
        v2[0] = prevSize.Width; v2[1] = prevSize.Height;
        uniforms["u_prevArtSize"] = v2;
        uniforms["u_prevInvScale"] = prevInvScale;
        uniforms["u_hasPrevArt"] = prevTex is not null ? 1f : 0f;
        v3[0] = palette[0].X; v3[1] = palette[0].Y; v3[2] = palette[0].Z;
        uniforms["u_p0"] = v3;
        v3[0] = palette[1].X; v3[1] = palette[1].Y; v3[2] = palette[1].Z;
        uniforms["u_p1"] = v3;
        v3[0] = palette[2].X; v3[1] = palette[2].Y; v3[2] = palette[2].Z;
        uniforms["u_p2"] = v3;
        uniforms["u_opacity"] = opacity;

        if (waterFlow)
        {
            uniforms["u_time"] = (float)seconds;
            v3[0] = palette[3].X; v3[1] = palette[3].Y; v3[2] = palette[3].Z;
            uniforms["u_p3"] = v3;
            v3[0] = palette[4].X; v3[1] = palette[4].Y; v3[2] = palette[4].Z;
            uniforms["u_p4"] = v3;
            v3[0] = palette[5].X; v3[1] = palette[5].Y; v3[2] = palette[5].Z;
            uniforms["u_p5"] = v3;
        }
        else
        {
            var v4 = s_vec4 ??= new float[4];
            v4[0] = (float)(Math.Sin(seconds * .065) * .025 + Math.Sin(seconds * .031 + 1.4) * .01);
            v4[1] = (float)(Math.Cos(seconds * .053 + .7) * .02 + Math.Sin(seconds * .027) * .008);
            v4[2] = (float)(Math.Sin(seconds * .041 + .4) * .12);
            v4[3] = (float)(Math.Cos(seconds * .037 + 1.1) * .10);
            uniforms["u_motion"] = v4;
        }

        children["u_currArt"] = currTex?.Shader ?? FallbackArtShader;
        children["u_prevArt"] = prevTex?.Shader ?? FallbackArtShader;

        using var shader = effect.ToShader(isOpaque: opacity >= 0.999f, uniforms, children);
        if (shader is null) return false;

        var paint = s_paint ??= new SKPaint
        {
            IsDither = true,
            FilterQuality = SKFilterQuality.Low
        };
        paint.Shader = shader;
        try
        {
            canvas.DrawRect(new SKRect((float)bounds.Left, (float)bounds.Top, (float)bounds.Right, (float)bounds.Bottom), paint);
        }
        finally
        {
            paint.Shader = null;
        }
        return true;
    }

    private sealed class GpuColorFieldOperation(
        Rect bounds,
        bool waterFlow,
        RetainedBackdropTexture? prevTex,
        PixelSize prevSize,
        float prevInvScale,
        RetainedBackdropTexture? currTex,
        PixelSize currSize,
        float currInvScale,
        Vector3[] palette,
        float transition,
        bool hasTransition,
        double seconds,
        ICustomDrawOperation? fallbackOperation,
        Action<bool>? onBackendObserved) : ICustomDrawOperation
    {
        private bool _disposed;
        public Rect Bounds { get; } = bounds;
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            prevTex?.Dispose();
            currTex?.Dispose();
            fallbackOperation?.Dispose();
        }

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
            if (feature is null)
            {
                onBackendObserved?.Invoke(false);
                fallbackOperation?.Render(context);
                return;
            }
            var drawnOnGpu = false;
            using (var lease = feature.Lease())
            {
                var hasGpu = lease.GrContext is not null;
                var effect = waterFlow ? WaterEffect : RadioEffect;
                if (hasGpu && effect is not null)
                {
                    var opacity = (float)Math.Clamp(lease.CurrentOpacity, 0, 1);
                    drawnOnGpu = DrawWithEffect(
                        lease.SkCanvas, effect, Bounds, waterFlow,
                        prevTex, prevSize, prevInvScale,
                        currTex, currSize, currInvScale,
                        palette, transition, hasTransition, seconds, opacity);
                }
            }
            if (drawnOnGpu)
            {
                onBackendObserved?.Invoke(true);
                return;
            }
            onBackendObserved?.Invoke(false);
            fallbackOperation?.Render(context);
        }
    }
}
