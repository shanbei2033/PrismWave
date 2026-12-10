using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>A reversible reveal with one frame owner and no stale animation callbacks.</summary>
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
    private readonly TranslateTransform _offset = new(0, 12);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private TaskCompletionSource? _completion;
    private double _fromOpacity, _fromX, _fromY;
    private double _toOpacity, _toX, _toY;
    internal bool? AnimationsEnabledOverride { get; set; }
    internal Task TransitionTask { get; private set; } = Task.CompletedTask;
    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public bool KeepVisibleWhenCollapsed { get => GetValue(KeepVisibleWhenCollapsedProperty); set => SetValue(KeepVisibleWhenCollapsedProperty, value); }
    public double ClosedOffsetX { get => GetValue(ClosedOffsetXProperty); set => SetValue(ClosedOffsetXProperty, value); }
    public double ClosedOffsetY { get => GetValue(ClosedOffsetYProperty); set => SetValue(ClosedOffsetYProperty, value); }

    public AnimatedReveal()
    {
        Opacity = 0;
        IsVisible = false;
        IsHitTestVisible = false;
        RenderTransform = _offset;
        _timer.Tick += (_, _) => AdvanceFrame();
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
        if (this.GetVisualRoot() is null || !(AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled))
        {
            Settle();
            TransitionTask = Task.CompletedTask;
            return;
        }
        _fromOpacity = Opacity;
        _fromX = _offset.X;
        _fromY = _offset.Y;
        _toOpacity = IsExpanded ? 1 : 0;
        _toX = IsExpanded ? 0 : ClosedOffsetX;
        _toY = IsExpanded ? 0 : ClosedOffsetY;
        IsVisible = true;
        _completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TransitionTask = _completion.Task;
        _clock.Restart();
        _timer.Start();
    }

    private void AdvanceFrame()
    {
        var progress = Math.Clamp(_clock.Elapsed.TotalMilliseconds / 220, 0, 1);
        var eased = 1 - Math.Pow(1 - progress, 3);
        Opacity = _fromOpacity + (_toOpacity - _fromOpacity) * eased;
        _offset.X = _fromX + (_toX - _fromX) * eased;
        _offset.Y = _fromY + (_toY - _fromY) * eased;
        if (progress >= 1) Settle();
    }

    private void CompleteMotion()
    {
        _timer.Stop();
        _clock.Reset();
        var completion = _completion;
        _completion = null;
        completion?.TrySetResult();
    }

    private void Settle()
    {
        Opacity = IsExpanded ? 1 : 0;
        _offset.X = IsExpanded ? 0 : ClosedOffsetX;
        _offset.Y = IsExpanded ? 0 : ClosedOffsetY;
        IsHitTestVisible = IsExpanded;
        IsVisible = IsExpanded || KeepVisibleWhenCollapsed;
        CompleteMotion();
    }
}