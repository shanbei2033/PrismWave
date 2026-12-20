using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.VisualTree;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>Retains one piece of artwork while it travels between the dock and FullPlay.</summary>
public sealed class SharedCoverLayer : Control, IRevealParticipant
{
    internal readonly record struct Pose(
        Point Center,
        double Side,
        double Radius,
        double RadiusVelocity,
        double Progress,
        double Angle,
        Vector CenterVelocity,
        double SideVelocity,
        double AngularVelocity);

    private readonly MatrixTransform _transform = new();
    private Border? _small;
    private Border? _large;
    private StableCoverImage? _thumbnail;
    private StableCoverImage? _art;
    private CoverTiltPresenter? _tiltPresenter;
    private Bitmap? _bitmap;
    private Bitmap? _failedArtwork;
    private ArtworkPair? _frameArtwork;
    private FormattedText? _note;
    private double _sourceOpacity;
    internal Pose? Current { get; private set; }
    private Pose? _segmentStart;
    private Pose? _segmentTarget;
    private double _segmentStartTime;
    private double _lastRetargetTime = double.NegativeInfinity;
    private double _segmentDuration;
    private double _segmentOriginalDuration;
    private double _angleTarget;
    private bool _segmentUsesArc;
    private bool _expanding;

    internal bool Active => _small is not null;

    private static int _warmedUp;

