using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace PrismWave.Avalonia.Controls.Media;

// A participant is painted outside the fading subtree, but shares the same frame and lifetime.
internal interface IRevealParticipant
{
    double DurationMilliseconds(bool expanding, double distance);
    double Advance(double progress, double from, double to, double seconds);
    void Finish();
}

/// <summary>A reversible reveal driven by animation frames, retaining its last frame on interruption.</summary>
public sealed class AnimatedReveal : Decorator
{
    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<AnimatedReveal, bool>(nameof(IsExpanded));
    public static readonly StyledProperty<bool> KeepVisibleWhenCollapsedProperty =
        AvaloniaProperty.Register<AnimatedReveal, bool>(nameof(KeepVisibleWhenCollapsed));
    public static readonly StyledProperty<double> ClosedOffsetXProperty =
        AvaloniaProperty.Register<AnimatedReveal, double>(nameof(ClosedOffsetX));
    public static readonly StyledProperty<double> ClosedOffsetYProperty =
        AvaloniaProperty.Register<AnimatedReveal, double>(nameof(ClosedOffsetY), 12);
    public static readonly StyledProperty<TimeSpan> ExitDurationProperty =
        AvaloniaProperty.Register<AnimatedReveal, TimeSpan>(nameof(ExitDuration), TimeSpan.FromMilliseconds(220));
    private readonly TranslateTransform _offset = new(0, 12);
    private ScaleTransform? _scale;
    public double ClosedScale
    {
        get;
        set
        {
            field = value;
            if (_scale is null)
            {
                _scale = new ScaleTransform();
                RenderTransform = new TransformGroup { Children = { _scale, _offset } };
            }
            UpdateScale();
        }
    } = 1;

    private void UpdateScale()
    {
        if (_scale is not null) _scale.ScaleX = _scale.ScaleY = ClosedScale + (1 - ClosedScale) * (CohesiveDockMotion ? _visualProgress : Opacity);
    }

    private TaskCompletionSource? _completion;
    private TimeSpan? _lastFrame;
    private double _elapsedMilliseconds;
    private double _durationMilliseconds;
    private int _motionRevision;
    private bool _expanding;
    private bool _transitionActive;
    private double _visualProgress;
    private double _fromProgress, _toProgress;
    private double _fromOpacity, _fromX, _fromY;
    private double _toOpacity, _toX, _toY;
    private bool? _animationsEnabledOverride;
    internal bool? AnimationsEnabledOverride
    {
        get => _animationsEnabledOverride;
        set
        {
            _animationsEnabledOverride = value;
            if (!(value ?? MotionPreferences.AnimationsEnabled)) Settle();
        }
    }
    internal IRevealParticipant? Participant { get; set; }
    internal event Action<bool, bool>? TransitionStateChanged;
    internal event Action<double>? VisualProgressChanged;
    internal Task TransitionTask { get; private set; } = Task.CompletedTask;
    internal Action<Action<TimeSpan>>? AnimationFrameSchedulerOverride { get; set; }
    public bool CohesiveDockMotion { get; set; }
    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public bool KeepVisibleWhenCollapsed { get => GetValue(KeepVisibleWhenCollapsedProperty); set => SetValue(KeepVisibleWhenCollapsedProperty, value); }
    public double ClosedOffsetX { get => GetValue(ClosedOffsetXProperty); set => SetValue(ClosedOffsetXProperty, value); }
    public double ClosedOffsetY { get => GetValue(ClosedOffsetYProperty); set => SetValue(ClosedOffsetYProperty, value); }
    public TimeSpan EnterDuration { get; set; } = TimeSpan.FromMilliseconds(220);
    public TimeSpan ExitDuration { get => GetValue(ExitDurationProperty); set => SetValue(ExitDurationProperty, value); }

