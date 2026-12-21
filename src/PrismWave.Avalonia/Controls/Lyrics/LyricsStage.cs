using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PrismWave.Avalonia.Controls.Media;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Controls.Lyrics;

public sealed class LyricsLineInvokedEventArgs(int lineIndex) : EventArgs
{
    public int LineIndex { get; } = lineIndex;
}

public sealed class LyricsManualBrowseChangedEventArgs(bool isManualBrowsing) : EventArgs
{
    public bool IsManualBrowsing { get; } = isManualBrowsing;
}

/// <summary>
/// 歌词舞台：Avalonia 自绘（对齐 WinUI LyricsStageControl 的场景行为）。
/// 复用 Core 的 LyricsSceneController 场景状态机；每行为一个 LyricsLinePresenter 子视觉，
/// 非活动行通过预渲染模糊位图交叉淡化实现模糊，
/// 模糊度/透明度/缩放随状态机插值平滑衔接。
/// 帧循环用 TopLevel.RequestAnimationFrame 对齐显示器刷新率。
/// </summary>
public sealed class LyricsStage : Panel
{
    public static readonly StyledProperty<double> LyricFontSizeProperty =
        AvaloniaProperty.Register<LyricsStage, double>(nameof(LyricFontSize), 42,
            coerce: (_, value) => LyricsDisplayDefaults.NormalizeFontSize(value));
    public static readonly StyledProperty<bool> SingleLineProperty =
        AvaloniaProperty.Register<LyricsStage, bool>(nameof(SingleLine));
    public static readonly StyledProperty<double> ActiveLineVerticalOffsetProperty =
        AvaloniaProperty.Register<LyricsStage, double>(nameof(ActiveLineVerticalOffset));
    public double LyricFontSize { get => GetValue(LyricFontSizeProperty); set => SetValue(LyricFontSizeProperty, value); }
    public bool SingleLine { get => GetValue(SingleLineProperty); set => SetValue(SingleLineProperty, value); }
    public double ActiveLineVerticalOffset { get => GetValue(ActiveLineVerticalOffsetProperty); set => SetValue(ActiveLineVerticalOffsetProperty, value); }
    private double AnchorOffset => Math.Clamp(ActiveLineVerticalOffset, 0, Math.Max(0, Bounds.Height / 2 - LyricFontSize));

    public static readonly StyledProperty<bool> InactiveLineBlurEnabledProperty =
        AvaloniaProperty.Register<LyricsStage, bool>(nameof(InactiveLineBlurEnabled), true);
    public static readonly StyledProperty<bool> SoftEdgesProperty =
        AvaloniaProperty.Register<LyricsStage, bool>(nameof(SoftEdges));

    public bool SoftEdges
    {
        get => GetValue(SoftEdgesProperty);
        set => SetValue(SoftEdgesProperty, value);
    }

    public bool InactiveLineBlurEnabled
    {
        get => GetValue(InactiveLineBlurEnabledProperty);
        set => SetValue(InactiveLineBlurEnabledProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LyricFontSizeProperty || change.Property == SingleLineProperty)
        {
            _layoutWidth = -1;
            RebuildLayoutCache();
            InvalidateMeasure();
        }
        if (change.Property == SoftEdgesProperty)
            OpacityMask = SoftEdges ? LyricsEdgeFade.BottomMask : null;
        if (change.Property == InactiveLineBlurEnabledProperty || change.Property == ActiveLineVerticalOffsetProperty ||
            change.Property == SoftEdgesProperty) UpdateVisuals();
    }

    private const double HorizontalPadding = 28d;
    private const double LineGap = 2d;
    private const double MinimumLineHeight = 52d;
    private const double DragThreshold = 5d;
    private const double EdgeFadeDistance = 72d;

    private static readonly Typeface LineTypeface =
        new("Segoe UI Variable Display,Segoe UI", FontStyle.Normal, FontWeight.Bold);
    private static readonly Typeface TranslationTypeface =
        new("Segoe UI Variable Display,Segoe UI", FontStyle.Normal, FontWeight.SemiBold);