    internal static void WarmUp()
    {
        if (Interlocked.Exchange(ref _warmedUp, 1) != 0) return;
        try
        {
            var sampleInfo = new SKImageInfo(8, 8, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var sampleSurface = SKSurface.Create(sampleInfo);
            if (sampleSurface is null) return;
            sampleSurface.Canvas.Clear(new SKColor(180, 90, 60));
            using var sampleImage = sampleSurface.Snapshot();
            if (sampleImage is null) return;
            using var pair = ArtworkPair.CreateFromImage(sampleImage);
            using var renderSurface = SKSurface.Create(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (renderSurface is null) return;
            var pose = new Pose(new Point(32, 32), 64, 8, 0, .5, 1.1, default, 0, 0);
            _ = CoverFlightMotion.Hermite(0, 1, 0, .6, .5);
            _ = CoverFlightMotion.Hermite(default, new Point(10, 10), default, .6, .5);
            ArtworkPair.RenderSample(renderSurface.Canvas, pair, pose);
        }
        catch
        {
            // Warmup is best-effort and must never affect startup.
        }
    }

    public SharedCoverLayer()
    {
        RenderTransform = _transform;
        DetachedFromVisualTree += (_, _) => Finish();
    }

    internal void Begin(Border small, StableCoverImage thumbnail, Border large, StableCoverImage art, double sourceOpacity)
    {
        if (ReferenceEquals(_large, large)) return;
        Finish();
        _small = small;
        _large = large;
        _thumbnail = thumbnail;
        _art = art;
        _tiltPresenter = large.GetVisualDescendants().OfType<CoverTiltPresenter>().FirstOrDefault();
        _tiltPresenter?.SetMotionSuppressed(true);
        _sourceOpacity = sourceOpacity;
    }

    double IRevealParticipant.DurationMilliseconds(bool expanding, double distance)
    {
        _expanding = expanding;
        _segmentDuration = Math.Max(65, (expanding ? 600 : 500) * Math.Sqrt(distance)) / 1000;
        _segmentOriginalDuration = _segmentDuration;
        _segmentStartTime = 0;
        _lastRetargetTime = double.NegativeInfinity;
        _angleTarget = CoverFlightMotion.RotationTarget(expanding);
        // The launch arc belongs to the first uninterrupted segment. A reversal or
        // retarget starts from the complete displayed pose, including its arc velocity;
        // adding another arc would replay that displacement and lift.
        _segmentUsesArc = Current is null;
        var measured = MeasureCover(expanding ? _small : _large, expanding ? 0 : 1);
        _segmentTarget = MeasureCover(expanding ? _large : _small, expanding ? 1 : 0);
        _segmentStart = Current ?? (measured is { } pose
            ? pose with { Angle = expanding ? 0 : Math.Tau }
            : null);
        return _segmentDuration * 1000;
    }

    private static readonly Vector FlightArc = new(19, -24);
    private static double ArcEnvelope(double t) => 16 * t * t * (1 - t) * (1 - t);
    private static double ArcEnvelopeDerivative(double t) => 32 * t * (1 - t) * (1 - 2 * t);
    private static double Ease(double t) => CoverFlightMotion.SmoothStep(t);

    private Pose? MeasureCover(Border? cover, double progress)
    {
        if (cover is null || Parent is not Visual space || !cover.IsEffectivelyVisible || cover.Bounds.Width <= 0 ||
            cover.TranslatePoint(default, space) is not { } corner ||
            cover.TranslatePoint(new Point(cover.Bounds.Width / 2, cover.Bounds.Height / 2), space) is not { } center)
            return null;
        var side = 2 * (center.X - corner.X);
        if (!(side > 0) || !double.IsFinite(side)) return null;
        var radius = cover.CornerRadius.TopLeft * CoverFlightMotion.ArtworkSide / side;
        return new(center, side, radius, 0, progress, 0, default, 0, 0);
    }

    double IRevealParticipant.Advance(double t, double from, double to, double seconds)
    {
        var progress = from + (to - from) * Ease(t);
        if (_small is null || _large is null) return progress;

        var opening = _expanding;
        var destination = MeasureCover(opening ? _large : _small, to);
        var measured = MeasureCover(opening ? _small : _large, from);
        var origin = _segmentStart ?? Current ?? (measured is { } measuredStart
            ? measuredStart with { Angle = opening ? 0 : Math.Tau }
            : null);
        if (destination is not { } target || origin is not { } start)
        {
            // The first layout may not have run yet. A truly hidden dock has no landing site.
            if (Current is not null) Finish();
            return progress;
        }

        var poseOrigin = start;
        if (_segmentTarget is not { } previousTarget || Current is null)
        {
            _segmentTarget = target;
        }
        else if (Current is { } current &&
                 HasTargetMoved(previousTarget, target) &&
                 ((t - _lastRetargetTime) * _segmentOriginalDuration >= .08 ||
                  TargetDistance(previousTarget, target) > 12))
        {
            // Advance the old segment to this frame's timestamp before changing its
            // destination. Repeated large layout changes therefore cannot reset local
            // progress to zero and freeze the artwork in place.
            poseOrigin = EvaluatePose(t, progress, start, previousTarget);
            _segmentStart = poseOrigin;
            _segmentStartTime = Math.Clamp(t, 0, .999);
            _segmentDuration = Math.Max(.001, _segmentOriginalDuration * (1 - _segmentStartTime));
            _segmentTarget = target;
            _lastRetargetTime = t;
            _segmentUsesArc = false;
        }

        var pose = EvaluatePose(t, progress, poseOrigin, target);
        Current = pose;
        var art = _art!.Artwork ?? _thumbnail!.Artwork;
        if (!ReferenceEquals(_bitmap, art) ||
            (_frameArtwork is null && art is not null && !ReferenceEquals(_failedArtwork, art)))
        {
            ArtworkPair? next = null;
            try
            {
                if (art is not null) next = ArtworkPair.Create(art);
                _failedArtwork = null;
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ObjectDisposedException)
            {
                // Keep the transition alive and use its flat-image fallback if a source
                // bitmap is concurrently replaced or cannot be copied into a Skia image.
                _failedArtwork = art;
            }

            var previous = _frameArtwork;
            _frameArtwork = next;
            _bitmap = art;
            previous?.Dispose();
        }

        if (_small.Opacity != 0) _small.Opacity = 0;
        if (_large.Opacity != 0) _large.Opacity = 0;
        _large.IsHitTestVisible = false;
        Opacity = _sourceOpacity + (1 - _sourceOpacity) * Math.Min(1, progress * 5);
        _transform.Matrix = Matrix.CreateTranslation(-CoverFlightMotion.LayerCenter, -CoverFlightMotion.LayerCenter)
            * Matrix.CreateScale(pose.Side / CoverFlightMotion.ArtworkSide, pose.Side / CoverFlightMotion.ArtworkSide)
            * Matrix.CreateTranslation(pose.Center.X, pose.Center.Y);
        InvalidateVisual();
        return progress;
    }

    private Pose EvaluatePose(double t, double progress, Pose origin, Pose target)
    {
        var segmentStartTime = Math.Clamp(_segmentStartTime, 0, .999);
        var segmentT = Math.Clamp((t - segmentStartTime) / (1 - segmentStartTime), 0, 1);
        var duration = Math.Max(.001, _segmentDuration);
        var (center, centerVelocity) = CoverFlightMotion.Hermite(
            origin.Center, target.Center, origin.CenterVelocity, duration, segmentT);
        if (_segmentUsesArc)
        {
            center += FlightArc * ArcEnvelope(segmentT);
            centerVelocity += FlightArc * (ArcEnvelopeDerivative(segmentT) / duration);
        }

        var (angle, angleVelocity) = CoverFlightMotion.Hermite(
            origin.Angle, _angleTarget, origin.AngularVelocity, duration, segmentT);
        var (side, sideVelocity) = CoverFlightMotion.Hermite(
            origin.Side, target.Side, origin.SideVelocity, duration, segmentT);
        var (radius, radiusVelocity) = CoverFlightMotion.Hermite(
            origin.Radius, target.Radius, origin.RadiusVelocity, duration, segmentT);
        side = Math.Max(1, side);

        return new Pose(center, side, radius, radiusVelocity, progress, angle,
            centerVelocity, sideVelocity, angleVelocity);
    }

    private static bool HasTargetMoved(Pose previous, Pose current) =>
        TargetDistance(previous, current) > .5;

    private static double TargetDistance(Pose previous, Pose current) =>
        Math.Max(
            ((Vector)(current.Center - previous.Center)).Length,
            Math.Max(Math.Abs(current.Side - previous.Side), Math.Abs(current.Radius - previous.Radius)));

    public override void Render(DrawingContext context)
    {
        if (Current is not { } pose || _small is null) return;

        if (_frameArtwork is { } artwork)
        {
            context.Custom(artwork.CreateOperation(pose));
            return;
        }

        var placeholder = new Rect(
            CoverFlightMotion.LayerCenter - CoverFlightMotion.ArtworkSide / 2,
            CoverFlightMotion.LayerCenter - CoverFlightMotion.ArtworkSide / 2,
            CoverFlightMotion.ArtworkSide,
            CoverFlightMotion.ArtworkSide);
        var radius = Math.Clamp(pose.Radius, 0, CoverFlightMotion.ArtworkSide / 2);
        if (_bitmap is { } fallback)
        {
            var size = fallback.Size;
            var sourceSide = Math.Min(size.Width, size.Height);
            var source = new Rect(
                (size.Width - sourceSide) / 2,
                (size.Height - sourceSide) / 2,
                sourceSide,
                sourceSide);
            using var clip = context.PushClip(new RoundedRect(placeholder, radius));
            context.DrawImage(fallback, source, placeholder);
            return;
        }

        context.DrawRectangle(_small.Background, null, new RoundedRect(placeholder, radius));
        _note ??= new FormattedText("\uE8D6", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe Fluent Icons,Segoe MDL2 Assets"), 88,
            new SolidColorBrush(Color.Parse("#A3A3B1")));
        var scale = (23 + (88 - 23) * pose.Progress) / 88;
        using var transform = context.PushTransform(
            Matrix.CreateTranslation(-_note.Width * scale / 2, -_note.Height * scale / 2)
            * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(CoverFlightMotion.LayerCenter, CoverFlightMotion.LayerCenter));
        context.DrawText(_note, default);
    }

    public void Finish()
    {
        if (_small is null) return;
        var small = _small;
        var large = _large!;
        var thumbnail = _thumbnail!;
        var art = _art!;
        var tiltPresenter = _tiltPresenter;
        var bitmap = _bitmap;
        _small = null;
        _large = null;
        _thumbnail = null;
        _art = null;
        _tiltPresenter = null;
        _bitmap = null;
        _failedArtwork = null;
        var frameArtwork = _frameArtwork;
        _frameArtwork = null;
        _segmentStart = null;
        _segmentTarget = null;
        _segmentStartTime = 0;
        _lastRetargetTime = double.NegativeInfinity;
        _segmentDuration = 0;
        _segmentOriginalDuration = 0;
        _segmentUsesArc = false;
        Current = null;
        small.Opacity = 1;
        large.Opacity = 1;
        large.IsHitTestVisible = true;
        frameArtwork?.Dispose();
        tiltPresenter?.SetMotionSuppressed(false);
        InvalidateVisual();
        if (thumbnail.SourcePath == art.SourcePath)
        {
            thumbnail.AdoptPreview(bitmap);
            art.AdoptPreview(bitmap);
        }
    }

    private sealed class ArtworkPair : IDisposable
    {
        private int _references = 1;
        private int _ownerDisposed;
        private readonly SKImage _front;
        private readonly SKShader _frontShader;
        private readonly SKShader _backShader;
        private readonly SKImage _leftEdge;
        private readonly SKImage _rightEdge;
        private readonly SKShader _leftEdgeShader;
        private readonly SKShader _rightEdgeShader;

        private ArtworkPair(
            SKImage front,
            SKShader frontShader,
            SKShader backShader,
            SKImage leftEdge,
            SKImage rightEdge,
            SKShader leftEdgeShader,
            SKShader rightEdgeShader)
        {
            _front = front;
            _frontShader = frontShader;
            _backShader = backShader;
            _leftEdge = leftEdge;
            _rightEdge = rightEdge;
            _leftEdgeShader = leftEdgeShader;
            _rightEdgeShader = rightEdgeShader;
        }

        internal static ArtworkPair Create(Bitmap source)
        {
            var size = source.PixelSize;
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var byteCount = info.BytesSize;
            var bytes = ArrayPool<byte>.Shared.Rent(byteCount);
            SKImage? original = null;
            try
            {
                var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                try
                {
                    var address = handle.AddrOfPinnedObject();
                    source.CopyPixels(new PixelRect(size), address, byteCount, info.RowBytes);
                    original = SKImage.FromPixelCopy(info, address, info.RowBytes)
                        ?? throw new InvalidOperationException("Could not copy cover pixels for the transition.");
                }
                finally { handle.Free(); }
            }
            finally { ArrayPool<byte>.Shared.Return(bytes); }

            using var ownedOriginal = original;
            return CreateFromImage(ownedOriginal);
        }

        internal static ArtworkPair CreateFromImage(SKImage ownedOriginal)
        {
            var width = ownedOriginal.Width;
            var height = ownedOriginal.Height;
            SKImage? front = null;
            SKImage? leftEdge = null;
            SKImage? rightEdge = null;
            SKShader? frontShader = null;
            SKShader? backShader = null;
            SKShader? leftEdgeShader = null;
            SKShader? rightEdgeShader = null;
            try
            {
                var side = (int)CoverFlightMotion.ArtworkSide;
                using var frontSurface = SKSurface.Create(new SKImageInfo(
                    side, side, SKColorType.Bgra8888, SKAlphaType.Premul))
                    ?? throw new InvalidOperationException("Could not create the cover transition surface.");
                var sourceSide = Math.Min(width, height);
                var sourceRect = new SKRect(
                    (width - sourceSide) / 2f,
                    (height - sourceSide) / 2f,
                    (width + sourceSide) / 2f,
                    (height + sourceSide) / 2f);
                var face = new SKRect(0, 0, side, side);
                using var imagePaint = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = true };
                frontSurface.Canvas.Clear(SKColors.Transparent);
                frontSurface.Canvas.DrawImage(ownedOriginal, sourceRect, face, imagePaint);
                (leftEdge, rightEdge) = CreateEdgeExtensions(frontSurface, side);
                front = frontSurface.Snapshot()
                    ?? throw new InvalidOperationException("Could not snapshot the cover front.");

                frontShader = SKShader.CreateImage(front, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp)
                    ?? throw new InvalidOperationException("Could not create the cover front shader.");
                // Mirror the front face through the shader matrix instead of rasterizing a second 420x420 surface.
                backShader = SKShader.CreateImage(
                    front, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
                    SKMatrix.CreateScaleTranslation(-1, 1, side, 0))
                    ?? throw new InvalidOperationException("Could not create the cover back shader.");
                leftEdgeShader = SKShader.CreateImage(leftEdge, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp)
                    ?? throw new InvalidOperationException("Could not create the left cover edge shader.");
                rightEdgeShader = SKShader.CreateImage(rightEdge, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp)
                    ?? throw new InvalidOperationException("Could not create the right cover edge shader.");
                var pair = new ArtworkPair(
                    front, frontShader, backShader,
                    leftEdge, rightEdge, leftEdgeShader, rightEdgeShader);
                front = null;
                leftEdge = null;
                rightEdge = null;
                frontShader = null;
                backShader = null;
                leftEdgeShader = null;
                rightEdgeShader = null;
                return pair;
            }
            finally
            {
                front?.Dispose();
                leftEdge?.Dispose();
                rightEdge?.Dispose();
                frontShader?.Dispose();
                backShader?.Dispose();
                leftEdgeShader?.Dispose();
                rightEdgeShader?.Dispose();
            }
        }

        private static (SKImage Left, SKImage Right) CreateEdgeExtensions(SKSurface frontSurface, int side)
        {
            const int depth = (int)CoverFlightMotion.CardThickness;
            using var pixmap = frontSurface.PeekPixels()
                ?? throw new InvalidOperationException("Could not peek cover transition pixels.");
            var pixelSpan = pixmap.GetPixelSpan<uint>();
            var stride = pixmap.RowBytes / sizeof(uint);
            var pixelCount = depth * side;
            var leftPixels = ArrayPool<uint>.Shared.Rent(pixelCount);
            var rightPixels = ArrayPool<uint>.Shared.Rent(pixelCount);
            try
            {
                var leftSpan = leftPixels.AsSpan(0, pixelCount);
                var rightSpan = rightPixels.AsSpan(0, pixelCount);
                for (var y = 0; y < side; y++)
                {
                    var row = pixelSpan.Slice(y * stride, side);
                    leftSpan.Slice(y * depth, depth).Fill(ResolveEdgePixel(row, 0, 1));
                    rightSpan.Slice(y * depth, depth).Fill(ResolveEdgePixel(row, side - 1, -1));
                }

                var edgeInfo = new SKImageInfo(depth, side, SKColorType.Bgra8888, SKAlphaType.Premul);
                var left = SKImage.FromPixelCopy(edgeInfo, MemoryMarshal.AsBytes(leftSpan))
                    ?? throw new InvalidOperationException("Could not snapshot the left cover edge extension.");
                try
                {
                    var right = SKImage.FromPixelCopy(edgeInfo, MemoryMarshal.AsBytes(rightSpan))
                        ?? throw new InvalidOperationException("Could not snapshot the right cover edge extension.");
                    return (left, right);
                }
                catch
                {
                    left.Dispose();
                    throw;
                }
            }
            finally
            {
                ArrayPool<uint>.Shared.Return(leftPixels);
                ArrayPool<uint>.Shared.Return(rightPixels);
            }
        }

        private static uint ResolveEdgePixel(ReadOnlySpan<uint> row, int edgeX, int step)
        {
            // Pull the visible cover color inward only when the outer artwork pixel
            // is transparent; otherwise the physical edge stays tied to that border.
            for (var distance = 0; distance < row.Length; distance++)
            {
                var pixel = row[Math.Clamp(edgeX + step * distance, 0, row.Length - 1)];
                var alpha = (byte)(pixel >> 24);
                if (alpha == 0) continue;
                if (alpha == 255) return pixel;

                // Source pixels are BGRA8888 premultiplied, so RGB already equals channel * (alpha / 255).
                var fallbackContribution = 72d * (255 - alpha) / 255d;
                var blue = (byte)Math.Clamp((int)Math.Round((byte)pixel + fallbackContribution), 0, 255);
                var green = (byte)Math.Clamp((int)Math.Round((byte)(pixel >> 8) + fallbackContribution), 0, 255);
                var red = (byte)Math.Clamp((int)Math.Round((byte)(pixel >> 16) + fallbackContribution), 0, 255);
                return 0xFF000000u | ((uint)red << 16) | ((uint)green << 8) | blue;
            }

            // An entirely transparent row still needs a visible, neutral card core (RGB 72, 76, 88).
            return 0xFF000000u | (72u << 16) | (76u << 8) | 88u;
        }

        internal ICustomDrawOperation CreateOperation(Pose pose)
        {
            AddReference();
            try
            {
                return new CoverFlightOperation(new Rect(0, 0,
                    CoverFlightMotion.LayerSide, CoverFlightMotion.LayerSide), this, pose);
            }
            catch
            {
                Release();
                throw;
            }
        }

        private void AddReference()
        {
            while (true)
            {
                var references = Volatile.Read(ref _references);
                if (references <= 0) throw new ObjectDisposedException(nameof(ArtworkPair));
                if (Interlocked.CompareExchange(ref _references, references + 1, references) == references)
                    return;
            }
        }

        private void Release()
        {
            if (Interlocked.Decrement(ref _references) != 0) return;
            _frontShader.Dispose();
            _backShader.Dispose();
            _leftEdgeShader.Dispose();
            _rightEdgeShader.Dispose();
            _front.Dispose();
            _leftEdge.Dispose();
            _rightEdge.Dispose();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ownerDisposed, 1) == 0) Release();
        }

