using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Playback;

public sealed class DockGlass : Control
{
    internal const double Radius = 26;

    private double _cornerRadius = Radius;
    private bool _freezeBackdrop;
    private SKRectI? _restingCaptureArea;
    private BackdropCache? _cache;

    public DockGlass()
    {
        DetachedFromVisualTree += (_, _) => ReleaseCache();
    }

    internal double CornerRadius
    {
        get => _cornerRadius;
        set
        {
            if (_cornerRadius == value) return;
            _cornerRadius = value;
            InvalidateVisual();
        }
    }

    internal bool FreezeBackdrop => _freezeBackdrop;

    internal void SetTransitionFreeze(bool frozen, bool discardStale = false, SKRectI? restingCaptureArea = null)
    {
        _restingCaptureArea = frozen ? restingCaptureArea : null;
        if (discardStale) _cache?.MarkCaptureStale();
        if (_freezeBackdrop == frozen) return;
        _freezeBackdrop = frozen;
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
        _cache ??= new BackdropCache();
        context.Custom(new Frost(
            new Rect(Bounds.Size), _cache, InvalidateVisual, CornerRadius, _freezeBackdrop, _restingCaptureArea));
    }

    // Persistent GPU scratch surfaces and the last blurred snapshot survive across
    // InvalidateVisual() frames and are reference-counted so queued render-thread
    // draw operations never touch a disposed surface.
    internal sealed class BackdropCache : IDisposable
    {
        private readonly object _sync = new();
        private int _references = 1;
        private int _ownerDisposed;
        private SKImage? _background;
        private SKSurface? _tiles;
        private SKSurface? _small, _blurred;
        private SKImage? _cachedOutput;
        private SKRectI _footprint;
        private bool _captureStale;
        private bool _refreshQueued;

        // Keep dark colours intact and roll bright artwork off under white controls.
        private static readonly byte[] Highlights = Enumerable.Range(0, 256)
            .Select(v => (byte)(v <= 64 ? v : 64 + (v - 64) * .38)).ToArray();
        private static readonly SKColorFilter Tone = SKColorFilter.CreateTable(null, Highlights, Highlights, Highlights);

        private static SKSurface? Buffer(SKSurface source, SKImageInfo info) =>
            source.Context is { } gpu ? SKSurface.Create(gpu, false, info) : SKSurface.Create(info);

        internal void MarkCaptureStale()
        {
            lock (_sync)
            {
                _captureStale = true;
            }
        }

