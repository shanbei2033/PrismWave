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
        private readonly SKImage _back;
        private readonly SKShader _frontShader;
        private readonly SKShader _backShader;
        private readonly SKImage _leftEdge;
        private readonly SKImage _rightEdge;
        private readonly SKShader _leftEdgeShader;
        private readonly SKShader _rightEdgeShader;

        private ArtworkPair(
            SKImage front,
            SKImage back,
            SKShader frontShader,
            SKShader backShader,
            SKImage leftEdge,
            SKImage rightEdge,
            SKShader leftEdgeShader,
            SKShader rightEdgeShader)
        {
            _front = front;
            _back = back;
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
            var bytes = new byte[info.BytesSize];
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try { source.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), bytes.Length, info.RowBytes); }
            finally { handle.Free(); }

            using var original = SKImage.FromPixelCopy(info, bytes)
                ?? throw new InvalidOperationException("Could not copy cover pixels for the transition.");
            SKImage? front = null;
            SKImage? back = null;
            SKImage? leftEdge = null;
            SKImage? rightEdge = null;
            SKShader? frontShader = null;
            SKShader? backShader = null;
            SKShader? leftEdgeShader = null;
            SKShader? rightEdgeShader = null;
            try
            {
                using var frontSurface = SKSurface.Create(new SKImageInfo(
                    (int)CoverFlightMotion.ArtworkSide, (int)CoverFlightMotion.ArtworkSide,
                    SKColorType.Bgra8888, SKAlphaType.Premul))
                    ?? throw new InvalidOperationException("Could not create the cover transition surface.");
                var sourceSide = Math.Min(size.Width, size.Height);
                var sourceRect = new SKRect(
                    (size.Width - sourceSide) / 2f,
                    (size.Height - sourceSide) / 2f,
                    (size.Width + sourceSide) / 2f,
                    (size.Height + sourceSide) / 2f);
                var face = new SKRect(0, 0, (float)CoverFlightMotion.ArtworkSide, (float)CoverFlightMotion.ArtworkSide);
                using var imagePaint = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = true };
                frontSurface.Canvas.Clear(SKColors.Transparent);
                frontSurface.Canvas.DrawImage(original, sourceRect, face, imagePaint);
                front = frontSurface.Snapshot()
                    ?? throw new InvalidOperationException("Could not snapshot the cover front.");

                using var backSurface = SKSurface.Create(new SKImageInfo(
                    (int)CoverFlightMotion.ArtworkSide, (int)CoverFlightMotion.ArtworkSide,
                    SKColorType.Bgra8888, SKAlphaType.Premul))
                    ?? throw new InvalidOperationException("Could not create the cover back surface.");
                backSurface.Canvas.Clear(SKColors.Transparent);
                backSurface.Canvas.Translate((float)CoverFlightMotion.ArtworkSide, 0);
                backSurface.Canvas.Scale(-1, 1);
                backSurface.Canvas.DrawImage(front, face, face, imagePaint);
                back = backSurface.Snapshot()
                    ?? throw new InvalidOperationException("Could not snapshot the cover back.");
                leftEdge = CreateEdgeExtension(front, rightEdge: false);
                rightEdge = CreateEdgeExtension(front, rightEdge: true);
                frontShader = SKShader.CreateImage(front, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp)
                    ?? throw new InvalidOperationException("Could not create the cover front shader.");
                backShader = SKShader.CreateImage(back, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp)
                    ?? throw new InvalidOperationException("Could not create the cover back shader.");
                leftEdgeShader = SKShader.CreateImage(leftEdge, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp)
                    ?? throw new InvalidOperationException("Could not create the left cover edge shader.");
                rightEdgeShader = SKShader.CreateImage(rightEdge, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp)
                    ?? throw new InvalidOperationException("Could not create the right cover edge shader.");
                var pair = new ArtworkPair(
                    front, back, frontShader, backShader,
                    leftEdge, rightEdge, leftEdgeShader, rightEdgeShader);
                front = null;
                back = null;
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
                back?.Dispose();
                leftEdge?.Dispose();
                rightEdge?.Dispose();
                frontShader?.Dispose();
                backShader?.Dispose();
                leftEdgeShader?.Dispose();
                rightEdgeShader?.Dispose();
            }
        }

        private static SKImage CreateEdgeExtension(SKImage artwork, bool rightEdge)
        {
            const int depth = (int)CoverFlightMotion.CardThickness;
            var side = (int)CoverFlightMotion.ArtworkSide;
            using var source = SKBitmap.FromImage(artwork);
            using var extension = new SKBitmap(new SKImageInfo(
                depth, side, SKColorType.Bgra8888, SKAlphaType.Premul));
            var edgeX = rightEdge ? source.Width - 1 : 0;
            var step = rightEdge ? -1 : 1;

            for (var y = 0; y < side; y++)
            {
                var color = ResolveEdgeColor(source, edgeX, step, y);
                for (var across = 0; across < depth; across++)
                    extension.SetPixel(across, y, color);
            }

            return SKImage.FromBitmap(extension)
                ?? throw new InvalidOperationException("Could not snapshot a cover edge extension.");
        }

        private static SKColor ResolveEdgeColor(SKBitmap source, int edgeX, int step, int y)
        {
            // Pull the visible cover color inward only when the outer artwork pixel
            // is transparent; otherwise the physical edge stays tied to that border.
            for (var distance = 0; distance < source.Width; distance++)
            {
                var color = source.GetPixel(Math.Clamp(edgeX + step * distance, 0, source.Width - 1), y);
                if (color.Alpha == 0) continue;
                if (color.Alpha == 255) return color;

                const byte fallback = 72;
                var alpha = color.Alpha / 255d;
                return new SKColor(
                    (byte)Math.Round(color.Red * alpha + fallback * (1 - alpha)),
                    (byte)Math.Round(color.Green * alpha + fallback * (1 - alpha)),
                    (byte)Math.Round(color.Blue * alpha + fallback * (1 - alpha)));
            }

            // An entirely transparent row still needs a visible, neutral card core.
            return new SKColor(72, 76, 88);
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
            _back.Dispose();
            _leftEdge.Dispose();
            _rightEdge.Dispose();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ownerDisposed, 1) == 0) Release();
        }

        private sealed class CoverFlightOperation(Rect bounds, ArtworkPair artwork, Pose pose) : ICustomDrawOperation
        {
            private const int Subdivisions = 10;
            private const int SideRows = 64;
            private const int SideDepthSteps = 4;
            private static readonly SKPoint[] TextureCoordinates = CreateTextureCoordinates();
            private static readonly ushort[] TriangleIndices = CreateTriangleIndices();
            private static readonly ushort[] SideTriangleIndices = CreateSideTriangleIndices();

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
                var canvas = lease.SkCanvas;
                var opacity = (byte)Math.Round(Math.Clamp(lease.CurrentOpacity, 0, 1) * 255);
                if (opacity == 0) return;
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
                var positions = new SKPoint[rows * columns];
                var textureCoordinates = new SKPoint[positions.Length];
                var indices = SideTriangleIndices;
                var side = (float)CoverFlightMotion.ArtworkSide;
                var depth = (float)CoverFlightMotion.CardThickness;

                for (var row = 0; row < rows; row++)
                for (var column = 0; column < columns; column++)
                {
                    var index = row * columns + column;
                    var y = -half + 2 * half * row / SideRows;
                    var contourX = GetSideContourX(y, half, radius, x);
                    var across = (float)column / SideDepthSteps;
                    var z = frontZ + (backZ - frontZ) * across;
                    var point = CoverFlightMotion.ProjectPoint(contourX, y, z, angle, focal);
                    positions[index] = new SKPoint(
                        (float)(CoverFlightMotion.LayerCenter + point.X),
                        (float)(CoverFlightMotion.LayerCenter + point.Y));
                    textureCoordinates[index] = new SKPoint(
                        across * (depth - 1),
                        row * (side - 1f) / SideRows);
                }

                return SKVertices.CreateCopy(
                    SKVertexMode.Triangles, positions, textureCoordinates, null, indices);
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
                const int cornerSteps = 16;
                var contour = new List<(double X, double Y)>(cornerSteps * 2 + 4);

                void AddArc(double centerX, double centerY, double start, double end)
                {
                    for (var i = 1; i <= cornerSteps; i++)
                    {
                        var theta = start + (end - start) * i / cornerSteps;
                        contour.Add((centerX + radius * Math.Cos(theta), centerY + radius * Math.Sin(theta)));
                    }
                }

                if (x > 0)
                {
                    contour.Add((half - radius, -half));
                    AddArc(half - radius, -half + radius, -Math.PI / 2, 0);
                    contour.Add((half, half - radius));
                    AddArc(half - radius, half - radius, 0, Math.PI / 2);
                }
                else
                {
                    contour.Add((-half + radius, -half));
                    AddArc(-half + radius, -half + radius, -Math.PI / 2, -Math.PI);
                    contour.Add((-half, half - radius));
                    AddArc(-half + radius, half - radius, Math.PI, Math.PI / 2);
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
                for (var i = 1; i < contour.Count; i++)
                    path.LineTo(Project(contour[i], frontZ));
                for (var i = contour.Count - 1; i >= 0; i--)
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
                var positions = new SKPoint[(Subdivisions + 1) * (Subdivisions + 1)];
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
                var steps = 16;
                SKPoint Project(double x, double y)
                {
                    var point = CoverFlightMotion.ProjectPoint(x, y, z, angle, focal);
                    return new SKPoint(
                        (float)(CoverFlightMotion.LayerCenter + point.X),
                        (float)(CoverFlightMotion.LayerCenter + point.Y));
                }

                void Arc(double centerX, double centerY, double start, double end)
                {
                    for (var i = 1; i <= steps; i++)
                    {
                        var angle = start + (end - start) * i / steps;
                        path.LineTo(Project(centerX + radius * Math.Cos(angle), centerY + radius * Math.Sin(angle)));
                    }
                }

                path.MoveTo(Project(-half + radius, -half));
                path.LineTo(Project(half - radius, -half));
                Arc(half - radius, -half + radius, -Math.PI / 2, 0);
                path.LineTo(Project(half, half - radius));
                Arc(half - radius, half - radius, 0, Math.PI / 2);
                path.LineTo(Project(-half + radius, half));
                Arc(-half + radius, half - radius, Math.PI / 2, Math.PI);
                path.LineTo(Project(-half, -half + radius));
                Arc(-half + radius, -half + radius, Math.PI, Math.PI * 1.5);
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