        internal static void RenderSample(SKCanvas canvas, ArtworkPair artwork, Pose pose) =>
            CoverFlightOperation.RenderToCanvas(canvas, artwork, pose, 255);

        private sealed class CoverFlightOperation(Rect bounds, ArtworkPair artwork, Pose pose) : ICustomDrawOperation
        {
            private const int Subdivisions = 10;
            private const int SideRows = 64;
            private const int SideDepthSteps = 4;
            private const int CornerSteps = 16;
            private static readonly SKPoint[] TextureCoordinates = CreateTextureCoordinates();
            private static readonly SKPoint[] SideTextureCoordinates = CreateSideTextureCoordinates();
            private static readonly ushort[] TriangleIndices = CreateTriangleIndices();
            private static readonly ushort[] SideTriangleIndices = CreateSideTriangleIndices();
            private static readonly (double Cos, double Sin)[] TopRightArc = CreateArcTable(-Math.PI / 2, 0);
            private static readonly (double Cos, double Sin)[] BottomRightArc = CreateArcTable(0, Math.PI / 2);
            private static readonly (double Cos, double Sin)[] BottomLeftArc = CreateArcTable(Math.PI / 2, Math.PI);
            private static readonly (double Cos, double Sin)[] TopLeftArc = CreateArcTable(Math.PI, Math.PI * 1.5);
            private static readonly (double Cos, double Sin)[] TopLeftReverseArc = CreateArcTable(-Math.PI / 2, -Math.PI);
            private static readonly (double Cos, double Sin)[] BottomLeftReverseArc = CreateArcTable(Math.PI, Math.PI / 2);