        internal void AddReference()
        {
            while (true)
            {
                var references = Volatile.Read(ref _references);
                if (references <= 0) throw new ObjectDisposedException(nameof(BackdropCache));
                if (Interlocked.CompareExchange(ref _references, references + 1, references) == references)
                    return;
            }
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref _references) != 0) return;
            lock (_sync)
            {
                _background?.Dispose();
                _tiles?.Dispose();
                _small?.Dispose();
                _blurred?.Dispose();
                _cachedOutput?.Dispose();
                _background = null;
                _tiles = null;
                _small = null;
                _blurred = null;
                _cachedOutput = null;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ownerDisposed, 1) == 0) Release();
        }

        private bool MergeTile(SKSurface surface, SKRectI dirty)
        {
            // Only the dirty region contains current page pixels. The rest can
            // still have transport controls, which must never enter the blur.
            using var tile = surface.Snapshot(dirty);
            if (tile is null) return false;
            if (_tiles is null)
            {
                if (_background is null) return false;
                var info = new SKImageInfo(_footprint.Width, _footprint.Height);
                _tiles = Buffer(surface, info);
                if (_tiles is null) return false;
                _tiles.Canvas.Clear();
                _tiles.Canvas.DrawImage(_background, 0, 0);
                _background.Dispose();
                _background = null;
            }
            _tiles.Canvas.DrawImage(tile, dirty.Left - _footprint.Left, dirty.Top - _footprint.Top);
            return true;
        }

        internal void Paint(
            SKSurface surface,
            SKCanvas canvas,
            Rect bounds,
            double radius,
            float opacity,
            Action? refresh,
            bool frozen,
            SKRectI? restingCaptureArea)
        {
            lock (_sync)
            {
                var rect = SKRect.Create((float)bounds.Width, (float)bounds.Height);
                if (frozen && !_captureStale && _cachedOutput is not null)
                {
                    DrawCachedOutput(canvas, rect, radius, opacity, _cachedOutput, _footprint);
                    return;
                }

                var matrix = canvas.TotalMatrix;
                var area = frozen && restingCaptureArea is { IsEmpty: false } resting
                    ? resting
                    : SKRectI.Ceiling(matrix.MapRect(rect));
                if (area.IsEmpty) return;

                if (frozen)
                {
                    // Capture once at the resting dock footprint so the rest of the open/close
                    // slide-and-scale animation draws a single screen-locked quad with zero GPU stalls.
                    var image = surface.Snapshot(area);
                    if (image is null)
                    {
                        if (_cachedOutput is not null)
                            DrawCachedOutput(canvas, rect, radius, opacity, _cachedOutput, _footprint);
                        return;
                    }
                    _background?.Dispose();
                    _background = image;
                    _footprint = area;
                    _tiles?.Dispose();
                    _tiles = null;
                    _captureStale = false;
                    var scaleX = Math.Max(0.5f, Math.Abs(matrix.ScaleX));
                    var scaleY = Math.Max(0.5f, Math.Abs(matrix.ScaleY));
                    var output = BuildBlurredOutput(surface, area, scaleX, scaleY);
                    if (output is null) return;
                    _cachedOutput?.Dispose();
                    _cachedOutput = output;
                    DrawCachedOutput(canvas, rect, radius, opacity, _cachedOutput, _footprint);
                    return;
                }

                var dirty = SKRectI.Intersect(area, canvas.DeviceClipBounds);
                if (dirty.IsEmpty) return;
                _refreshQueued = false;
                if (_captureStale || _footprint != area || (dirty == area && canvas.IsClipRect))
                {
                    var image = surface.Snapshot(area);
                    if (image is null) return;
                    _background?.Dispose();
                    _background = image;
                    _footprint = area;
                    _tiles?.Dispose();
                    _tiles = null;
                    _captureStale = false;
                }
                else if ((!canvas.IsClipRect || !MergeTile(surface, dirty)) && !_refreshQueued && refresh is not null)
                {
                    // Disjoint clips may contain old buttons between tiles. Ask for
                    // one clean frame instead of copying their entire bounding box.
                    _refreshQueued = true;
                    Dispatcher.UIThread.Post(refresh, DispatcherPriority.Render);
                }

                var liveOutput = BuildBlurredOutput(surface, area, matrix.ScaleX, matrix.ScaleY);
                if (liveOutput is null) return;
                _cachedOutput?.Dispose();
                _cachedOutput = liveOutput;

                using var paint = new SKPaint
                {
                    FilterQuality = SKFilterQuality.Low,
                    BlendMode = SKBlendMode.SrcOver,
                    Color = SKColors.White.WithAlpha((byte)(opacity * 255))
                };
                using var restore = new SKAutoCanvasRestore(canvas);
                using var rounded = new SKRoundRect(rect, (float)radius);
                canvas.ClipRoundRect(rounded, SKClipOperation.Intersect, true);
                canvas.ResetMatrix();
                canvas.DrawImage(_cachedOutput, area, paint);
            }
        }

        private SKImage? BuildBlurredOutput(SKSurface surface, SKRectI area, float scaleX, float scaleY)
        {
            if (_background is null && _tiles is null) return null;
            // Downsample the backdrop only. Keep the blur radius in logical units.
            var info = new SKImageInfo((area.Width + 3) / 4, (area.Height + 3) / 4);
            if (info.Width <= 0 || info.Height <= 0) return null;
            if (_small?.Canvas.DeviceClipBounds.Size != info.Size || _blurred is null)
            {
                _small?.Dispose();
                _blurred?.Dispose();
                _small = Buffer(surface, info);
                _blurred = Buffer(surface, info);
            }
            if (_small is null || _blurred is null) return null;
            using var merged = _tiles?.Snapshot();
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.Low, BlendMode = SKBlendMode.Src };
            _small.Canvas.DrawImage(merged ?? _background!, SKRect.Create(info.Width, info.Height), paint);
            using var filter = SKImageFilter.CreateBlur(
                24 * scaleX * info.Width / area.Width,
                24 * scaleY * info.Height / area.Height,
                SKShaderTileMode.Clamp);
            // Keep the blur fringe opaque so controls from the previous frame cannot bleed through.
            _blurred.Canvas.Clear(SKColors.Black);
            using var blur = new SKPaint { ImageFilter = filter, ColorFilter = Tone };
            _blurred.Canvas.DrawSurface(_small, 0, 0, blur);
            return _blurred.Snapshot();
        }

        private static void DrawCachedOutput(
            SKCanvas canvas, SKRect rect, double radius, float opacity, SKImage output, SKRectI footprint)
        {
            using var restore = new SKAutoCanvasRestore(canvas);
            using var rounded = new SKRoundRect(rect, (float)radius);
            canvas.ClipRoundRect(rounded, SKClipOperation.Intersect, true);
            var alpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);
            if (footprint.Width > 0 && footprint.Height > 0 && output.Width > 0 && output.Height > 0)
            {
                // Anchor the blurred backdrop in device space so gliding, scaling, or horizontal
                // morphing reveals the exact underlying pixels 1:1 with zero squashing or settle snap.
                var deviceBounds = canvas.TotalMatrix.MapRect(rect);
                canvas.ResetMatrix();
                var deviceMatrix = SKMatrix.CreateScaleTranslation(
                    (float)footprint.Width / output.Width,
                    (float)footprint.Height / output.Height,
                    footprint.Left,
                    footprint.Top);
                using var shader = SKShader.CreateImage(
                    output, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, deviceMatrix);
                using var paint = new SKPaint
                {
                    FilterQuality = SKFilterQuality.Low,
                    BlendMode = SKBlendMode.SrcOver,
                    Shader = shader,
                    Color = SKColors.White.WithAlpha(alpha)
                };
                canvas.DrawRect(deviceBounds, paint);
                return;
            }

            using var fallback = new SKPaint
            {
                FilterQuality = SKFilterQuality.Low,
                BlendMode = SKBlendMode.SrcOver,
                Color = SKColors.White.WithAlpha(alpha)
            };
            canvas.DrawImage(output, rect, fallback);
        }
    }

    // A dirty tile only contains fresh background inside the clip. Outside that
    // tile the surface can still contain the previous frame's buttons and text.
    internal sealed class Frost : ICustomDrawOperation
    {
        private readonly BackdropCache _cache;
        private readonly bool _ownsCache;
        private readonly Action? _refresh;
        private readonly double _radius;
        private readonly bool _frozen;
        private readonly SKRectI? _restingCaptureArea;
        private bool _disposed;

        public Frost(Rect bounds, Action? refresh = null, double radius = Radius)
        {
            Bounds = bounds;
            _cache = new BackdropCache();
            _ownsCache = true;
            _refresh = refresh;
            _radius = radius;
        }

        internal Frost(
            Rect bounds,
            BackdropCache cache,
            Action? refresh,
            double radius,
            bool frozen,
            SKRectI? restingCaptureArea)
        {
            Bounds = bounds;
            _cache = cache;
            _cache.AddReference();
            _ownsCache = false;
            _refresh = refresh;
            _radius = radius;
            _frozen = frozen;
            _restingCaptureArea = restingCaptureArea;
        }

        public Rect Bounds { get; }
        public bool HitTest(Point point) => false;
        // Equal bounds do not mean equal pixels after a page transition.
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsCache) _cache.Dispose();
            else _cache.Release();
        }

        internal void Paint(SKSurface surface, SKCanvas canvas, float opacity) =>
            _cache.Paint(surface, canvas, Bounds, _radius, opacity, _refresh, _frozen, _restingCaptureArea);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature api) return;
            using var lease = api.Lease();
            if (lease.SkSurface is not { } surface || lease.CurrentOpacity <= 0) return;
            Paint(surface, lease.SkCanvas, (float)lease.CurrentOpacity);
        }
    }
}