    private static readonly IBrush BaseBrush = new SolidColorBrush(Color.FromRgb(0xB6, 0xB6, 0xC2));
    private static readonly IBrush HighlightBrush = Brushes.White;
    private static readonly IBrush TranslationBrush = new SolidColorBrush(Color.FromRgb(0xEB, 0xEB, 0xF5));

    private readonly LyricsSceneController _scene = new();
    private readonly Stopwatch _clock = new();
    private readonly List<LyricsLayoutEntry> _layoutCache = [];
    private readonly List<LyricsLinePresenter> _presenters = [];
    private IReadOnlyList<LyricLineModel> _lyrics = Array.Empty<LyricLineModel>();
    private double _layoutWidth = -1;
    private bool _isDragging;
    private bool _dragExceededThreshold;
    private bool _frameScheduled;
    private double _browseProgress;
    private double _browseFrameAt;
    private double BrowseTarget => _scene.IsManualBrowsing ? 1 : 0;
    private bool NeedsFrames => _scene.NeedsFrames || _browseProgress != BrowseTarget;
    private bool _detached;
    private Action<TimeSpan>? _frameCallback;
    private (int Start, int End) _visibleRange;
    private Point _pointerPressedAt;
    private Point _lastPointerPosition;

    public LyricsStage()
    {
        Focusable = false;
        ClipToBounds = true;
        // Background 为 null 的 Panel 不参与命中测试，滚轮/拖动/点击事件会穿透到宿主 Grid；
        // 对齐 WinUI 版根节点 <Grid Background="Transparent">，必须显式设透明刷。
        Background = Brushes.Transparent;
        PointerWheelChanged += OnPointerWheelChanged;
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += OnPointerCaptureLost;
        LayoutUpdated += (_, _) => RebuildLayoutCache();
        SizeChanged += (_, _) => UpdateVisuals();
        DetachedFromVisualTree += (_, _) =>
        {
            _detached = true;
            _frameCallback = null;
            _frameScheduled = false;
            DisposeLayoutCache();
        };
        AttachedToVisualTree += (_, _) =>
        {
            _detached = false;
            RebuildLayoutCache();
            EnsureRenderLoop();
        };
    }

    public event EventHandler<LyricsLineInvokedEventArgs>? LyricInvoked;

    public event EventHandler<LyricsManualBrowseChangedEventArgs>? ManualBrowseChanged;

    public bool IsManualBrowsing => _scene.IsManualBrowsing;

    public void SetLyrics(IReadOnlyList<LyricLineModel> lyrics, int revision)
    {
        _lyrics = lyrics ?? Array.Empty<LyricLineModel>();
        _scene.SetLyrics(_lyrics, revision);
        _browseProgress = 0;
        // 先清缓存，避免渲染帧按旧行数访问新 bounds 数组越界
        DisposeLayoutCache();
        RebuildLayoutCache();
    }

    public void UpdatePlaybackSample(
        double positionSeconds,
        bool isPlaying,
        LyricsPositionUpdateKind updateKind)
    {
        EnsureClockStarted();
        _scene.UpdatePlaybackSample(
            positionSeconds,
            isPlaying,
            updateKind,
            _clock.Elapsed.TotalSeconds,
            Bounds.Height);
        EnsureRenderLoop();
    }

    public void SetManualBrowsing(bool isManualBrowsing)
    {
        if (isManualBrowsing)
        {
            BeginManualBrowse();
        }
        else
        {
            EndManualBrowse();
        }
    }

    public void EndManualBrowse()
    {
        if (!_scene.IsManualBrowsing)
        {
            return;
        }

        EnsureClockStarted();
        _browseFrameAt = _clock.Elapsed.TotalSeconds;
        _scene.EndManualBrowse(_browseFrameAt, Bounds.Height);
        if (!MotionPreferences.AnimationsEnabled) _browseProgress = 0;
        ManualBrowseChanged?.Invoke(this, new LyricsManualBrowseChangedEventArgs(false));
        if (!_frameScheduled && NeedsFrames) EnsureRenderLoop();
        UpdateVisuals();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 0;
        var height = double.IsFinite(availableSize.Height) ? availableSize.Height : 0;
        var childConstraint = new Size(Math.Max(0, width - (HorizontalPadding * 2)), height);
        foreach (var child in Children)
        {
            child.Measure(childConstraint);
        }

        return new Size(width, height);
    }