            [ThreadStatic] private static SKPoint[]? s_facePositions;
            [ThreadStatic] private static SKPoint[]? s_sidePositions;
            [ThreadStatic] private static (double X, double Y)[]? s_sideContour;

            private static (double Cos, double Sin)[] CreateArcTable(double start, double end)
            {
                var table = new (double, double)[CornerSteps];
                for (var i = 0; i < CornerSteps; i++)
                {
                    var theta = start + (end - start) * (i + 1) / CornerSteps;
                    table[i] = (Math.Cos(theta), Math.Sin(theta));
                }
                return table;
            }

            private static SKPoint[] CreateSideTextureCoordinates()
            {
                var rows = SideRows + 1;
                var columns = SideDepthSteps + 1;
                var coordinates = new SKPoint[rows * columns];
                var side = (float)CoverFlightMotion.ArtworkSide;
                var depth = (float)CoverFlightMotion.CardThickness;
                for (var row = 0; row < rows; row++)
                for (var column = 0; column < columns; column++)
                {
                    var across = (float)column / SideDepthSteps;
                    coordinates[row * columns + column] = new SKPoint(
                        across * (depth - 1),
                        row * (side - 1f) / SideRows);
                }
                return coordinates;
            }

            private bool _disposed;
            public Rect Bounds { get; } = bounds;
            public bool HitTest(Point point) => false;
            public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                artwork.Release();
            }

