using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Controls.Media;

namespace PrismWave.Avalonia.Controls.Playback;

/// <summary>A single rendering surface makes loading and transport glyphs mutually exclusive.</summary>
public sealed class PlaybackButtonIcon : Control
{
    public static readonly StyledProperty<bool> IsLoadingProperty =
        AvaloniaProperty.Register<PlaybackButtonIcon, bool>(nameof(IsLoading));
    public static readonly StyledProperty<bool> IsPlayingProperty =
        AvaloniaProperty.Register<PlaybackButtonIcon, bool>(nameof(IsPlaying));
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<PlaybackButtonIcon, IBrush?>(nameof(Foreground), new SolidColorBrush(Color.Parse("#202027")));

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private double _angle;
    private bool _attached;
    private readonly List<Visual> _visibilityAncestors = [];

    public bool IsLoading { get => GetValue(IsLoadingProperty); set => SetValue(IsLoadingProperty, value); }
    public bool IsPlaying { get => GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    internal bool IsAnimationRunning => _timer.IsEnabled;
    private bool? _animationsEnabledOverride;
    internal bool? AnimationsEnabledOverride
    {
        get => _animationsEnabledOverride;
        set { _animationsEnabledOverride = value; UpdateAnimation(); }
    }
    internal double SpinnerAngle => _angle;

    static PlaybackButtonIcon() => AffectsRender<PlaybackButtonIcon>(IsLoadingProperty, IsPlayingProperty, ForegroundProperty);

    public PlaybackButtonIcon()
    {
        Width = Height = 22;
        IsHitTestVisible = false;
        _timer.Tick += (_, _) =>
        {
            if (!ShouldAnimate) { UpdateAnimation(); return; }
            _angle = _clock.Elapsed.TotalMilliseconds % 900 / 900 * 360;
            InvalidateVisual();
        };
        AttachedToVisualTree += (_, _) =>
        {
            _attached = true;
            MotionPreferences.Changed += MotionPreferences_Changed;
            foreach (var ancestor in this.GetVisualAncestors())
            {
                _visibilityAncestors.Add(ancestor);
                ancestor.PropertyChanged += AncestorPropertyChanged;
            }
            UpdateAnimation();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _attached = false;
            MotionPreferences.Changed -= MotionPreferences_Changed;
            foreach (var ancestor in _visibilityAncestors) ancestor.PropertyChanged -= AncestorPropertyChanged;
            _visibilityAncestors.Clear();
            UpdateAnimation();
        };
    }

    private bool ShouldAnimate => _attached && IsEffectivelyVisible && IsLoading && (AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsLoadingProperty || change.Property == IsVisibleProperty)
            UpdateAnimation();
    }

    private void AncestorPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsVisibleProperty) Dispatcher.UIThread.Post(UpdateAnimation);
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) UpdateAnimation();
        else Dispatcher.UIThread.Post(UpdateAnimation);
    }

    private void UpdateAnimation()
    {
        if (ShouldAnimate)
        {
            if (_timer.IsEnabled) return;
            _angle = 0;
            _clock.Restart();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            _clock.Reset();
            _angle = 0;
        }
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var brush = Foreground;
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (brush is null || size <= 0) return;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        if (IsLoading)
        {
            var thickness = Math.Max(1.8, size * .095);
            var radius = (size - thickness) / 2 - 1;
            using (context.PushOpacity(.18))
                context.DrawEllipse(null, new Pen(brush, thickness), center, radius, radius);
            var arc = new StreamGeometry();
            using (var path = arc.Open())
            {
                var start = (_angle - 90) * Math.PI / 180;
                var end = start + Math.PI * 1.45;
                path.BeginFigure(new Point(center.X + Math.Cos(start) * radius, center.Y + Math.Sin(start) * radius), false);
                path.ArcTo(new Point(center.X + Math.Cos(end) * radius, center.Y + Math.Sin(end) * radius),
                    new Size(radius, radius), 0, true, SweepDirection.Clockwise);
                path.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(brush, thickness, lineCap: PenLineCap.Round), arc);
            return;
        }
        if (IsPlaying)
        {
            var width = size * .19;
            var height = size * .64;
            context.DrawRectangle(brush, null, new Rect(center.X - size * .27, center.Y - height / 2, width, height), .65, .65);
            context.DrawRectangle(brush, null, new Rect(center.X + size * .08, center.Y - height / 2, width, height), .65, .65);
            return;
        }
        var triangle = new StreamGeometry();
        using (var path = triangle.Open())
        {
            path.BeginFigure(new Point(center.X - size * .20, center.Y - size * .34), true);
            path.LineTo(new Point(center.X + size * .34, center.Y));
            path.LineTo(new Point(center.X - size * .20, center.Y + size * .34));
            path.EndFigure(true);
        }
        context.DrawGeometry(brush, null, triangle);
    }
}