    public AnimatedReveal()
    {
        Opacity = 0;
        IsVisible = false;
        IsHitTestVisible = false;
        RenderTransform = _offset;
        AttachedToVisualTree += (_, _) => MotionPreferences.Changed += MotionPreferences_Changed;
        DetachedFromVisualTree += (_, _) =>
        {
            MotionPreferences.Changed -= MotionPreferences_Changed;
            Settle();
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsExpandedProperty) Reveal();
        else if (change.Property == KeepVisibleWhenCollapsedProperty ||
                 change.Property == ClosedOffsetXProperty || change.Property == ClosedOffsetYProperty) Settle();
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => MotionPreferences_Changed(sender, e)); return; }
        if (!(AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled)) Settle();
    }

    private void Reveal()
    {
        // Retain the last displayed frame on a reversal. Never briefly restore the old endpoint.
        CompleteMotion();
        IsHitTestVisible = IsExpanded;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || !(AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled) ||
            ((IsExpanded ? EnterDuration : ExitDuration) <= TimeSpan.Zero))
        {
            Settle();
            TransitionTask = Task.CompletedTask;
            return;
        }
        _fromProgress = _visualProgress;
        _toProgress = IsExpanded ? 1 : 0;
        _fromOpacity = Opacity;
        _fromX = _offset.X;
        _fromY = _offset.Y;
        _expanding = IsExpanded;
        _toOpacity = IsExpanded ? 1 : 0;
        _toX = IsExpanded ? 0 : ClosedOffsetX;
        _toY = IsExpanded ? 0 : ClosedOffsetY;
        var baseDuration = (IsExpanded ? EnterDuration : ExitDuration).TotalMilliseconds;
        var distance = CohesiveDockMotion
            ? Math.Max(Math.Abs(_toProgress - _fromProgress), Math.Abs(_toOpacity - _fromOpacity))
            : Math.Abs(_toOpacity - _fromOpacity);
        _durationMilliseconds = Participant?.DurationMilliseconds(IsExpanded, Math.Abs(_toOpacity - _fromOpacity))
            ?? (CohesiveDockMotion ? Math.Max(110, baseDuration * Math.Sqrt(Math.Clamp(distance, 0.05, 1))) : baseDuration);
        IsVisible = true;
        _completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TransitionTask = _completion.Task;
        _transitionActive = true;
        TransitionStateChanged?.Invoke(true, IsExpanded);
        RequestFrame(topLevel, _motionRevision);
    }

    private void RequestFrame(TopLevel topLevel, int revision)
    {
        void OnFrame(TimeSpan timestamp)
        {
            AdvanceFrame(timestamp, revision);
            if (_completion is not null && revision == _motionRevision) RequestFrame(topLevel, revision);
        }
        if (AnimationFrameSchedulerOverride is { } schedule) schedule(OnFrame);
        else topLevel.RequestAnimationFrame(OnFrame);
    }

    private void AdvanceFrame(TimeSpan timestamp, int revision)
    {
        // Old callbacks can still be queued after a reversal, detach or reduced-motion change.
        if (_completion is null || revision != _motionRevision) return;
        if (_lastFrame is { } previous)
        {
            // A dispatcher stall must not spend the entire exit while no intermediate
            // frames can be drawn. Advance by at most two 60 Hz frames on recovery.
            _elapsedMilliseconds += Math.Clamp((timestamp - previous).TotalMilliseconds, 0, 1000d / 30);
        }
        _lastFrame = timestamp;
        var progress = Math.Clamp(_elapsedMilliseconds / _durationMilliseconds, 0, 1);
        double eased;
        double opacityEased;
        if (CohesiveDockMotion && Participant is null)
        {
            if (_expanding)
            {
                // Brisk launch with a soft, natural settle; opacity leads so the dock feels solid before landing.
                eased = 1 - Math.Pow(1 - progress, 3.4);
                opacityEased = 1 - Math.Pow(1 - Math.Min(1, progress / 0.62), 2.2);
            }
            else
            {
                // Smooth initiation into a decisive, non-braking downward tuck; opacity trails slightly.
                var smooth = progress * progress * (3 - 2 * progress);
                eased = 0.35 * smooth + 0.65 * (progress * progress);
                var opP = Math.Clamp((progress - 0.08) / 0.88, 0, 1);
                opacityEased = opP * opP * (3 - 2 * opP);
            }
        }
        else
        {
            // Ease-out is appropriate on entry, but on exit it leaves only 16% opacity
            // after 100ms of 220ms. Smoothstep keeps a readable middle and a soft tail.
            eased = _expanding ? 1 - Math.Pow(1 - progress, 3) : progress * progress * (3 - 2 * progress);
            opacityEased = eased;
        }
        _visualProgress = _fromProgress + (_toProgress - _fromProgress) * eased;
        Opacity = Participant?.Advance(progress, _fromOpacity, _toOpacity, _durationMilliseconds / 1000)
            ?? _fromOpacity + (_toOpacity - _fromOpacity) * opacityEased;
        UpdateScale();
        _offset.X = _fromX + (_toX - _fromX) * eased;
        _offset.Y = _fromY + (_toY - _fromY) * eased;
        VisualProgressChanged?.Invoke(_visualProgress);
        if (progress >= 1) Settle();
    }

    private void CompleteMotion()
    {
        ++_motionRevision;
        _lastFrame = null;
        _elapsedMilliseconds = 0;
        var completion = _completion;
        _completion = null;
        completion?.TrySetResult();
    }

    private void Settle()
    {
        _visualProgress = IsExpanded ? 1 : 0;
        Opacity = IsExpanded ? 1 : 0;
        UpdateScale();
        _offset.X = IsExpanded ? 0 : ClosedOffsetX;
        _offset.Y = IsExpanded ? 0 : ClosedOffsetY;
        IsHitTestVisible = IsExpanded;
        IsVisible = IsExpanded || KeepVisibleWhenCollapsed;
        VisualProgressChanged?.Invoke(_visualProgress);
        Participant?.Finish();
        Participant = null;
        CompleteMotion();
        if (_transitionActive)
        {
            _transitionActive = false;
            TransitionStateChanged?.Invoke(false, IsExpanded);
        }
    }
}