            public void Render(ImmediateDrawingContext context)
            {
                if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
                    return;
                using var lease = feature.Lease();
                var opacity = (byte)Math.Round(Math.Clamp(lease.CurrentOpacity, 0, 1) * 255);
                if (opacity == 0) return;
                RenderToCanvas(lease.SkCanvas, artwork, pose, opacity);
            }

            internal static void RenderToCanvas(SKCanvas canvas, ArtworkPair artwork, Pose pose, byte opacity)
            {
                using var save = new SKAutoCanvasRestore(canvas);
                var side = (float)CoverFlightMotion.ArtworkSide;
                var half = side / 2;
                // Keep a consistent, visible physical depth in display space while
                // the cover itself interpolates between the dock and FullPlay sizes.
                var thickness = (float)(
                    CoverFlightMotion.CardThickness * CoverFlightMotion.ArtworkSide / Math.Max(1, pose.Side));
                var angle = pose.Angle;
                var sine = Math.Sin(angle);
                var cosine = Math.Cos(angle);

                DrawArtworkFace(canvas, artwork, pose, angle, cosine, half, thickness, opacity);
                DrawVisibleEdge(canvas, artwork, pose, angle, sine, half, thickness, opacity);
            }

            private static void DrawVisibleEdge(
                SKCanvas canvas, ArtworkPair artwork, Pose pose, double angle, double sine,
                float half, float thickness, byte opacity)
            {
                var visibility = Math.Clamp((Math.Abs(sine) - .015) / .18, 0, 1);
                visibility = visibility * visibility * (3 - 2 * visibility);
                if (visibility <= 0) return;

                var x = sine > 0 ? -half : half;
                var frontZ = thickness / 2;
                var backZ = -frontZ;
                var focal = (float)(CoverFlightMotion.ArtworkSide * 4.5);
                var radius = (float)Math.Clamp(pose.Radius, 0, half);
                SKPoint Project(float px, float py, float pz)
                {
                    var point = CoverFlightMotion.ProjectPoint(px, py, pz, angle, focal);
                    return new SKPoint(
                        (float)(CoverFlightMotion.LayerCenter + point.X),
                        (float)(CoverFlightMotion.LayerCenter + point.Y));
                }

                using var sidePath = CreateProjectedSidePath(angle, x, frontZ, backZ, half, radius, focal);
                using var edgeSave = new SKAutoCanvasRestore(canvas);
                canvas.ClipPath(sidePath, SKClipOperation.Intersect, true);

                var frontFacing = Math.Cos(angle) >= 0;
                var useRightArtworkEdge = (x > 0) == frontFacing;
                var edgeShader = useRightArtworkEdge ? artwork._rightEdgeShader : artwork._leftEdgeShader;
                var edgeVertices = CreateProjectedSideVertices(
                    x, frontZ, backZ, half, radius, angle, focal);
                using (edgeVertices)
                using (var edgePaint = new SKPaint
                {
                    IsAntialias = true,
                    FilterQuality = SKFilterQuality.Medium,
                    Shader = edgeShader,
                    Color = WithOpacity(SKColors.White, visibility, opacity)
                })
                    canvas.DrawVertices(edgeVertices, SKBlendMode.SrcOver, edgePaint);

                // A grazing key light rolls across the extruded artwork color. The
                // narrow bright band and darker core are clipped to the slab itself.
                var incidence = Math.Clamp(.60 + .40 * Math.Abs(sine), .60, 1);
                var frontPoint = Project(x, -half + radius, frontZ);
                var backPoint = Project(x, -half + radius, backZ);
                var highlight = (byte)Math.Round(38 * incidence * visibility);
                var fillLight = (byte)Math.Round(20 * incidence * visibility);
                var shade = (byte)Math.Round(54 * incidence * visibility);
                using var lightShader = SKShader.CreateLinearGradient(
                    frontPoint,
                    backPoint,
                    [
                        new SKColor(255, 255, 255, highlight),
                        new SKColor(255, 255, 255, fillLight),
                        SKColors.Transparent,
                        new SKColor(0, 0, 0, (byte)(shade * .52)),
                        new SKColor(0, 0, 0, shade),
                        new SKColor(255, 255, 255, (byte)(fillLight * .45)),
                        new SKColor(0, 0, 0, (byte)(shade * .58))
                    ],
                    [0f, .10f, .27f, .52f, .74f, .91f, 1f],
                    SKShaderTileMode.Clamp);
                using var lightPaint = new SKPaint
                {
                    IsAntialias = true,
                    Shader = lightShader,
                    Color = SKColors.White.WithAlpha(opacity)
                };
                canvas.DrawPath(sidePath, lightPaint);
            }

