using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Playback;

/// <summary>
/// Compact frosted-acrylic audio quality badge that expands symmetrically in place
/// into a small rounded rectangle revealing audio specifications and live bitrate.
/// Strictly matte blurred acrylic with zero top highlights, glare, or bright borders.
/// </summary>
public sealed class AudioQualityBadge : Control
{
    internal const double FixedHeight = 26d;
    internal const double CornerRadiusValue = 7d;
    internal const double MaxBadgeWidth = 360d;

    private const double CollapsedHorizontalPadding = 10d;
    private const double ExpandedHorizontalPadding = 11d;
    private const double IconTextGap = 5d;
    private const double ExpandedIconTextGap = 5.5d;
    private const double FontSizeDip = 11.5d;
    private const float BlurSigmaDip = 14f;
    private const double ExpandDurationMs = 280d;
    private const double CollapseDurationMs = 240d;
    private const double MaxFrameDeltaMs = 1000d / 30d;

    private const double DolbyIconWidth = 13d;
    private const double DolbyIconHeight = 9d;
    private const double LosslessIconWidth = 12d;
    private const double StandardIconWidth = 10.5d;

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly FontFamily BadgeFontFamily = new("Segoe UI,Microsoft YaHei UI,sans-serif");
    private static readonly Typeface CollapsedTypeface = new(BadgeFontFamily, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface ExpandedTypeface = new(BadgeFontFamily, FontStyle.Normal, FontWeight.Medium);

    private static readonly IImmutableBrush CollapsedInkBrush =
        new ImmutableSolidColorBrush(Color.FromArgb(232, 245, 245, 247));
    private static readonly IImmutableBrush ExpandedInkBrush =
        new ImmutableSolidColorBrush(Color.FromArgb(238, 245, 245, 247));
    private static readonly IPen KeyboardFocusPen =
        new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#8AB9FF")), 2d);

    private static readonly StreamGeometry DolbyGeometry = CreateDolbyGeometry();

    public static readonly StyledProperty<string?> BadgeTextProperty =
        AvaloniaProperty.Register<AudioQualityBadge, string?>(nameof(BadgeText));

    public static readonly StyledProperty<string?> DetailTextProperty =
        AvaloniaProperty.Register<AudioQualityBadge, string?>(nameof(DetailText));

    public static readonly StyledProperty<string?> IconKindProperty =
        AvaloniaProperty.Register<AudioQualityBadge, string?>(nameof(IconKind));

    public static readonly StyledProperty<object?> TrackIdentityProperty =
        AvaloniaProperty.Register<AudioQualityBadge, object?>(nameof(TrackIdentity));

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<AudioQualityBadge, bool>(
            nameof(IsExpanded),
            defaultValue: false,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly DirectProperty<AudioQualityBadge, bool> HasDetailProperty =
        AvaloniaProperty.RegisterDirect<AudioQualityBadge, bool>(
            nameof(HasDetail),
            owner => owner.HasDetail);

    private bool _hasDetail;
    private bool _attached;
    private bool _isPressed;
    private bool _showFocusRing;
    private IPointer? _pressedPointer;

    private double _expandProgress;
    private double _fromProgress;
    private double _toProgress;
    private double _elapsedMs;
    private double _durationMs;
    private TimeSpan? _lastFrameTimestamp;
    private bool _animating;
    private int _animationRevision;

    private bool _layoutDirty = true;
    private double _measuredMaxWidth = MaxBadgeWidth;
    private double _collapsedWidth;
    private double _expandedWidth;
    private double _collapsedContentWidth;
    private double _expandedContentWidth;
    private FormattedText? _collapsedText;
    private FormattedText? _expandedText;

    private BackdropCache? _backdropCache;
    private bool? _animationsEnabledOverride;

    public AudioQualityBadge()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        ClipToBounds = false;
        Focusable = false;
    }

    public string? BadgeText
    {
        get => GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
    }

    public string? DetailText
    {
        get => GetValue(DetailTextProperty);
        set => SetValue(DetailTextProperty, value);
    }

    public string? IconKind
    {
        get => GetValue(IconKindProperty);
        set => SetValue(IconKindProperty, value);
    }

    public object? TrackIdentity
    {
        get => GetValue(TrackIdentityProperty);
        set => SetValue(TrackIdentityProperty, value);
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public bool HasDetail => _hasDetail;

    internal bool? AnimationsEnabledOverride
    {
        get => _animationsEnabledOverride;
        set
        {
            _animationsEnabledOverride = value;
            if (!ShouldAnimate) SettleToTarget();
        }
    }

    internal Action<Action<TimeSpan>>? AnimationFrameSchedulerOverride { get; set; }
    internal new bool IsAnimating => _animating;
    internal double ExpandProgress => _expandProgress;
    internal double CollapsedWidth => _collapsedWidth;
    internal double ExpandedWidth => _expandedWidth;

    private bool EffectiveExpanded => IsExpanded && _hasDetail;
    private bool ShouldAnimate => AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        MotionPreferences.Changed += OnMotionPreferencesChanged;
        if (!_animating)
        {
            _expandProgress = EffectiveExpanded ? 1d : 0d;
            _fromProgress = _expandProgress;
            _toProgress = _expandProgress;
        }
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        MotionPreferences.Changed -= OnMotionPreferencesChanged;
        CancelAnimationAndSnap();
        ReleasePointerCapture();
        _showFocusRing = false;
        ReleaseBackdropCache();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TrackIdentityProperty)
        {
            if (IsExpanded)
                SetCurrentValue(IsExpandedProperty, false);
        }
        else if (change.Property == BadgeTextProperty || change.Property == IconKindProperty)
        {
            _layoutDirty = true;
            UpdateAccessibilityAndToolTip();
            InvalidateMeasure();
            InvalidateVisual();
        }
        else if (change.Property == DetailTextProperty)
        {
            var hasDetail = !string.IsNullOrWhiteSpace(change.GetNewValue<string?>());
            var hadDetail = _hasDetail;
            SetAndRaise(HasDetailProperty, ref _hasDetail, hasDetail);
            UpdateInteractiveCapabilities();

            if (hadDetail && !hasDetail && IsExpanded)
                SetCurrentValue(IsExpandedProperty, false);
            else if (!hadDetail && hasDetail && IsExpanded)
                StartTransition(true);

            _layoutDirty = true;
            UpdateAccessibilityAndToolTip();

            // Live VBR bitrate ticks while collapsed should not force redundant layout/redraw.
            if (_expandProgress > 0d || EffectiveExpanded || string.IsNullOrWhiteSpace(BadgeText))
            {
                InvalidateMeasure();
                InvalidateVisual();
            }
            else if (hadDetail != hasDetail)
            {
                InvalidateVisual();
            }
        }
        else if (change.Property == IsExpandedProperty)
        {
            UpdateAccessibilityAndToolTip();
            StartTransition(EffectiveExpanded);
        }
        else if (change.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled)
        {
            ReleasePointerCapture();
            InvalidateVisual();
        }
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if (_hasDetail) InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hasDetail || _isPressed) InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_showFocusRing)
        {
            _showFocusRing = false;
            InvalidateVisual();
        }

        if (!_hasDetail || !IsEffectivelyEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        _isPressed = true;
        _pressedPointer = e.Pointer;
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!ReferenceEquals(e.Pointer, _pressedPointer) || e.InitialPressMouseButton != MouseButton.Left)
            return;

        // Retire capture before invoking Capture(null) because CaptureLost may run synchronously.
        _pressedPointer = null;
        _isPressed = false;
        e.Pointer.Capture(null);
        e.Handled = true;

        if (_hasDetail && IsEffectivelyEnabled && new Rect(Bounds.Size).Contains(e.GetPosition(this)))
            SetCurrentValue(IsExpandedProperty, !IsExpanded);

        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!ReferenceEquals(e.Pointer, _pressedPointer)) return;
        _pressedPointer = null;
        _isPressed = false;
        InvalidateVisual();
    }

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        var showRing = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        if (_showFocusRing == showRing) return;
        _showFocusRing = showRing;
        InvalidateVisual();
    }

    protected override void OnLostFocus(RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        if (!_showFocusRing) return;
        _showFocusRing = false;
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!IsEffectivelyEnabled || e.Handled || e.KeyModifiers != KeyModifiers.None)
        {
            base.OnKeyDown(e);
            return;
        }

        if (e.Key is Key.Enter or Key.Space)
        {
            if (_hasDetail)
            {
                SetCurrentValue(IsExpandedProperty, !IsExpanded);
                e.Handled = true;
                return;
            }
        }
        else if (e.Key == Key.Escape && IsExpanded)
        {
            SetCurrentValue(IsExpandedProperty, false);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var maxAllowed = double.IsFinite(availableSize.Width)
            ? Math.Clamp(availableSize.Width, 0d, MaxBadgeWidth)
            : MaxBadgeWidth;

        EnsureTextLayout(maxAllowed);

        if (_collapsedWidth <= 0d && _expandedWidth <= 0d)
            return default;

        var width = _collapsedWidth + (_expandedWidth - _collapsedWidth) * _expandProgress;
        width = Math.Clamp(width, 0d, maxAllowed);
        return new Size(width, FixedHeight);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0.5d || bounds.Height <= 0.5d) return;

        var maxAllowed = Math.Clamp(bounds.Width, 0d, MaxBadgeWidth);
        if (_layoutDirty) EnsureTextLayout(Math.Max(maxAllowed, _measuredMaxWidth));

        if (_collapsedText is null && _expandedText is null) return;

        var interactive = _hasDetail && IsEffectivelyEnabled;
        var hovered = interactive && IsPointerOver;
        var pressed = interactive && _isPressed;

        _backdropCache ??= new BackdropCache();
        context.Custom(new AcrylicBackdropOperation(
            bounds,
            _backdropCache,
            InvalidateVisual,
            CornerRadiusValue,
            ComputeFrostedTint(hovered, pressed, _expandProgress),
            ComputeFallbackTint(hovered, pressed, _expandProgress)));

        if (_showFocusRing)
        {
            var focusRect = bounds.Deflate(1d);
            if (focusRect.Width > 0d && focusRect.Height > 0d)
            {
                var focusRadius = Math.Max(0d, CornerRadiusValue - 1d);
                context.DrawRectangle(null, KeyboardFocusPen, focusRect, focusRadius, focusRadius);
            }
        }

        var iconKind = ResolveIconKind(IconKind);
        var iconWidth = GetIconSlotWidth(iconKind);
        var iconGap = IconTextGap + (ExpandedIconTextGap - IconTextGap) * _expandProgress;

        var collapsedStartX = Math.Max(CollapsedHorizontalPadding, (_collapsedWidth - _collapsedContentWidth) * 0.5d);
        var expandedStartX = Math.Max(ExpandedHorizontalPadding, (_expandedWidth - _expandedContentWidth) * 0.5d);
        var naturalWidth = _collapsedWidth + (_expandedWidth - _collapsedWidth) * _expandProgress;
        var extraWidth = Math.Max(0d, bounds.Width - naturalWidth);
        var startX = collapsedStartX + (expandedStartX - collapsedStartX) * _expandProgress + extraWidth * 0.5d;

        // If constrained below the interpolated natural width, anchor cleanly to the left padding.
        if (bounds.Width < naturalWidth - 0.5d)
            startX = CollapsedHorizontalPadding;

        var collapsedOpacity = 1d - SmoothStep(Math.Clamp(_expandProgress / 0.38d, 0d, 1d));
        var expandedOpacity = _hasDetail
            ? SmoothStep(Math.Clamp((_expandProgress - 0.28d) / 0.62d, 0d, 1d))
            : 0d;

        var centerY = bounds.Height * 0.5d;
        var textX = startX + iconWidth + iconGap;

        using (context.PushClip(new RoundedRect(bounds, CornerRadiusValue)))
        {
            var iconBrush = _expandProgress >= 0.5d ? ExpandedInkBrush : CollapsedInkBrush;
            DrawQualityIcon(context, iconKind, startX, centerY, iconBrush);

            if (_collapsedText is not null && collapsedOpacity > 0.005d)
            {
                var textY = (bounds.Height - _collapsedText.Height) * 0.5d;
                if (collapsedOpacity >= 0.995d)
                {
                    context.DrawText(_collapsedText, new Point(textX, textY));
                }
                else
                {
                    using (context.PushOpacity(collapsedOpacity))
                        context.DrawText(_collapsedText, new Point(textX, textY));
                }
            }

            if (_expandedText is not null && expandedOpacity > 0.005d)
            {
                var textY = (bounds.Height - _expandedText.Height) * 0.5d;
                if (expandedOpacity >= 0.995d)
                {
                    context.DrawText(_expandedText, new Point(textX, textY));
                }
                else
                {
                    using (context.PushOpacity(expandedOpacity))
                        context.DrawText(_expandedText, new Point(textX, textY));
                }
            }
        }
    }

    private void UpdateInteractiveCapabilities()
    {
        Focusable = _hasDetail;
        Cursor = _hasDetail ? HandCursor : Cursor.Default;
    }

    private void UpdateAccessibilityAndToolTip()
    {
        var badge = BadgeText?.Trim();
        var detail = DetailText?.Trim();
        var hasBadge = !string.IsNullOrEmpty(badge);
        var hasDetail = !string.IsNullOrEmpty(detail);

        string automationName;
        if (EffectiveExpanded && hasDetail)
            automationName = hasBadge ? $"{badge}，{detail}" : detail!;
        else if (hasBadge)
            automationName = hasDetail ? $"{badge}（{detail}）" : badge!;
        else
            automationName = detail ?? string.Empty;

        if (!string.Equals(AutomationProperties.GetName(this), automationName, StringComparison.Ordinal))
            SetCurrentValue(AutomationProperties.NameProperty, automationName);

        string? tip;
        if (hasDetail)
        {
            tip = EffectiveExpanded
                ? (hasBadge ? badge : detail)
                : (hasBadge ? $"{badge} · {detail}" : detail);
        }
        else
        {
            tip = hasBadge ? badge : null;
        }

        if (!Equals(ToolTip.GetTip(this), tip))
            SetCurrentValue(ToolTip.TipProperty, tip);
    }

    private void EnsureTextLayout(double maxAllowedWidth)
    {
        var clampedMax = Math.Clamp(maxAllowedWidth, 0d, MaxBadgeWidth);
        if (!_layoutDirty && Math.Abs(_measuredMaxWidth - clampedMax) < 0.5d) return;

        _layoutDirty = false;
        _measuredMaxWidth = clampedMax;

        var badge = BadgeText?.Trim();
        var detail = DetailText?.Trim();
        var hasBadge = !string.IsNullOrEmpty(badge);
        var hasDetail = !string.IsNullOrEmpty(detail);

        if (!hasBadge && !hasDetail)
        {
            _collapsedText = null;
            _expandedText = null;
            _collapsedContentWidth = 0d;
            _expandedContentWidth = 0d;
            _collapsedWidth = 0d;
            _expandedWidth = 0d;
            return;
        }

        var iconKind = ResolveIconKind(IconKind);
        var iconWidth = GetIconSlotWidth(iconKind);

        var collapsedTextBudget = Math.Max(1d, clampedMax - CollapsedHorizontalPadding * 2d - iconWidth - IconTextGap);
        var expandedTextBudget = Math.Max(1d, clampedMax - ExpandedHorizontalPadding * 2d - iconWidth - ExpandedIconTextGap);

        var collapsedLabel = hasBadge ? badge! : detail!;
        _collapsedText = CreateFormattedText(collapsedLabel, CollapsedTypeface, CollapsedInkBrush, collapsedTextBudget);
        var collapsedTextWidth = Math.Ceiling(_collapsedText.Width);
        _collapsedContentWidth = iconWidth + IconTextGap + collapsedTextWidth;
        _collapsedWidth = Math.Min(clampedMax, _collapsedContentWidth + CollapsedHorizontalPadding * 2d);

        if (hasDetail)
        {
            _expandedText = CreateFormattedText(detail!, ExpandedTypeface, ExpandedInkBrush, expandedTextBudget);
            var expandedTextWidth = Math.Ceiling(_expandedText.Width);
            _expandedContentWidth = iconWidth + ExpandedIconTextGap + expandedTextWidth;
            var rawExpandedWidth = Math.Min(clampedMax, _expandedContentWidth + ExpandedHorizontalPadding * 2d);
            _expandedWidth = Math.Max(_collapsedWidth, rawExpandedWidth);
        }
        else
        {
            _expandedText = null;
            _expandedContentWidth = _collapsedContentWidth;
            _expandedWidth = _collapsedWidth;
        }
    }

    private static FormattedText CreateFormattedText(
        string text,
        Typeface typeface,
        IBrush brush,
        double maxTextWidth)
    {
        return new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            typeface,
            FontSizeDip,
            brush)
        {
            MaxTextWidth = Math.Max(1d, maxTextWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
    }

    private void StartTransition(bool targetExpanded)
    {
        var target = targetExpanded ? 1d : 0d;
        _toProgress = target;
        _fromProgress = _expandProgress;
        var distance = Math.Abs(_toProgress - _fromProgress);

        if (distance < 0.001d || !_attached || !ShouldAnimate)
        {
            SettleToTarget();
            return;
        }

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null && AnimationFrameSchedulerOverride is null)
        {
            SettleToTarget();
            return;
        }

        var baseDuration = targetExpanded ? ExpandDurationMs : CollapseDurationMs;
        _durationMs = Math.Max(90d, baseDuration * Math.Sqrt(Math.Clamp(distance, 0.05d, 1d)));
        _elapsedMs = 0d;
        _lastFrameTimestamp = null;
        _animating = true;
        var revision = ++_animationRevision;
        ScheduleFrame(topLevel, revision);
    }

    private void ScheduleFrame(TopLevel? topLevel, int revision)
    {
        void OnFrame(TimeSpan timestamp)
        {
            if (!_animating || revision != _animationRevision) return;

            if (_lastFrameTimestamp is { } previous)
                _elapsedMs += Math.Clamp((timestamp - previous).TotalMilliseconds, 0d, MaxFrameDeltaMs);

            _lastFrameTimestamp = timestamp;
            var linear = Math.Clamp(_elapsedMs / _durationMs, 0d, 1d);
            var eased = EaseOutCubic(linear);
            _expandProgress = _fromProgress + (_toProgress - _fromProgress) * eased;

            InvalidateMeasure();
            InvalidateVisual();

            if (linear >= 1d)
            {
                SettleToTarget();
                return;
            }

            if (AnimationFrameSchedulerOverride is not null || topLevel is not null)
                ScheduleFrame(topLevel, revision);
            else
                SettleToTarget();
        }

        if (AnimationFrameSchedulerOverride is { } schedule)
            schedule(OnFrame);
        else if (topLevel is not null)
            topLevel.RequestAnimationFrame(OnFrame);
        else
            SettleToTarget();
    }

    private void SettleToTarget()
    {
        ++_animationRevision;
        _animating = false;
        _lastFrameTimestamp = null;
        _elapsedMs = 0d;
        _expandProgress = EffectiveExpanded ? 1d : 0d;
        _fromProgress = _expandProgress;
        _toProgress = _expandProgress;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void CancelAnimationAndSnap()
    {
        ++_animationRevision;
        _animating = false;
        _lastFrameTimestamp = null;
        _elapsedMs = 0d;
        _expandProgress = EffectiveExpanded ? 1d : 0d;
        _fromProgress = _expandProgress;
        _toProgress = _expandProgress;
    }

    private void OnMotionPreferencesChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnMotionPreferencesChanged(sender, e));
            return;
        }

        if (!ShouldAnimate && _animating)
            SettleToTarget();
    }

    private void ReleasePointerCapture()
    {
        var pointer = _pressedPointer;
        _pressedPointer = null;
        _isPressed = false;
        if (ReferenceEquals(pointer?.Captured, this))
            pointer.Capture(null);
    }

    private void ReleaseBackdropCache()
    {
        var cache = _backdropCache;
        _backdropCache = null;
        cache?.Dispose();
    }

    private static double EaseOutCubic(double t)
    {
        var inv = 1d - t;
        return 1d - inv * inv * inv;
    }

    private static double SmoothStep(double t) => t * t * (3d - 2d * t);

    // Uniform matte frosted veil over the blurred backdrop (no top highlight, no gradient).
    private static SKColor ComputeFrostedTint(bool hovered, bool pressed, double expandProgress)
    {
        var expandAlphaBoost = (int)Math.Round(expandProgress * 10d);
        if (pressed) return new SKColor(84, 86, 96, (byte)Math.Clamp(106 + expandAlphaBoost, 0, 255));
        if (hovered) return new SKColor(114, 116, 126, (byte)Math.Clamp(94 + expandAlphaBoost, 0, 255));
        return new SKColor(100, 102, 112, (byte)Math.Clamp(78 + expandAlphaBoost, 0, 255));
    }

    // Uniform matte frosted fallback when SKSurface sampling is unavailable (e.g. non-Skia headless).
    private static Color ComputeFallbackTint(bool hovered, bool pressed, double expandProgress)
    {
        var expandAlphaBoost = (int)Math.Round(expandProgress * 10d);
        if (pressed) return Color.FromArgb((byte)Math.Clamp(136 + expandAlphaBoost, 0, 255), 68, 70, 82);
        if (hovered) return Color.FromArgb((byte)Math.Clamp(126 + expandAlphaBoost, 0, 255), 88, 90, 104);
        return Color.FromArgb((byte)Math.Clamp(110 + expandAlphaBoost, 0, 255), 74, 76, 88);
    }

    private enum QualityIconType
    {
        Standard,
        Lossless,
        Dolby
    }

    private static QualityIconType ResolveIconKind(string? iconKind)
    {
        var key = iconKind?.Trim();
        if (string.Equals(key, "dolby", StringComparison.OrdinalIgnoreCase))
            return QualityIconType.Dolby;
        if (string.Equals(key, "lossless", StringComparison.OrdinalIgnoreCase))
            return QualityIconType.Lossless;
        return QualityIconType.Standard;
    }

    private static double GetIconSlotWidth(QualityIconType iconType) => iconType switch
    {
        QualityIconType.Dolby => DolbyIconWidth,
        QualityIconType.Lossless => LosslessIconWidth,
        _ => StandardIconWidth
    };

    private static void DrawQualityIcon(
        DrawingContext context,
        QualityIconType iconType,
        double originX,
        double centerY,
        IBrush brush)
    {
        switch (iconType)
        {
            case QualityIconType.Dolby:
            {
                var top = centerY - DolbyIconHeight * 0.5d;
                using (context.PushTransform(Matrix.CreateTranslation(originX, top)))
                    context.DrawGeometry(brush, null, DolbyGeometry);
                break;
            }
            case QualityIconType.Lossless:
            {
                const double barWidth = 1.35d;
                const double barGap = 1.30d;
                const double radius = barWidth * 0.5d;
                ReadOnlySpan<double> heights = [4.0d, 7.6d, 11.4d, 7.6d, 4.0d];
                for (var i = 0; i < heights.Length; i++)
                {
                    var h = heights[i];
                    var x = originX + i * (barWidth + barGap);
                    var y = centerY - h * 0.5d;
                    context.DrawRectangle(brush, null, new Rect(x, y, barWidth, h), radius, radius);
                }
                break;
            }
            default:
            {
                const double barWidth = 1.50d;
                const double barGap = 1.85d;
                const double radius = barWidth * 0.5d;
                const double totalWidth = barWidth * 3d + barGap * 2d;
                var startX = originX + (StandardIconWidth - totalWidth) * 0.5d;
                ReadOnlySpan<double> heights = [5.0d, 9.6d, 5.0d];
                for (var i = 0; i < heights.Length; i++)
                {
                    var h = heights[i];
                    var x = startX + i * (barWidth + barGap);
                    var y = centerY - h * 0.5d;
                    context.DrawRectangle(brush, null, new Rect(x, y, barWidth, h), radius, radius);
                }
                break;
            }
        }
    }

    private static StreamGeometry CreateDolbyGeometry()
    {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        const double r = DolbyIconHeight * 0.5d; // 4.5
        const double spine = 1.6d;

        // Left D (flat spine on left, semicircular outer curve facing right)
        ctx.BeginFigure(new Point(0d, 0d), isFilled: true);
        ctx.LineTo(new Point(spine, 0d));
        ctx.ArcTo(new Point(spine + r, r), new Size(r, r), 0d, isLargeArc: false, SweepDirection.Clockwise);
        ctx.ArcTo(new Point(spine, DolbyIconHeight), new Size(r, r), 0d, isLargeArc: false, SweepDirection.Clockwise);
        ctx.LineTo(new Point(0d, DolbyIconHeight));
        ctx.EndFigure(isClosed: true);

        // Right D (flat spine on right, semicircular outer curve facing left)
        var rightSpine = DolbyIconWidth - spine;
        ctx.BeginFigure(new Point(DolbyIconWidth, 0d), isFilled: true);
        ctx.LineTo(new Point(rightSpine, 0d));
        ctx.ArcTo(new Point(rightSpine - r, r), new Size(r, r), 0d, isLargeArc: false, SweepDirection.CounterClockwise);
        ctx.ArcTo(new Point(rightSpine, DolbyIconHeight), new Size(r, r), 0d, isLargeArc: false, SweepDirection.CounterClockwise);
        ctx.LineTo(new Point(DolbyIconWidth, DolbyIconHeight));
        ctx.EndFigure(isClosed: true);

        return geometry;
    }

    /// <summary>
    /// Reference-counted Skia backdrop blur cache so queued render-thread frames never
    /// touch disposed GPU surfaces during detach or rapid layout animations.
    /// </summary>
    private sealed class BackdropCache : IDisposable
    {
        private readonly object _sync = new();
        private int _references = 1;
        private int _ownerDisposed;
        private SKSurface? _small;
        private SKSurface? _blurred;
        private SKImage? _cachedOutput;
        private SKRectI _footprint;
        private SKRectI _outputDestination;
        private bool _refreshQueued;

        private static SKSurface? CreateScratchSurface(SKSurface source, SKImageInfo info) =>
            (source.Context is { } gpu ? SKSurface.Create(gpu, false, info) : null) ?? SKSurface.Create(info);

        internal void AddReference()
        {
            while (true)
            {
                var references = Volatile.Read(ref _references);
                if (references <= 0) throw new ObjectDisposedException(nameof(BackdropCache));
                if (Interlocked.CompareExchange(ref _references, references + 1, references) == references)
                    return;
            }
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref _references) != 0) return;
            lock (_sync)
            {
                _small?.Dispose();
                _blurred?.Dispose();
                _cachedOutput?.Dispose();
                _small = null;
                _blurred = null;
                _cachedOutput = null;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ownerDisposed, 1) == 0) Release();
        }

        internal void Paint(
            SKSurface surface,
            SKCanvas canvas,
            Rect logicalBounds,
            double cornerRadius,
            float opacity,
            SKColor frostedTint,
            SKColor fallbackTint,
            Action? refresh)
        {
            lock (_sync)
            {
                var rect = SKRect.Create((float)logicalBounds.Width, (float)logicalBounds.Height);
                var matrix = canvas.TotalMatrix;
                var area = SKRectI.Ceiling(matrix.MapRect(rect));
                if (area.Width <= 0 || area.Height <= 0)
                {
                    DrawFallbackFill(canvas, rect, (float)cornerRadius, opacity, fallbackTint);
                    return;
                }

                var dirty = SKRectI.Intersect(area, canvas.DeviceClipBounds);
                if (dirty.IsEmpty) return;

                var hasFullFreshArea = dirty == area && canvas.IsClipRect;
                if (_cachedOutput is null || _footprint != area || hasFullFreshArea)
                {
                    _refreshQueued = false;
                    var blurred = CaptureAndBlur(surface, area, matrix.ScaleX, matrix.ScaleY, out var destination);
                    if (blurred is not null)
                    {
                        _cachedOutput?.Dispose();
                        _cachedOutput = blurred;
                        _footprint = area;
                        _outputDestination = destination;
                    }
                    else if (_footprint != area)
                    {
                        _cachedOutput?.Dispose();
                        _cachedOutput = null;
                    }
                }
                else if (!_refreshQueued && refresh is not null)
                {
                    _refreshQueued = true;
                    Dispatcher.UIThread.Post(refresh, DispatcherPriority.Render);
                }

                using var restore = new SKAutoCanvasRestore(canvas);
                using var rounded = new SKRoundRect(rect, (float)cornerRadius);
                canvas.ClipRoundRect(rounded, SKClipOperation.Intersect, true);

                var clampedOpacity = Math.Clamp(opacity, 0f, 1f);
                if (_cachedOutput is not null)
                {
                    using (new SKAutoCanvasRestore(canvas))
                    {
                        canvas.ResetMatrix();
                        using var imagePaint = new SKPaint
                        {
                            FilterQuality = SKFilterQuality.Low,
                            BlendMode = SKBlendMode.SrcOver,
                            Color = SKColors.White.WithAlpha((byte)Math.Round(clampedOpacity * 255f))
                        };
                        canvas.DrawImage(_cachedOutput, _outputDestination, imagePaint);
                    }

                    using var tintPaint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Fill,
                        Color = ScaleAlpha(frostedTint, clampedOpacity)
                    };
                    canvas.DrawRect(rect, tintPaint);
                }
                else
                {
                    using var fallbackPaint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Fill,
                        Color = ScaleAlpha(fallbackTint, clampedOpacity)
                    };
                    canvas.DrawRect(rect, fallbackPaint);
                }
            }
        }

        private SKImage? CaptureAndBlur(
            SKSurface surface,
            SKRectI area,
            float scaleX,
            float scaleY,
            out SKRectI destination)
        {
            destination = area;
            using var snapshot = surface.Snapshot(area);
            if (snapshot is null || snapshot.Width <= 0 || snapshot.Height <= 0)
                return null;

            if (snapshot.Width != area.Width || snapshot.Height != area.Height)
            {
                destination = SKRectI.Create(
                    Math.Max(0, area.Left),
                    Math.Max(0, area.Top),
                    snapshot.Width,
                    snapshot.Height);
            }

            // Downsample 2x for smooth, lightweight Gaussian blur over compact badge footprints.
            var info = new SKImageInfo(
                Math.Max(1, (snapshot.Width + 1) / 2),
                Math.Max(1, (snapshot.Height + 1) / 2));

            if (_small?.Canvas.DeviceClipBounds.Size != info.Size || _blurred is null)
            {
                _small?.Dispose();
                _blurred?.Dispose();
                _small = CreateScratchSurface(surface, info);
                _blurred = CreateScratchSurface(surface, info);
            }

            if (_small is null || _blurred is null)
                return null;

            using var copyPaint = new SKPaint
            {
                FilterQuality = SKFilterQuality.Low,
                BlendMode = SKBlendMode.Src
            };
            _small.Canvas.DrawImage(snapshot, SKRect.Create(info.Width, info.Height), copyPaint);

            var absScaleX = Math.Max(0.5f, Math.Abs(scaleX));
            var absScaleY = Math.Max(0.5f, Math.Abs(scaleY));
            var sigmaX = BlurSigmaDip * absScaleX * info.Width / snapshot.Width;
            var sigmaY = BlurSigmaDip * absScaleY * info.Height / snapshot.Height;

            using var filter = SKImageFilter.CreateBlur(sigmaX, sigmaY, SKShaderTileMode.Clamp);
            // Clear to transparent so transparent headless surfaces never blacken.
            _blurred.Canvas.Clear(SKColors.Transparent);
            using var blurPaint = new SKPaint
            {
                ImageFilter = filter
            };
            _blurred.Canvas.DrawSurface(_small, 0, 0, blurPaint);
            return _blurred.Snapshot();
        }

        internal static void DrawFallbackFill(
            SKCanvas canvas,
            SKRect rect,
            float cornerRadius,
            float opacity,
            SKColor fallbackTint)
        {
            using var rounded = new SKRoundRect(rect, cornerRadius);
            using var paint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = ScaleAlpha(fallbackTint, Math.Clamp(opacity, 0f, 1f))
            };
            canvas.DrawRoundRect(rounded, paint);
        }

        private static SKColor ScaleAlpha(SKColor color, float opacity) =>
            color.WithAlpha((byte)Math.Round(color.Alpha * Math.Clamp(opacity, 0f, 1f)));
    }

    private sealed class AcrylicBackdropOperation : ICustomDrawOperation
    {
        private readonly BackdropCache _cache;
        private readonly Action? _refresh;
        private readonly double _cornerRadius;
        private readonly SKColor _frostedTint;
        private readonly Color _fallbackColor;
        private bool _disposed;

        internal AcrylicBackdropOperation(
            Rect bounds,
            BackdropCache cache,
            Action? refresh,
            double cornerRadius,
            SKColor frostedTint,
            Color fallbackColor)
        {
            Bounds = bounds;
            _cache = cache;
            _cache.AddReference();
            _refresh = refresh;
            _cornerRadius = cornerRadius;
            _frostedTint = frostedTint;
            _fallbackColor = fallbackColor;
        }

        public Rect Bounds { get; }

        public bool HitTest(Point point) => Bounds.Contains(point);

        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cache.Release();
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (Bounds.Width <= 0d || Bounds.Height <= 0d) return;

            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is ISkiaSharpApiLeaseFeature api)
            {
                using var lease = api.Lease();
                var opacity = (float)lease.CurrentOpacity;
                if (opacity <= 0f) return;

                var fallbackSkColor = new SKColor(_fallbackColor.R, _fallbackColor.G, _fallbackColor.B, _fallbackColor.A);
                if (lease.SkSurface is { } surface)
                {
                    _cache.Paint(
                        surface,
                        lease.SkCanvas,
                        Bounds,
                        _cornerRadius,
                        opacity,
                        _frostedTint,
                        fallbackSkColor,
                        _refresh);
                }
                else
                {
                    var rect = SKRect.Create((float)Bounds.Width, (float)Bounds.Height);
                    BackdropCache.DrawFallbackFill(lease.SkCanvas, rect, (float)_cornerRadius, opacity, fallbackSkColor);
                }
                return;
            }

            // Non-Skia software/headless fallback: clean uniform matte frosted rounded rectangle.
            context.DrawRectangle(
                new ImmutableSolidColorBrush(_fallbackColor),
                null,
                Bounds,
                _cornerRadius,
                _cornerRadius);
        }
    }
}