    /// <summary>行 Presenter 统一排布在左内边距处（缩放关于本地 (0,0)，左缘对齐不随 scale 漂移）。</summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        var childRect = new Rect(
            HorizontalPadding,
            0,
            Math.Max(0, finalSize.Width - (HorizontalPadding * 2)),
            finalSize.Height);
        foreach (var child in Children)
        {
            child.Arrange(childRect);
        }

        return finalSize;
    }

    /// <summary>逐帧把场景状态应用到行 Presenter（定位/缩放/透明度/模糊/卡拉OK），替代整体自绘。</summary>
    private void UpdateVisuals()
    {
        if (_layoutCache.Count == 0)
        {
            return;
        }

        var viewportHeight = Math.Max(1, Bounds.Height);
        var viewport = SoftEdges ? new Rect(-HorizontalPadding, 0, Bounds.Width, viewportHeight) : default;
        var anchor = AnchorOffset;
        var clarity = _browseProgress * _browseProgress * (3 - 2 * _browseProgress);
        var range = _scene.GetVisibleRange(viewportHeight + anchor * 2);
        range.End = Math.Min(range.End, _presenters.Count);
        for (var index = _visibleRange.Start; index < _visibleRange.End; index++)
        {
            if (index < range.Start || index >= range.End)
                _presenters[index].IsVisible = false;
        }
        _visibleRange = range;
        for (var index = range.Start; index < range.End; index++)
        {

            var presenter = _presenters[index];
            var bounds = _scene.GetLineBounds(index);
            var centerY = (viewportHeight / 2) - anchor + (bounds.Center - _scene.ScrollOffset);
            var visual = _scene.GetPlaybackLineVisualState(index);
            var visibleHalfHeight = (bounds.Height * visual.Scale / 2) + 32;
            if (centerY + visibleHalfHeight < 0 || centerY - visibleHalfHeight > viewportHeight)
            {
                presenter.IsVisible = false;
                continue;
            }

            presenter.IsVisible = true;
            var opacity = visual.Opacity + (1 - visual.Opacity) * clarity;
            presenter.ApplyState(
                centerY - (bounds.Height / 2),
                visual.Scale,
                SoftEdges ? opacity : opacity * EdgeFadeOpacity(centerY, bounds.Height * visual.Scale, viewportHeight),
                InactiveLineBlurEnabled ? visual.BlurAmount : 0,
                visual.KaraokeProgress,
                visual.Activation,
                SingleLine ? HorizontalScrollOffset(_layoutCache[index].Width, _layoutWidth, visual.Scale,
                    visual.KaraokeProgress, visual.Activation) : 0,
                viewport,
                clarity,
                SingleLine && _layoutCache[index].TranslationWidth > 0
                    ? HorizontalScrollOffset(_layoutCache[index].TranslationWidth, _layoutWidth, visual.Scale,
                        visual.KaraokeProgress, visual.Activation)
                    : 0);
        }
    }

    internal static double EdgeFadeOpacity(double centerY, double scaledLineHeight, double viewportHeight)
    {
        var halfHeight = Math.Max(0, scaledLineHeight) / 2;
        var topDistance = centerY + halfHeight;
        var bottomDistance = viewportHeight - centerY + halfHeight;
        return Math.Min(SoftEdge(topDistance), SoftEdge(bottomDistance));

        static double SoftEdge(double distance)
        {
            var amount = Math.Clamp(distance / EdgeFadeDistance, 0, 1);
            return amount * amount * (3 - (2 * amount));
        }
    }

    private void RebuildLayoutCache()
    {
        var layoutWidth = Math.Max(1, Bounds.Width - (HorizontalPadding * 2));
        if (_detached || Bounds.Width <= 0)
        {
            return;
        }

        if (_layoutCache.Count > 0 && Math.Abs(layoutWidth - _layoutWidth) < 0.5)
        {
            return;
        }

        _layoutWidth = layoutWidth;
        DisposeLayoutCache();
        SyncPresenters();
        for (var index = 0; index < _lyrics.Count; index++)
        {
            var line = _lyrics[index];
            var text = line.Text ?? string.Empty;
            if (SingleLine) text = CollapseLineBreaks(text);
            var baseText = CreateFormattedText(text, layoutWidth, BaseBrush);
            var contentHeight = baseText.Height;
            FormattedText? translationText = null;
            string? translation = null;
            double translationTop = 0;
            if (line.HasTranslation)
            {
                var candidate = line.Translation!.Trim();
                if (SingleLine) candidate = CollapseLineBreaks(candidate);
                if (candidate.Length > 0)
                {
                    translation = candidate;
                    translationText = CreateTranslationFormattedText(candidate, layoutWidth);
                    var translationGap = Math.Max(2d, Math.Round(LyricFontSize * 0.08));
                    translationTop = contentHeight + translationGap;
                    contentHeight = translationTop + translationText.Height;
                }
            }

            var height = Math.Max(MinimumLineHeight, contentHeight + 4);
            _layoutCache.Add(new LyricsLayoutEntry(
                text,
                baseText,
                translationText,
                layoutWidth,
                height));
            _presenters[index].SetContent(
                baseText,
                () => CreateFormattedText(text, layoutWidth, HighlightBrush),
                height,
                text,
                translationText,
                translationTop,
                translation);
        }

        _scene.SetLineMetrics(_layoutCache.Select(entry => entry.Height).ToArray(), LineGap);
        UpdateVisuals();
    }

    private void SyncPresenters()
    {
        foreach (var extra in _presenters.Skip(_lyrics.Count))
        {
            extra.ClearContent();
            Children.Remove(extra);
        }

        if (_presenters.Count > _lyrics.Count)
        {
            _presenters.RemoveRange(_lyrics.Count, _presenters.Count - _lyrics.Count);
        }

        while (_presenters.Count < _lyrics.Count)
        {
            var presenter = new LyricsLinePresenter { IsVisible = false };
            _presenters.Add(presenter);
            Children.Add(presenter);
        }
    }

    private FormattedText CreateFormattedText(string text, double layoutWidth, IBrush brush)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            LineTypeface,
            LyricFontSize,
            brush);
        // Use infinity explicitly: Avalonia 11.3 produces an empty layout for width 0.
        formatted.MaxTextWidth = SingleLine ? double.PositiveInfinity : layoutWidth;
        formatted.TextAlignment = TextAlignment.Left;
        return formatted;
    }

    internal static double ComputeTranslationFontSize(double primaryFontSize) =>
        Math.Clamp(Math.Round(primaryFontSize * 0.54), 16d, 34d);

    private FormattedText CreateTranslationFormattedText(string text, double layoutWidth)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            TranslationTypeface,
            ComputeTranslationFontSize(LyricFontSize),
            TranslationBrush);
        formatted.MaxTextWidth = SingleLine ? double.PositiveInfinity : layoutWidth;
        formatted.TextAlignment = TextAlignment.Left;
        return formatted;
    }

    private static string CollapseLineBreaks(string value) => value
        .Replace("\r\n", " ")
        .Replace('\r', ' ')
        .Replace('\n', ' ')
        .Replace('\u2028', ' ')
        .Replace('\u2029', ' ');

    internal static double HorizontalScrollOffset(double textWidth, double viewportWidth, double scale, double progress, double activation)
    {
        var overflow = Math.Max(0, textWidth - viewportWidth / Math.Max(0.01, scale));
        // Give the first words time to settle, then expose the tail before the next line.
        var travel = Math.Clamp((progress - 0.10) / 0.80, 0, 1);
        return overflow * travel * Math.Clamp(activation, 0, 1);
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        var delta = e.Delta.Y;
        if (delta == 0)
        {
            return;
        }

        BeginManualBrowse(-delta * 38);
        e.Handled = true;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _pointerPressedAt = point.Position;
        _lastPointerPosition = point.Position;
        _dragExceededThreshold = false;
        e.Pointer.Capture(this);
        _isDragging = true;
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        var position = e.GetPosition(this);
        if (!_dragExceededThreshold && Distance(position, _pointerPressedAt) >= DragThreshold)
        {
            _dragExceededThreshold = true;
        }

        if (_dragExceededThreshold)
        {
            BeginManualBrowse(_lastPointerPosition.Y - position.Y);
        }

        _lastPointerPosition = position;
        e.Handled = _dragExceededThreshold;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        var wasDrag = _dragExceededThreshold;
        _isDragging = false;
        _dragExceededThreshold = false;
        e.Pointer.Capture(null);
        if (!wasDrag)
        {
            var position = e.GetPosition(this);
            var lineIndex = _scene.HitTest(position.Y + AnchorOffset, Bounds.Height);
            if (lineIndex >= 0)
            {
                LyricInvoked?.Invoke(this, new LyricsLineInvokedEventArgs(lineIndex));
            }
        }
        else if (_scene.IsManualBrowsing)
        {
            NotifyManualBrowseInteraction();
        }

        e.Handled = true;
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isDragging = false;
        _dragExceededThreshold = false;
    }

    private void BeginManualBrowse(double? scrollDelta = null)
    {
        if (!_scene.IsManualBrowsing)
        {
            EnsureClockStarted();
            _browseFrameAt = _clock.Elapsed.TotalSeconds;
        }
        if (scrollDelta is { } delta) _scene.ScrollBy(delta, Bounds.Height);
        else _scene.BeginManualBrowse();
        if (!_scene.IsManualBrowsing) return;
        if (!MotionPreferences.AnimationsEnabled) _browseProgress = 1;
        NotifyManualBrowseInteraction();
        if (!_frameScheduled && NeedsFrames) EnsureRenderLoop();
        UpdateVisuals();
    }

    private void NotifyManualBrowseInteraction() =>
        ManualBrowseChanged?.Invoke(this, new LyricsManualBrowseChangedEventArgs(true));

    /// <summary>用 RequestAnimationFrame 驱动帧循环，对齐显示器刷新率（替代 16ms Timer 的 60fps 上限）。</summary>
    private void EnsureRenderLoop()
    {
        if (_frameScheduled || !NeedsFrames)
        {
            UpdateVisuals();
            return;
        }

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            UpdateVisuals();
            return;
        }

        _frameScheduled = true;
        topLevel.RequestAnimationFrame(_frameCallback ??= CreateFrameCallback());
    }

    private Action<TimeSpan> CreateFrameCallback()
    {
        // One delegate per attachment. A callback queued by a previous window is stale.
        Action<TimeSpan>? callback = null;
        callback = time =>
        {
            if (ReferenceEquals(callback, _frameCallback))
                OnAnimationFrame(time);
        };
        return callback;
    }

    private void OnAnimationFrame(TimeSpan time)
    {
        _frameScheduled = false;
        var now = _clock.Elapsed.TotalSeconds;
        _scene.Advance(now, Bounds.Height);
        // Repeated input resets the idle timer, not the fade. Reverse from the last drawn frame.
        if (_browseProgress != BrowseTarget)
        {
            var step = (now - _browseFrameAt) / LyricsSceneController.RapidTransitionSeconds;
            _browseProgress = MotionPreferences.AnimationsEnabled
                ? Math.Clamp(_browseProgress + (_scene.IsManualBrowsing ? step : -step), 0, 1)
                : BrowseTarget;
            _browseFrameAt = now;
        }
        UpdateVisuals();
        if (NeedsFrames)
        {
            EnsureRenderLoop();
        }
    }

    private void EnsureClockStarted()
    {
        if (!_clock.IsRunning)
        {
            _clock.Start();
        }
    }

    private void DisposeLayoutCache()
    {
        _layoutCache.Clear();
        foreach (var presenter in _presenters) presenter.ClearContent();
        for (var index = _visibleRange.Start; index < _visibleRange.End; index++)
            _presenters[index].IsVisible = false;
        _visibleRange = default;
    }

    private static double Distance(Point first, Point second)
    {
        var x = first.X - second.X;
        var y = first.Y - second.Y;
        return Math.Sqrt((x * x) + (y * y));
    }

    private sealed class LyricsLayoutEntry(
        string text,
        FormattedText baseText,
        FormattedText? translationText,
        double layoutWidth,
        double height)
    {
        public string Text { get; } = text;
        public FormattedText Base { get; } = baseText;
        public FormattedText? Translation { get; } = translationText;
        public double LayoutWidth { get; } = layoutWidth;
        public double Height { get; } = height;
        public double Width => Base.Width;
        public double TranslationWidth => Translation?.Width ?? 0;
    }
}
