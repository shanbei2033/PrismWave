using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;
using PrismWave_WinUI.Infrastructure;

namespace PrismWave.Avalonia.Controls;

/// <summary>A single, frame-driven wordmark entrance; no timers, bitmaps or per-frame layout.</summary>
public sealed class StartupIntro : Grid
{
    private static readonly FontFamily WordmarkFont =
        new("Segoe UI Variable Display,Segoe UI");
    private readonly TextBlock _prism;
    private readonly TextBlock _wave;
    private readonly StackPanel _wordmark;
    private readonly TranslateTransform _prismOffset = new();
    private readonly TranslateTransform _waveOffset = new();
    private readonly TranslateTransform _exitOffset = new();
    private TimeSpan? _lastFrame;
    private double _elapsed;
    private int _revision;
    private bool _started;
    private double _longestGap, _longestGapAt;
    private readonly List<double>? _frameIntervals =
        Environment.GetEnvironmentVariable("PRISMWAVE_STARTUP_DIAGNOSTICS") == "1" ? [] : null;
    internal bool IsRunning { get; private set; }
    internal bool? AnimationsEnabledOverride { get; set; }
    internal Action<Action<TimeSpan>>? AnimationFrameSchedulerOverride { get; set; }
    internal double ElapsedMilliseconds => _elapsed;
    public event EventHandler? Completed;

    public StartupIntro()
    {
        ClipToBounds = true;
        Background = new SolidColorBrush(Color.Parse("#1D1D22"));
        _prism = Word("Prism", "#F5F5F7", _prismOffset);
        _wave = Word("Wave", "#F4617E", _waveOffset);
        _wordmark = new StackPanel
        {
            Orientation = global::Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            RenderTransform = _exitOffset,
            Children = { _prism, _wave }
        };
        Children.Add(_wordmark);
        AutomationProperties();
        ApplyFrame(0);
        DetachedFromVisualTree += (_, _) => Stop();
    }

    private void AutomationProperties() =>
        global::Avalonia.Automation.AutomationProperties.SetName(this, "PrismWave");

    private static TextBlock Word(string text, string color, TranslateTransform offset) => new()
    {
        Text = text, FontFamily = WordmarkFont, FontSize = 88, FontWeight = FontWeight.Bold,
        Foreground = new SolidColorBrush(Color.Parse(color)), RenderTransform = offset,
        TextWrapping = TextWrapping.NoWrap
    };

    public void Start()
    {
        // Opening/activating a window again must never replay the launch sequence.
        if (_started) return;
        _started = true;
        if (!(AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled))
        {
            Finish();
            return;
        }
        IsRunning = true;
        MotionPreferences.Changed += OnMotionChanged;
        RequestFrame(++_revision);
    }

    public void Stop()
    {
        ++_revision;
        IsRunning = false;
        MotionPreferences.Changed -= OnMotionChanged;
        _lastFrame = null;
    }

    private void OnMotionChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnMotionChanged(sender, e));
            return;
        }
        if (!(AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled)) Finish();
    }

    private void RequestFrame(int revision)
    {
        void Tick(TimeSpan timestamp)
        {
            if (!IsRunning || revision != _revision) return;
            if (_lastFrame is { } previous)
            {
                _frameIntervals?.Add((timestamp - previous).TotalMilliseconds);
                if (_frameIntervals is not null && (timestamp - previous).TotalMilliseconds > _longestGap)
                {
                    _longestGap = (timestamp - previous).TotalMilliseconds;
                    _longestGapAt = _elapsed;
                }
                // Preserve the sequence after a slow startup frame instead of skipping the join.
                _elapsed += Math.Clamp((timestamp - previous).TotalMilliseconds, 0, 1000d / 30);
            }
            _lastFrame = timestamp;
            ApplyFrame(_elapsed);
            if (_elapsed >= 1600) Finish();
            else RequestFrame(revision);
        }
        if (AnimationFrameSchedulerOverride is { } schedule) schedule(Tick);
        else if (TopLevel.GetTopLevel(this) is { } topLevel) topLevel.RequestAnimationFrame(Tick);
        else Finish();
    }

    private void ApplyFrame(double milliseconds)
    {
        // Leave at least one settled frame even at the 33 ms timeline step limit.
        const double prismDuration = 490;
        var waveTime = milliseconds - (prismDuration + 40);
        var prism = EaseOut(Math.Clamp(milliseconds / prismDuration, 0, 1));
        var wave = EaseOut(Math.Clamp(waveTime / 440, 0, 1));
        _prismOffset.X = -(Math.Max(WidthOrBounds(), 980) / 2 + 360) * (1 - prism);
        _waveOffset.Y = -(Math.Max(Bounds.Height, 620) / 2 + 100) * (1 - wave);
        _prism.Opacity = Math.Clamp(milliseconds / 140, 0, 1);
        _wave.Opacity = Math.Clamp(waveTime / 140, 0, 1);
        // Both words share the same parent transform after joining, preserving their baseline.
        var exit = Math.Clamp((milliseconds - 1120) / 480, 0, 1);
        _exitOffset.X = (Math.Max(WidthOrBounds(), 980) / 2 + 420) * exit * exit * exit;
        // Reveal the prepared page only after the assembled wordmark is well on its way out.
        Opacity = 1 - SmoothStep(Math.Clamp((milliseconds - 1380) / 220, 0, 1));
    }

    private double WidthOrBounds() => double.IsFinite(Width) ? Width : Bounds.Width;
    private static double EaseOut(double value) => 1 - Math.Pow(1 - value, 4);
    private static double SmoothStep(double value) => value * value * (3 - 2 * value);

    private void Finish()
    {
        if (_frameIntervals is { Count: > 0 } intervals)
        {
            intervals.Sort();
            StartupLog.Write(FormattableString.Invariant(
                $"startup.intro.frames: count={intervals.Count}, medianMs={intervals[intervals.Count / 2]:F2}, p95Ms={intervals[(int)((intervals.Count - 1) * .95)]:F2}, maxMs={intervals[^1]:F2}, maxGapAtTimelineMs={_longestGapAt:F0}, timelineMs={_elapsed:F0}; animation callbacks, not screen FPS"));
        }
        Stop();
        IsVisible = false;
        IsHitTestVisible = false;
        Completed?.Invoke(this, EventArgs.Empty);
    }
}