            private static SKVertices CreateProjectedSideVertices(
                float x, float frontZ, float backZ, float half, float radius, double angle, float focal)
            {
                var rows = SideRows + 1;
                var columns = SideDepthSteps + 1;
                var positions = s_sidePositions ??= new SKPoint[rows * columns];

                for (var row = 0; row < rows; row++)
                {
                    var y = -half + 2 * half * row / SideRows;
                    var contourX = GetSideContourX(y, half, radius, x);
                    for (var column = 0; column < columns; column++)
                    {
                        var index = row * columns + column;
                        var across = (float)column / SideDepthSteps;
                        var z = frontZ + (backZ - frontZ) * across;
                        var point = CoverFlightMotion.ProjectPoint(contourX, y, z, angle, focal);
                        positions[index] = new SKPoint(
                            (float)(CoverFlightMotion.LayerCenter + point.X),
                            (float)(CoverFlightMotion.LayerCenter + point.Y));
                    }
                }

                return SKVertices.CreateCopy(
                    SKVertexMode.Triangles, positions, SideTextureCoordinates, null, SideTriangleIndices);
            }

            private static float GetSideContourX(float y, float half, float radius, float edgeX)
            {
                if (radius <= 0) return edgeX;

                var absoluteY = Math.Abs(y);
                if (absoluteY <= half - radius) return edgeX;

                var cornerCenterY = Math.Sign(y) * (half - radius);
                var offsetY = y - cornerCenterY;
                var contourMagnitude = half - radius
                    + Math.Sqrt(Math.Max(0, radius * radius - offsetY * offsetY));
                return Math.Sign(edgeX) * (float)contourMagnitude;
            }

