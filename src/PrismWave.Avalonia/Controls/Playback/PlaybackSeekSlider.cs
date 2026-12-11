using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;

namespace PrismWave.Avalonia.Controls.Playback;

/// <summary>A seek preview has its own lifetime, independent of incoming playback samples.</summary>
public sealed class PlaybackSeekSlider : Slider
{
    public static readonly StyledProperty<double> PlaybackPositionProperty =
        AvaloniaProperty.Register<PlaybackSeekSlider, double>(nameof(PlaybackPosition));

    public static readonly StyledProperty<object?> TrackIdentityProperty =
        AvaloniaProperty.Register<PlaybackSeekSlider, object?>(nameof(TrackIdentity));

    internal static readonly TimeSpan SeekSettleTimeout = TimeSpan.FromSeconds(2);
    private const double SampleToleranceSeconds = 0.75;
    private readonly TimeProvider _clock;
    private readonly DispatcherTimer _settleTimer;
    private readonly HashSet<Key> _seekKeys = [];
    private IPointer? _dragPointer;
    private bool _keyboardChanged;
    private long? _seekTimestamp;
    private double _seekTarget;

    public PlaybackSeekSlider() : this(TimeProvider.System) { }

    internal PlaybackSeekSlider(TimeProvider clock)
    {
        _clock = clock;
        _settleTimer = new DispatcherTimer { Interval = SeekSettleTimeout };
        _settleTimer.Tick += (_, _) => ApplyPlaybackPosition();
        // Own capture at the slider, so child RepeatButton/Thumb capture transfers cannot commit.
        AddHandler(PointerPressedEvent, BeginDrag, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, MoveDrag, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, EndDrag, RoutingStrategies.Tunnel);
    }

    protected override Type StyleKeyOverride => typeof(Slider);

    public double PlaybackPosition
    {
        get => GetValue(PlaybackPositionProperty);
        set => SetValue(PlaybackPositionProperty, value);
    }

    public object? TrackIdentity
    {
        get => GetValue(TrackIdentityProperty);
        set => SetValue(TrackIdentityProperty, value);
    }

    public event EventHandler<SeekRequestedEventArgs>? SeekRequested;

    private void BeginDrag(object? sender, PointerPressedEventArgs e)
    {
        if (!IsEffectivelyEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        e.Handled = true;
        if (_dragPointer is not null) return;
        _seekKeys.Clear();
        _keyboardChanged = false;
        ClearPendingSeek();
        _dragPointer = e.Pointer;
        e.Pointer.Capture(this);
        Focus(NavigationMethod.Pointer);
        UpdateDragValue(e);
    }

    private void MoveDrag(object? sender, PointerEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _dragPointer)) return;
        e.Handled = true;
        UpdateDragValue(e);
    }

    private void EndDrag(object? sender, PointerReleasedEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, _dragPointer) || e.InitialPressMouseButton != MouseButton.Left)
            return;

        e.Handled = true;
        UpdateDragValue(e);
        // Retire the gesture before releasing capture: CaptureLost can run synchronously.
        _dragPointer = null;
        e.Pointer.Capture(null);
        CommitSeek();
    }

    private void UpdateDragValue(PointerEventArgs e)
    {
        var horizontal = Orientation == Orientation.Horizontal;
        var length = horizontal ? Bounds.Width : Bounds.Height;
        if (length <= 0) return;
        var point = e.GetPosition(this);
        var fraction = Math.Clamp((horizontal ? point.X : point.Y) / length, 0, 1);
        if (horizontal ? IsDirectionReversed : !IsDirectionReversed)
            fraction = 1 - fraction;
        SetCurrentValue(ValueProperty, Minimum + fraction * (Maximum - Minimum));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!ReferenceEquals(e.Pointer, _dragPointer)) return;
        // Losing capture to navigation, a popup, or another control cancels the preview.
        _dragPointer = null;
        ApplyPlaybackPosition();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!IsEffectivelyEnabled || e.Handled || e.KeyModifiers != KeyModifiers.None || !IsSeekKey(e.Key))
        {
            base.OnKeyDown(e);
            return;
        }

        if (_dragPointer is not null)
        {
            e.Handled = true;
            return;
        }

        _seekKeys.Add(e.Key);
        var previous = Value;
        // Keep native Slider arrow, page, Home/End, direction and tick semantics.
        base.OnKeyDown(e);
        if (!e.Handled)
        {
            _seekKeys.Remove(e.Key);
            return;
        }
        if (Value != previous)
        {
            ClearPendingSeek();
            _keyboardChanged = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (!_seekKeys.Remove(e.Key)) return;
        e.Handled = true;
        if (_seekKeys.Count != 0 || !_keyboardChanged) return;
        _keyboardChanged = false;
        CommitSeek();
    }

    protected override void OnLostFocus(RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        if (_seekKeys.Count == 0) return;
        _seekKeys.Clear();
        _keyboardChanged = false;
        ApplyPlaybackPosition();
    }

    private static bool IsSeekKey(Key key) => key is
        Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End;

    private void CommitSeek()
    {
        if (!IsEffectivelyEnabled) return;
        _seekTarget = Value;
        _seekTimestamp = _clock.GetTimestamp();
        _settleTimer.Stop();
        _settleTimer.Start();
        // Arm the guard BEFORE the synchronous, optimistic PositionSeconds update in Seek().
        SeekRequested?.Invoke(this, new SeekRequestedEventArgs(_seekTarget));
    }

    private void ApplyPlaybackPosition()
    {
        if (_dragPointer is not null || _seekKeys.Count != 0 || !double.IsFinite(PlaybackPosition)) return;
        var sample = Math.Clamp(PlaybackPosition, Minimum, Maximum);
        if (_seekTimestamp is { } timestamp)
        {
            var elapsed = _clock.GetElapsedTime(timestamp);
            if (elapsed < SeekSettleTimeout)
            {
                // Retain this guard even after an optimistic acknowledgement: a queued old
                // engine sample can arrive AFTER that acknowledgement, in either seek direction.
                if (sample < _seekTarget - SampleToleranceSeconds ||
                    sample > _seekTarget + elapsed.TotalSeconds + SampleToleranceSeconds)
                    return;
                SetCurrentValue(ValueProperty, Math.Max(Value, sample));
                return;
            }
            // A rejected/failed seek must eventually converge even if playback is paused.
            ClearPendingSeek();
        }
        SetCurrentValue(ValueProperty, sample);
    }

    private void ClearPendingSeek()
    {
        _seekTimestamp = null;
        _settleTimer.Stop();
    }

    private void ResetInteraction()
    {
        var pointer = _dragPointer;
        _dragPointer = null;
        _seekKeys.Clear();
        _keyboardChanged = false;
        ClearPendingSeek();
        if (ReferenceEquals(pointer?.Captured, this)) pointer.Capture(null);
        ApplyPlaybackPosition();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Base construction can raise property changes before our timer is initialized.
        if (_settleTimer is null) return;
        if (change.Property == PlaybackPositionProperty)
            ApplyPlaybackPosition();
        else if (change.Property == TrackIdentityProperty || change.Property == DataContextProperty ||
                 change.Property == MinimumProperty || change.Property == MaximumProperty ||
                 (change.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled))
            ResetInteraction();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ResetInteraction();
        base.OnDetachedFromVisualTree(e);
    }
}

public sealed class SeekRequestedEventArgs(double positionSeconds) : EventArgs
{
    public double PositionSeconds { get; } = positionSeconds;
}
