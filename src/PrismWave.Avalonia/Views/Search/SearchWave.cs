using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;

namespace PrismWave.Avalonia.Views.Search;

/// <summary>One small, fixed-size waveform for the entire search, including partial results.</summary>
public sealed class SearchWave : Control
{
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<SearchWave, IBrush?>(nameof(Foreground));
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private Action<TimeSpan>? _activeFrame;
    private int _animationRevision;
    private double _phase;
    internal Action<Action<TimeSpan>>? AnimationFrameSchedulerOverride { get; set; }

    static SearchWave() => AffectsRender<SearchWave>(ForegroundProperty);

    public SearchWave()
    {
        AttachedToVisualTree += (_, _) =>
        {
            MotionPreferences.Changed += MotionChanged;
            InvalidateVisual();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            MotionPreferences.Changed -= MotionChanged;
            _activeFrame = null;
            _phase = 0;
        };
    }

    private void MotionChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) Reset();
        else Dispatcher.UIThread.Post(Reset);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) Reset();
    }

    private void Reset()
    {
        _activeFrame = null;
        _phase = 0;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var brush = Foreground;
        if (brush is null || !IsEffectivelyVisible) return;
        var unit = Bounds.Width / 23;
        for (var i = 0; i < 5; i++)
        {
            var crest = 0.5 + 0.5 * Math.Cos(_phase - (i - 2) * 1.2);
            var height = Bounds.Height * (0.24 + 0.68 * crest);
            context.DrawRectangle(brush, null,
                new Rect(i * 5 * unit, (Bounds.Height - height) / 2, 3 * unit, height), 1.5, 1.5);
        }

        if (_activeFrame is null && MotionPreferences.AnimationsEnabled && TopLevel.GetTopLevel(this) is { } top)
            StartAnimation(top);
    }

    private void StartAnimation(TopLevel top)
    {
        // Reuse one callback per run. A previous search may still have a frame in flight.
        TimeSpan? start = null;
        Action<Action<TimeSpan>> schedule = AnimationFrameSchedulerOverride ?? top.RequestAnimationFrame;
        var revision = ++_animationRevision;
        void NextFrame(TimeSpan timestamp)
        {
            if (_activeFrame is not { } tick || revision != _animationRevision) return;
            if (!IsEffectivelyVisible || !MotionPreferences.AnimationsEnabled)
            {
                Reset();
                return;
            }
            start ??= timestamp;
            _phase = (timestamp - start.Value).TotalMilliseconds % 1100 / 1100 * Math.Tau;
            InvalidateVisual();
            schedule(tick);
        }
        _activeFrame = NextFrame;
        schedule(_activeFrame);
    }
}