            private static ushort[] CreateSideTriangleIndices()
            {
                var indices = new ushort[SideRows * SideDepthSteps * 6];
                var write = 0;
                var columns = SideDepthSteps + 1;
                for (var row = 0; row < SideRows; row++)
                for (var column = 0; column < SideDepthSteps; column++)
                {
                    var topLeft = (ushort)(row * columns + column);
                    var topRight = (ushort)(topLeft + 1);
                    var bottomLeft = (ushort)(topLeft + columns);
                    var bottomRight = (ushort)(bottomLeft + 1);
                    indices[write++] = topLeft;
                    indices[write++] = topRight;
                    indices[write++] = bottomRight;
                    indices[write++] = topLeft;
                    indices[write++] = bottomRight;
                    indices[write++] = bottomLeft;
                }
                return indices;
            }

            private static SKPath CreateProjectedSidePath(
                double angle, float x, float frontZ, float backZ, float half, float radius, float focal)
            {
                var contour = s_sideContour ??= new (double X, double Y)[CornerSteps * 2 + 2];
                var count = 0;

                void AddArc(double centerX, double centerY, (double Cos, double Sin)[] table)
                {
                    for (var i = 0; i < table.Length; i++)
                        contour[count++] = (centerX + radius * table[i].Cos, centerY + radius * table[i].Sin);
                }

                if (x > 0)
                {
                    contour[count++] = (half - radius, -half);
                    AddArc(half - radius, -half + radius, TopRightArc);
                    contour[count++] = (half, half - radius);
                    AddArc(half - radius, half - radius, BottomRightArc);
                }
                else
                {
                    contour[count++] = (-half + radius, -half);
                    AddArc(-half + radius, -half + radius, TopLeftReverseArc);
                    contour[count++] = (-half, half - radius);
                    AddArc(-half + radius, half - radius, BottomLeftReverseArc);
                }

                SKPoint Project((double X, double Y) point, float z)
                {
                    var projected = CoverFlightMotion.ProjectPoint(point.X, point.Y, z, angle, focal);
                    return new SKPoint(
                        (float)(CoverFlightMotion.LayerCenter + projected.X),
                        (float)(CoverFlightMotion.LayerCenter + projected.Y));
                }

                var path = new SKPath();
                path.MoveTo(Project(contour[0], frontZ));
                for (var i = 1; i < count; i++)
                    path.LineTo(Project(contour[i], frontZ));
                for (var i = count - 1; i >= 0; i--)
                    path.LineTo(Project(contour[i], backZ));
                path.Close();
                return path;
            }

