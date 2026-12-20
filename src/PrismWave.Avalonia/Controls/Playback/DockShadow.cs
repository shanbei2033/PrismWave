using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Playback;

/// <summary>
/// Cached soft drop shadow matching BoxShadow="0 7 24 -3 #40000000" without hitting Skia's
/// per-frame blurred-RRect cache miss while the floating dock scales or morphs.
/// </summary>
public sealed class DockShadow : Control
{
    private const float OffsetY = 7f;
    private const float BlurRadius = 24f;
    private const float BlurSigma = BlurRadius * 0.5f;
    private const float Spread = -3f;
    private const float Padding = 44f;
    private const float TextureScale = 0.5f;

    private double _cornerRadius = DockGlass.Radius;
    private bool _freezeTexture;
    private ShadowCache? _cache;

    public DockShadow()
    {
        IsHitTestVisible = false;
        DetachedFromVisualTree += (_, _) => ReleaseCache();
    }

    internal double CornerRadius
    {
        get => _cornerRadius;
        set
        {
            if (Math.Abs(_cornerRadius - value) < 0.01) return;
            _cornerRadius = value;
            InvalidateVisual();
        }
    }

    internal void SetTransitionFreeze(bool frozen)
    {
        if (_freezeTexture == frozen) return;
        _freezeTexture = frozen;
        if (!frozen) InvalidateVisual();
    }

    private void ReleaseCache()
    {
        var cache = _cache;
        _cache = null;
        cache?.Dispose();
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        _cache ??= new ShadowCache();
        context.Custom(new ShadowOperation(new Rect(Bounds.Size), _cache, _cornerRadius, _freezeTexture));
    }

    internal sealed class ShadowCache : IDisposable
    {
        private readonly object _sync = new();
        private int _references = 1;
        private int _ownerDisposed;
        private SKImage? _image;
        private int _width;
        private int _height;
        private int _radius;

        internal void AddReference()
        {
            while (true)
            {
                var references = Volatile.Read(ref _references);
                if (references <= 0) throw new ObjectDisposedException(nameof(ShadowCache));
                if (Interlocked.CompareExchange(ref _references, references + 1, references) == references)
                    return;
            }
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref _references) != 0) return;
            lock (_sync)
            {
                _image?.Dispose();
                _image = null;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ownerDisposed, 1) == 0) Release();
        }

        internal void Draw(SKCanvas canvas, Rect logicalBounds, double cornerRadius, float opacity, bool frozen)
        {
            lock (_sync)
            {
                var width = Math.Max(1, (int)Math.Round(logicalBounds.Width));
                var height = Math.Max(1, (int)Math.Round(logicalBounds.Height));
                var radius = Math.Max(0, (int)Math.Round(cornerRadius));

                if (_image is null || (!frozen && (_width != width || _height != height || _radius != radius)))
                {
                    var next = BuildShadow(width, height, radius);
                    if (next is not null)
                    {
                        _image?.Dispose();
                        _image = next;
                        _width = width;
                        _height = height;
                        _radius = radius;
                    }
                }

                if (_image is null) return;
                var destination = new SKRect(
                    -Padding,
                    -Padding + OffsetY,
                    (float)logicalBounds.Width + Padding,
                    (float)logicalBounds.Height + Padding + OffsetY);
                using var paint = new SKPaint
                {
                    FilterQuality = SKFilterQuality.Low,
                    IsAntialias = true,
                    Color = SKColors.White.WithAlpha((byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255))
                };
                canvas.DrawImage(_image, destination, paint);
            }
        }

        private static SKImage? BuildShadow(int width, int height, int radius)
        {
            var pixelWidth = Math.Max(1, (int)Math.Ceiling((width + Padding * 2) * TextureScale));
            var pixelHeight = Math.Max(1, (int)Math.Ceiling((height + Padding * 2) * TextureScale));
            var info = new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            if (surface is null) return null;
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(TextureScale, TextureScale);

            var shape = new SKRect(
                Padding - Spread,
                Padding - Spread,
                Padding + width + Spread,
                Padding + height + Spread);
            if (shape.Width <= 0 || shape.Height <= 0) return surface.Snapshot();

            var shapeRadius = Math.Max(0f, radius + Spread);
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, BlurSigma);
            using var paint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(0, 0, 0, 0x40),
                MaskFilter = blur
            };
            using var rrect = new SKRoundRect(shape, shapeRadius);
            canvas.DrawRoundRect(rrect, paint);
            return surface.Snapshot();
        }
    }

    private sealed class ShadowOperation : ICustomDrawOperation
    {
        private readonly Rect _logicalBounds;
        private readonly ShadowCache _cache;
        private readonly double _cornerRadius;
        private readonly bool _frozen;
        private bool _disposed;

        internal ShadowOperation(Rect logicalBounds, ShadowCache cache, double cornerRadius, bool frozen)
        {
            _logicalBounds = logicalBounds;
            _cache = cache;
            _cache.AddReference();
            _cornerRadius = cornerRadius;
            _frozen = frozen;
            Bounds = new Rect(
                -Padding,
                -Padding + OffsetY,
                logicalBounds.Width + Padding * 2,
                logicalBounds.Height + Padding * 2);
        }

        public Rect Bounds { get; }
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cache.Release();
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature api) return;
            using var lease = api.Lease();
            if (lease.CurrentOpacity <= 0) return;
            _cache.Draw(lease.SkCanvas, _logicalBounds, _cornerRadius, (float)lease.CurrentOpacity, _frozen);
        }
    }
}
