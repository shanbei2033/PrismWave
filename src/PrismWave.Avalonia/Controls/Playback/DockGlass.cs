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

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width > 0 && Bounds.Height > 0)
            context.Custom(new Frost(new Rect(Bounds.Size), InvalidateVisual, CornerRadius));
    }

    // A dirty tile only contains fresh background inside the clip. Outside that
    // tile the surface can still contain the previous frame's buttons and text.
    internal sealed class Frost(Rect bounds, Action? refresh = null, double radius = Radius) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point point) => false;
        // Equal bounds do not mean equal pixels after a page transition.
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        private SKImage? _background;
        private SKSurface? _tiles;
        private SKSurface? _small, _blurred;
        // Keep dark colours intact and roll bright artwork off under white controls.
        private static readonly byte[] Highlights = Enumerable.Range(0, 256)
            .Select(v => (byte)(v <= 64 ? v : 64 + (v - 64) * .38)).ToArray();
        private static readonly SKColorFilter Tone = SKColorFilter.CreateTable(null, Highlights, Highlights, Highlights);
        private static SKSurface? Buffer(SKSurface source, SKImageInfo info) =>
            source.Context is { } gpu ? SKSurface.Create(gpu, false, info) : SKSurface.Create(info);
        private SKRectI _footprint;
        private bool _refreshQueued;
        public void Dispose()
        {
            _background?.Dispose();
            _tiles?.Dispose();
            _small?.Dispose();
            _blurred?.Dispose();
        }

        private bool MergeTile(SKSurface surface, SKRectI dirty)
        {
            // Only the dirty region contains current page pixels. The rest can
            // still have transport controls, which must never enter the blur.
            using var tile = surface.Snapshot(dirty);
            if (tile is null) return false;
            if (_tiles is null)
            {
                var info = new SKImageInfo(_footprint.Width, _footprint.Height);
                _tiles = Buffer(surface, info);
                if (_tiles is null) return false;
                _tiles.Canvas.Clear();
                _tiles.Canvas.DrawImage(_background!, 0, 0);
                _background!.Dispose();
                _background = null;
            }
            _tiles.Canvas.DrawImage(tile, dirty.Left - _footprint.Left, dirty.Top - _footprint.Top);
            return true;
        }

        internal void Paint(SKSurface surface, SKCanvas canvas, float opacity)
        {
            var rect = SKRect.Create((float)bounds.Width, (float)bounds.Height);
            var matrix = canvas.TotalMatrix;
            var area = SKRectI.Ceiling(matrix.MapRect(rect));
            if (area.IsEmpty) return;
            var dirty = SKRectI.Intersect(area, canvas.DeviceClipBounds);
            if (dirty.IsEmpty) return;
            if (_footprint != area || (dirty == area && canvas.IsClipRect))
            {
                var image = surface.Snapshot(area);
                if (image is null) return;
                _background?.Dispose();
                _background = image;
                _footprint = area;
                _tiles?.Dispose();
                _tiles = null;
            }
            else if ((!canvas.IsClipRect || !MergeTile(surface, dirty)) && !_refreshQueued && refresh is not null)
            {
                // Disjoint clips may contain old buttons between tiles. Ask for
                // one clean frame instead of copying their entire bounding box.
                _refreshQueued = true;
                Dispatcher.UIThread.Post(refresh, DispatcherPriority.Render);
            }
            // Downsample the backdrop only. Keep the blur radius in logical units.
            var info = new SKImageInfo((area.Width + 3) / 4, (area.Height + 3) / 4);
            if (_small?.Canvas.DeviceClipBounds.Size != info.Size || _blurred is null)
            {
                _small?.Dispose();
                _blurred?.Dispose();
                _small = Buffer(surface, info);
                _blurred = Buffer(surface, info);
            }
            if (_small is null || _blurred is null) return;
            using var merged = _tiles?.Snapshot();
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.Low, BlendMode = SKBlendMode.Src };
            _small.Canvas.DrawImage(merged ?? _background!, SKRect.Create(info.Width, info.Height), paint);
            using var filter = SKImageFilter.CreateBlur(24 * matrix.ScaleX * info.Width / area.Width,
                24 * matrix.ScaleY * info.Height / area.Height, SKShaderTileMode.Clamp);
            // Keep the blur fringe opaque so controls from the previous frame cannot bleed through.
            _blurred.Canvas.Clear(SKColors.Black);
            using var blur = new SKPaint { ImageFilter = filter, ColorFilter = Tone };
            _blurred.Canvas.DrawSurface(_small, 0, 0, blur);
            using var output = _blurred.Snapshot();
            paint.BlendMode = SKBlendMode.SrcOver;
            paint.Color = SKColors.White.WithAlpha((byte)(opacity * 255));
            using var restore = new SKAutoCanvasRestore(canvas);
            using var rounded = new SKRoundRect(rect, (float)radius);
            canvas.ClipRoundRect(rounded, SKClipOperation.Intersect, true);
            canvas.ResetMatrix();
            canvas.DrawImage(output, area, paint);
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature api) return;
            using var lease = api.Lease();
            if (lease.SkSurface is not { } surface || lease.CurrentOpacity <= 0) return;
            Paint(surface, lease.SkCanvas, (float)lease.CurrentOpacity);
        }
    }
}