            private static void DrawArtworkFace(
                SKCanvas canvas, ArtworkPair artwork, Pose pose, double angle,
                double cosine, float half, float thickness, byte opacity)
            {
                // Both surfaces are authored from the same image so the jacket remains
                // legible on the back face, as if the same print continued through it.
                var frontFacing = cosine >= 0;
                var z = (frontFacing ? 1 : -1) * thickness / 2;
                var focal = (float)(CoverFlightMotion.ArtworkSide * 4.5);
                var radius = (float)Math.Clamp(pose.Radius, 0, half);
                var facePath = CreateProjectedFacePath(angle, z, focal, half, radius);
                var side = (float)CoverFlightMotion.ArtworkSide;
                var positions = s_facePositions ??= new SKPoint[(Subdivisions + 1) * (Subdivisions + 1)];
                for (var row = 0; row <= Subdivisions; row++)
                for (var column = 0; column <= Subdivisions; column++)
                {
                    var index = row * (Subdivisions + 1) + column;
                    var x = -half + side * column / Subdivisions;
                    var y = -half + side * row / Subdivisions;
                    var point = CoverFlightMotion.ProjectPoint(x, y, z, angle, focal);
                    positions[index] = new SKPoint(
                        (float)(CoverFlightMotion.LayerCenter + point.X),
                        (float)(CoverFlightMotion.LayerCenter + point.Y));
                }

                using var face = SKVertices.CreateCopy(
                    SKVertexMode.Triangles, positions, TextureCoordinates, null, TriangleIndices);
                var shader = frontFacing ? artwork._frontShader : artwork._backShader;
                using var clip = facePath;
                using var faceSave = new SKAutoCanvasRestore(canvas);
                canvas.ClipPath(clip, SKClipOperation.Intersect, true);
                using var imagePaint = new SKPaint
                {
                    IsAntialias = true,
                    FilterQuality = SKFilterQuality.Medium,
                    Shader = shader,
                    Color = SKColors.White.WithAlpha(opacity)
                };
                canvas.DrawVertices(face, SKBlendMode.SrcOver, imagePaint);

            }

            private static SKPoint[] CreateTextureCoordinates()
            {
                var points = new SKPoint[(Subdivisions + 1) * (Subdivisions + 1)];
                var side = (float)CoverFlightMotion.ArtworkSide;
                for (var row = 0; row <= Subdivisions; row++)
                for (var column = 0; column <= Subdivisions; column++)
                {
                    var index = row * (Subdivisions + 1) + column;
                    points[index] = new SKPoint(
                        side * column / Subdivisions,
                        side * row / Subdivisions);
                }
                return points;
            }

            private static ushort[] CreateTriangleIndices()
            {
                var indices = new ushort[Subdivisions * Subdivisions * 6];
                var write = 0;
                for (var row = 0; row < Subdivisions; row++)
                for (var column = 0; column < Subdivisions; column++)
                {
                    var topLeft = (ushort)(row * (Subdivisions + 1) + column);
                    var topRight = (ushort)(topLeft + 1);
                    var bottomLeft = (ushort)(topLeft + Subdivisions + 1);
                    var bottomRight = (ushort)(bottomLeft + 1);
                    indices[write++] = topLeft;
                    indices[write++] = topRight;
                    indices[write++] = bottomRight;
                    indices[write++] = topLeft;
                    indices[write++] = bottomRight;
                    indices[write++] = bottomLeft;
                }
                return indices;
            }

            private static SKPath CreateProjectedFacePath(double angle, double z, float focal, float half, float radius)
            {
                var path = new SKPath();
                SKPoint Project(double x, double y)
                {
                    var point = CoverFlightMotion.ProjectPoint(x, y, z, angle, focal);
                    return new SKPoint(
                        (float)(CoverFlightMotion.LayerCenter + point.X),
                        (float)(CoverFlightMotion.LayerCenter + point.Y));
                }

                void Arc(double centerX, double centerY, (double Cos, double Sin)[] table)
                {
                    for (var i = 0; i < table.Length; i++)
                        path.LineTo(Project(centerX + radius * table[i].Cos, centerY + radius * table[i].Sin));
                }

                path.MoveTo(Project(-half + radius, -half));
                path.LineTo(Project(half - radius, -half));
                Arc(half - radius, -half + radius, TopRightArc);
                path.LineTo(Project(half, half - radius));
                Arc(half - radius, half - radius, BottomRightArc);
                path.LineTo(Project(-half + radius, half));
                Arc(-half + radius, half - radius, BottomLeftArc);
                path.LineTo(Project(-half, -half + radius));
                Arc(-half + radius, -half + radius, TopLeftArc);
                path.Close();
                return path;
            }

            private static SKColor WithOpacity(SKColor color, double opacity, byte ancestorOpacity)
            {
                var alpha = (byte)Math.Round(color.Alpha * Math.Clamp(opacity, 0, 1) * ancestorOpacity / 255d);
                return color.WithAlpha(alpha);
            }
        }
    }
}
