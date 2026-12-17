using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>One retained, non-interactive artwork above the player and the immersive page.</summary>
public sealed class SharedCoverLayer : Control, IRevealParticipant
{
    private readonly record struct Pose(Point Center, double Side, double Radius, double Progress);

    private readonly MatrixTransform _transform = new();
    private Border? _small, _large;
    private StableCoverImage? _thumbnail, _art;
    private Bitmap? _bitmap;
    private FormattedText? _note;
    private double _sourceOpacity;
    private Vector _blurVector;
    private double _shutter;
    private double _clipRadius;
    private int _lift;
    private static readonly IBrush[] Shadows = Enumerable.Range(0, 9)
        .Select(i => (IBrush)new SolidColorBrush(Color.FromArgb((byte)(i * 5), 0, 0, 0))).ToArray();
    private Pose? Current { get; set; }
    internal bool Active => _small != null;

    public SharedCoverLayer()
    {
        RenderTransform = _transform;
        DetachedFromVisualTree += (_, _) => Finish();
    }

    internal void Begin(Border small, StableCoverImage thumbnail, Border large, StableCoverImage art, double sourceOpacity)
    {
        if (ReferenceEquals(_large, large)) return; // Keep the last painted pose on reversal.
        Finish();
        _small = small;
        _large = large;
        _thumbnail = thumbnail;
        _art = art;
        _sourceOpacity = sourceOpacity;
    }

    private double _turnFrom, _turn;

    double IRevealParticipant.DurationMilliseconds(bool expanding, double distance)
    {
        _turnFrom = Current == null ? (expanding ? 0 : 1) : _turn;
        return Math.Max(65, (expanding ? 600 : 500) * Math.Sqrt(distance));
    }

    // A gentle takeoff, then a slightly longer approach with zero velocity at rest.
    internal static double Ease(double t) => t * t * (3 - 2 * t + .75 * (1 - t) * (1 - t));

    // Integrate cosine speed ramps either side of a steady cruise. Leave the final
    // few percent for the face-on card to settle.
    private static double TurnProgress(double t)
    {
        const double rise = .18, fall = .26, end = .94;
        const double area = end - (rise + fall) / 2;
        static double Ramp(double x, double span) => (x - span / Math.PI * Math.Sin(Math.PI * x / span)) / 2;
        if (t >= end) return 1;
        if (t < rise) return Ramp(t, rise) / area;
        if (t > end - fall) return 1 - Ramp(end - t, fall) / area;
        return (t - rise / 2) / area;
    }

    private Pose? MeasureCover(Border cover, double progress)
    {
        if (Parent is not Visual space || !cover.IsEffectivelyVisible || cover.Bounds.Width <= 0 ||
            cover.TranslatePoint(default, space) is not { } corner ||
            cover.TranslatePoint(new Point(cover.Bounds.Width / 2, cover.Bounds.Height / 2), space) is not { } center)
            return null;
        var side = 2 * (center.X - corner.X);
        if (!(side > 0) || !double.IsFinite(side)) return null;
        return new(center, side, cover.CornerRadius.TopLeft * side / cover.Bounds.Width, progress);
    }

    // A small inward arc lifts the card away from the lower left edge.
    private static Vector Arc(double p) => new Vector(24, -26) * (4 * p * (1 - p));

