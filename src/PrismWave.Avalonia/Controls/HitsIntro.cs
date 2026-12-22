using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;

namespace PrismWave.Avalonia.Controls;

/// <summary>
/// A repeatable, frame-driven HITS radio entrance overlay:
/// H slides in from the left, TS from the right, I drops from above to assemble "HITS",
/// then the unified wordmark sweeps off to the right as the matte backdrop fades out.
/// </summary>
public sealed class HitsIntro : Grid
{
    private const double HorizontalEnterDurationMs = 440;
    private const double HorizontalFadeDurationMs = 130;
    private const double IEnterStartMs = 470;
    private const double IEnterDurationMs = 420; // 470 -> 890ms
    private const double IFadeDurationMs = 120;
    private const double ExitStartMs = 1060;
    private const double ExitDurationMs = 500; // 1060 -> 1560ms
    private const double FadeOutStartMs = 1300;
    private const double FadeOutDurationMs = 260; // 1300 -> 1560ms
    private const double TotalDurationMs = 1560;
    private const double MaxFrameDeltaMs = 33.3;

    private static readonly FontFamily WordmarkFont =
        new("Segoe UI Variable Display,Segoe UI");
    private static readonly Color BackdropColor = Color.Parse("#141418");
    private static readonly Color PrimaryLetterColor = Color.Parse("#F5F5F7");
    private static readonly Color AccentLetterColor = Color.Parse("#F4617E");

    private readonly TextBlock _h;
    private readonly TextBlock _i;
    private readonly TextBlock _ts;
    private readonly StackPanel _wordmark;
    private readonly TranslateTransform _hOffset = new();
    private readonly TranslateTransform _iOffset = new();
    private readonly TranslateTransform _tsOffset = new();
    private readonly TranslateTransform _exitOffset = new();

    private TimeSpan? _lastFrame;
    private double _elapsed;
    private int _revision;

    internal bool IsRunning { get; private set; }
    internal double ElapsedMilliseconds => _elapsed;
    internal bool? AnimationsEnabledOverride { get; set; }
    internal Action<Action<TimeSpan>>? AnimationFrameSchedulerOverride { get; set; }
    internal double HOffsetX => _hOffset.X;
    internal double TsOffsetX => _tsOffset.X;
    internal double IOffsetY => _iOffset.Y;
    internal double ExitOffsetX => _exitOffset.X;

    public event EventHandler? Completed;

    public HitsIntro()
    {
        ClipToBounds = true;
        Background = new SolidColorBrush(BackdropColor);

        _h = Segment("H", PrimaryLetterColor, _hOffset);
        _i = Segment("I", AccentLetterColor, _iOffset);
        _ts = Segment("TS", PrimaryLetterColor, _tsOffset);

        _wordmark = new StackPanel
        {
            Orientation = global::Avalonia.Layout.Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            RenderTransform = _exitOffset,
            Children = { _h, _i, _ts }
        };

        Children.Add(_wordmark);
        global::Avalonia.Automation.AutomationProperties.SetName(this, "HITS");
        ApplyFrame(0);
        DetachedFromVisualTree += (_, _) => Stop();
    }

    private static TextBlock Segment(string text, Color color, TranslateTransform offset) => new()
    {
        Text = text,
        FontFamily = WordmarkFont,
        FontSize = 96,
        FontWeight = FontWeight.Bold,
        Foreground = new SolidColorBrush(color),
        RenderTransform = offset,
        TextWrapping = TextWrapping.NoWrap
    };

    /// <summary>Resets and plays the full HITS entrance sequence, or completes immediately when motion is disabled.</summary>
    public void Play()
    {
        Stop();
        _elapsed = 0;
        _lastFrame = null;

        if (!(AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled))
        {
            ApplyFrame(TotalDurationMs);
            Finish();
            return;
        }

        IsVisible = true;
        IsHitTestVisible = true;
        Opacity = 1;
        ApplyFrame(0);
        IsRunning = true;
        MotionPreferences.Changed += OnMotionChanged;
        RequestFrame(++_revision);
    }

    /// <summary>Cancels any active frame callbacks and dismisses the overlay without leaking subscriptions.</summary>
    public void Stop()
    {
        ++_revision;
        IsRunning = false;
        MotionPreferences.Changed -= OnMotionChanged;
        _lastFrame = null;
        IsVisible = false;
        IsHitTestVisible = false;
    }

    private void OnMotionChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnMotionChanged(sender, e));
            return;
        }

        if (IsRunning && !(AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled))
        {
            ApplyFrame(TotalDurationMs);
            Finish();
        }
    }

    private void RequestFrame(int revision)
    {
        void Tick(TimeSpan timestamp)
        {
            if (!IsRunning || revision != _revision) return;
            if (_lastFrame is { } previous)
            {
                // Preserve the choreography after a slow frame instead of skipping the letter join.
                _elapsed += Math.Clamp((timestamp - previous).TotalMilliseconds, 0, MaxFrameDeltaMs);
            }

            _lastFrame = timestamp;
            ApplyFrame(_elapsed);
            if (_elapsed >= TotalDurationMs) Finish();
            else RequestFrame(revision);
        }

        if (AnimationFrameSchedulerOverride is { } schedule) schedule(Tick);
        else if (TopLevel.GetTopLevel(this) is { } topLevel) topLevel.RequestAnimationFrame(Tick);
        else Finish();
    }

    private void ApplyFrame(double milliseconds)
    {
        var width = EffectiveWidth();
        var height = EffectiveHeight();

        // 0 -> 440ms: H enters from left, TS enters symmetrically from right.
        var horizontal = EaseOut(Math.Clamp(milliseconds / HorizontalEnterDurationMs, 0, 1));
        var horizontalTravel = width / 2 + 340;
        _hOffset.X = -horizontalTravel * (1 - horizontal);
        _tsOffset.X = horizontalTravel * (1 - horizontal);

        var horizontalOpacity = Math.Clamp(milliseconds / HorizontalFadeDurationMs, 0, 1);
        _h.Opacity = horizontalOpacity;
        _ts.Opacity = horizontalOpacity;

        // 470 -> 890ms: I drops straight down from above to assemble "HITS".
        var iTime = milliseconds - IEnterStartMs;
        var iProgress = EaseOut(Math.Clamp(iTime / IEnterDurationMs, 0, 1));
        var verticalTravel = height / 2 + 120;
        _iOffset.Y = -verticalTravel * (1 - iProgress);
        _i.Opacity = Math.Clamp(iTime / IFadeDurationMs, 0, 1);

        // 890 -> 1060ms: Crisp hold on the assembled HITS mark.
        // 1060 -> 1560ms: All four letters sweep out right together on the same baseline.
        var exit = Math.Clamp((milliseconds - ExitStartMs) / ExitDurationMs, 0, 1);
        _exitOffset.X = (width / 2 + 420) * exit * exit * exit;

        // 1300 -> 1560ms: Smoothly reveal the radio stage underneath.
        var fade = Math.Clamp((milliseconds - FadeOutStartMs) / FadeOutDurationMs, 0, 1);
        Opacity = 1 - SmoothStep(fade);
    }

    private double EffectiveWidth() =>
        Math.Max(double.IsFinite(Width) ? Width : Bounds.Width, 980);

    private double EffectiveHeight() =>
        Math.Max(double.IsFinite(Height) ? Height : Bounds.Height, 620);

    private static double EaseOut(double value) => 1 - Math.Pow(1 - value, 4);
    private static double SmoothStep(double value) => value * value * (3 - 2 * value);

    private void Finish()
    {
        Stop();
        Completed?.Invoke(this, EventArgs.Empty);
    }
}