    double IRevealParticipant.Advance(double t, double from, double to, double seconds)
    {
        var p = from + (to - from) * Ease(t);
        if (_small is null || _large is null) return p;
        var opening = to == 1;
        var target = MeasureCover(opening ? _large : _small, to);
        var start = Current ?? MeasureCover(opening ? _small : _large, 1 - to);
        if (target is not { } dest || start is not { } last)
        {
            // The first layout may not have run yet. A truly hidden dock has no landing site.
            if (Current != null) Finish();
            return p;
        }

        // Travel the remaining fraction towards the live target. Re-layout, pause scaling,
        // monitor changes and reversals never restart from a hard-coded rectangle.
        var remaining = to - last.Progress;
        var k = Math.Abs(remaining) < 1e-8 ? 1 : Math.Clamp((p - last.Progress) / remaining, 0, 1);
        var origin = last.Center - Arc(last.Progress);
        var center = origin + (dest.Center - origin) * k + Arc(p);
        var side = last.Side + (dest.Side - last.Side) * k;
        var radius = last.Radius + (dest.Radius - last.Radius) * k;
        var velocity = (to - from) * t * (1 - t) * (7.5 - 3 * t) / seconds;
        Vector direction = dest.Center - origin;
        // Turn around the vertical axis. The back carries the same artwork, facing out:
        // reverse its local X axis after crossing edge-on so lettering is never mirrored.
        _turn = _turnFrom + (to - _turnFrom) * TurnProgress(t);
        var angle = _turn * Math.Tau;
        var (sine, cosine) = Math.SinCos(angle);
        // A fixed DIP sliver pinched large covers down to a single flashing line.
        // Give the edge a rounded profile and ease perspective through zero on both
        // passes instead of swapping the near and far corners in one frame.
        var edge = .055 * sine;
        var projectedWidth = Math.Sqrt(cosine * cosine + edge * edge);
        var depth = sine * cosine / (3.2 * Width);
        var perspective = new Matrix(projectedWidth, 0, depth, 0, 1, 0, 0, 0, 1);
        // Keep the recorded drawing across frames. Only the compositor transform needs
        // full precision; quantize the clip to less than half a DIP at display size.
        var clipRadius = Math.Round(radius * Width / side);
        var lift = (int)Math.Round(32 * p * (1 - p));
        // Short exposure along the actual path, with a soft onset and no lingering tail.
        // Quantize only the shutter, not the pose, so settled samples can be reused.
        var speed = Math.Clamp((Math.Abs(velocity) - .45) / 2.05, 0, 1);
        var shutter = Math.Round(16 * speed * speed * (3 - 2 * speed)) / 16;
        var length = direction.Length;
        var travel = Math.Round(4 * shutter * Math.Min(4, 1.35 * Width / side)) / 4;
        var sample = length > 0 ? direction * (travel / length) : default;
        sample = new Vector(Math.Round(sample.X, 2), Math.Round(sample.Y, 2));
        var redraw = Current == null || _clipRadius != clipRadius || _lift != lift || _blurVector != sample || _shutter != shutter;
        _shutter = shutter;
        _clipRadius = clipRadius;
        _lift = lift;
        _blurVector = sample;
        Current = new(center, side, radius, p);
        _transform.Matrix = Matrix.CreateTranslation(-Width / 2, -Height / 2)
            * perspective * Matrix.CreateScale(side / Width, side / Height)
            * Matrix.CreateTranslation(center.X, center.Y);

        var thumb = _thumbnail!.Artwork;
        var full = _art!.Artwork;
        var next = p < .04 ? thumb ?? full : full ?? thumb;
        redraw |= next == null || !ReferenceEquals(_bitmap, next);
        _bitmap = next;
        if (_bitmap == null && _note == null)
            _note = new FormattedText("\uE8D6", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe Fluent Icons,Segoe MDL2 Assets"), 88, new SolidColorBrush(Color.Parse("#A3A3B1")));
        if (_small.Opacity != 0) _small.Opacity = 0;
        if (_large.Opacity != 0) _large.Opacity = 0;
        _large.IsHitTestVisible = false;
        Opacity = _sourceOpacity + (1 - _sourceOpacity) * Math.Min(1, p * 5);
        if (redraw) InvalidateVisual();
        return p;
    }

    public override void Render(DrawingContext context)
    {
        if (Current is not { } pose || _small == null) return;
        var square = new Rect(0, 0, Width, Height);
        var outline = new RoundedRect(square, _clipRadius);
        // A soft contact edge avoids an animated perspective-transformed blur mask.
        if (_lift > 0)
        {
            context.DrawRectangle(Shadows[_lift], null, new Rect(-2, 4, Width + 4, Height + 4), _clipRadius + 2, _clipRadius + 2);
            context.DrawRectangle(Shadows[_lift / 2], null, new Rect(-5, 5, Width + 10, Height + 10), _clipRadius + 5, _clipRadius + 5);
        }
        context.DrawRectangle(_small.Background, null, outline);
        using var clip = context.PushClip(outline);
        if (_bitmap is not { } image)
        {
            if (_note == null) return;
            var scale = (23 + (88 - 23) * pose.Progress) * Width / (88 * pose.Side);
            using var transform = context.PushTransform(Matrix.CreateScale(scale, scale) *
                Matrix.CreateTranslation((Width - _note.Width * scale) / 2, (Height - _note.Height * scale) / 2));
            context.DrawText(_note, default);
            return;
        }
        var size = image.Size;
        var edge = Math.Min(size.Width, size.Height);
        var source = new Rect((size.Width - edge) / 2, (size.Height - edge) / 2, edge, edge);
        context.DrawImage(image, source, square);
        if (_blurVector == default) return;
        // One faint sample only during fast travel, independent of playback cadence.
        using var opacity = context.PushOpacity(.20 * _shutter);
        using var sample = context.PushTransform(Matrix.CreateTranslation(-_blurVector.X, -_blurVector.Y));
        context.DrawImage(image, source, square);
    }

    public void Finish()
    {
        if (_small == null) return;
        if (_thumbnail!.SourcePath == _art!.SourcePath)
        {
            _thumbnail.AdoptPreview(_bitmap);
            _art.AdoptPreview(_bitmap);
        }
        _small.Opacity = _large!.Opacity = 1;
        _large.IsHitTestVisible = true;
        _small = _large = null;
        _thumbnail = _art = null;
        _bitmap = null;
        Current = null;
        InvalidateVisual();
    }
}
