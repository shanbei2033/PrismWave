using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using Windows.Foundation;
using Windows.UI;

namespace PrismWave_WinUI.Controls.Lyrics;

public sealed class LyricsLineInvokedEventArgs(int lineIndex) : EventArgs
{
    public int LineIndex { get; } = lineIndex;
}

public sealed class LyricsManualBrowseChangedEventArgs(bool isManualBrowsing) : EventArgs
{
    public bool IsManualBrowsing { get; } = isManualBrowsing;
}

public sealed partial class LyricsStageControl : UserControl
{
    private const float HorizontalPadding = 28f;
    private const float LineGap = 28f;
    private const float MinimumLineHeight = 68f;
    private const float BlurPaddingMultiplier = 3f;
    private const float CrispOverlayOpacity = 0.18f;
    private const float DragThreshold = 5f;
    private static readonly Color TranslationInactiveColor = Color.FromArgb(196, 214, 214, 224);
    private static readonly Color TranslationActiveColor = Color.FromArgb(242, 248, 248, 252);
    private static readonly Color TextShadowColor = Color.FromArgb(72, 0, 0, 0);

    private readonly LyricsSceneController _scene = new();
    private readonly Stopwatch _clock = new();
    private readonly List<LyricsLayoutEntry> _layoutCache = [];
    private IReadOnlyList<LyricLineModel> _lyrics = Array.Empty<LyricLineModel>();
    private double _lyricFontSize = LyricsSceneController.CurrentFontSize;
    private CanvasSolidColorBrush? _baseBrush;
    private CanvasSolidColorBrush? _highlightBrush;
    private CanvasSolidColorBrush? _partialBrush;
    private CanvasSolidColorBrush? _shadowBrush;
    private bool _resourcesReady;
    private bool _renderingSubscribed;
    private bool _isDragging;
    private bool _dragExceededThreshold;
    private uint _capturedPointerId;
    private Point _pointerPressedAt;
    private Point _lastPointerPosition;
    private int _lastAccessibleLine = -1;

    public LyricsStageControl()
    {
        InitializeComponent();
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        Loaded += LyricsStageControl_Loaded;
        Unloaded += LyricsStageControl_Unloaded;
    }

    public event EventHandler<LyricsLineInvokedEventArgs>? LyricInvoked;
    public event EventHandler<LyricsManualBrowseChangedEventArgs>? ManualBrowseChanged;

    public bool IsManualBrowsing => _scene.IsManualBrowsing;

    public double LyricFontSize
    {
        get => _lyricFontSize;
        set
        {
            var normalized = LyricsDisplayDefaults.NormalizeFontSize(value);
            if (Math.Abs(_lyricFontSize - normalized) < 0.01)
            {
                return;
            }

            _lyricFontSize = normalized;
            RebuildLayoutCache();
            StageCanvas.Invalidate();
        }
    }

    internal static float ComputeTranslationFontSize(double primaryFontSize) =>
        (float)Math.Clamp(Math.Round(primaryFontSize * 0.54), 16d, 34d);

    internal string AccessibleLyricText =>
        _scene.ActiveIndex >= 0 && _scene.ActiveIndex < _lyrics.Count
            ? _lyrics[_scene.ActiveIndex].Text
            : string.Empty;

    public void SetLyrics(IReadOnlyList<LyricLineModel> lyrics, int revision)
    {
        _lyrics = lyrics ?? Array.Empty<LyricLineModel>();
        _scene.SetLyrics(_lyrics, revision);
        RebuildLayoutCache();
        UpdateAccessibleLine();
        StageCanvas.Invalidate();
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
            ActualHeight);
        UpdateAccessibleLine();
        EnsureRenderingSubscription();
        StageCanvas.Invalidate();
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
        _scene.EndManualBrowse(_clock.Elapsed.TotalSeconds, ActualHeight);
        ManualBrowseChanged?.Invoke(this, new LyricsManualBrowseChangedEventArgs(false));
        EnsureRenderingSubscription();
        StageCanvas.Invalidate();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new LyricsStageAutomationPeer(this);

    private void LyricsStageControl_Loaded(object sender, RoutedEventArgs e)
    {
        EnsureClockStarted();
        if (StageCanvas.ReadyToDraw)
        {
            EnsureDeviceResources(StageCanvas);
            RebuildLayoutCache();
        }

        EnsureRenderingSubscription();
        StageCanvas.Invalidate();
    }

    private void LyricsStageControl_Unloaded(object sender, RoutedEventArgs e)
    {
        StopRenderingSubscription();
        _clock.Reset();
        _isDragging = false;
        _capturedPointerId = 0;
        DisposeLayoutCache();
        DisposeBrushes();
        _resourcesReady = false;
    }

    private void StageCanvas_CreateResources(CanvasControl sender, CanvasCreateResourcesEventArgs args)
    {
        DisposeBrushes();
        EnsureDeviceResources(sender);
        RebuildLayoutCache();
    }

    private void EnsureDeviceResources(CanvasControl resourceCreator)
    {
        if (_baseBrush is not null && _highlightBrush is not null && _partialBrush is not null && _shadowBrush is not null)
        {
            _resourcesReady = true;
            return;
        }

        DisposeBrushes();
        _baseBrush = new CanvasSolidColorBrush(resourceCreator, Color.FromArgb(255, 136, 136, 136));
        _highlightBrush = new CanvasSolidColorBrush(resourceCreator, Microsoft.UI.Colors.White);
        _partialBrush = new CanvasSolidColorBrush(resourceCreator, Microsoft.UI.Colors.White);
        _shadowBrush = new CanvasSolidColorBrush(resourceCreator, TextShadowColor);
        _resourcesReady = true;
    }

    private void StageCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) >= 0.5)
        {
            RebuildLayoutCache();
        }

        StageCanvas.Invalidate();
    }

    private void CompositionTarget_Rendering(object? sender, object e)
    {
        if (!IsLoaded)
        {
            StopRenderingSubscription();
            return;
        }

        _scene.Advance(_clock.Elapsed.TotalSeconds, ActualHeight);
        UpdateAccessibleLine();
        StageCanvas.Invalidate();
        if (!_scene.NeedsFrames)
        {
            StopRenderingSubscription();
        }
    }

    private void StageCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!_resourcesReady || _layoutCache.Count == 0)
        {
            return;
        }

        var viewportWidth = Math.Max(1, (float)sender.ActualWidth);
        var viewportHeight = Math.Max(1, (float)sender.ActualHeight);
        var drawingSession = args.DrawingSession;
        for (var index = 0; index < _layoutCache.Count; index++)
        {
            var bounds = _scene.GetLineBounds(index);
            var centerY = (viewportHeight / 2) + (float)(bounds.Center - _scene.ScrollOffset);
            var visual = _scene.GetLineVisualState(index);
            var visibleHalfHeight = (float)(bounds.Height * visual.Scale / 2) + 32;
            if (centerY + visibleHalfHeight < 0 || centerY - visibleHalfHeight > viewportHeight)
            {
                continue;
            }

            DrawLine(
                sender,
                drawingSession,
                _layoutCache[index],
                visual,
                viewportWidth,
                centerY);
        }
    }

    private void DrawLine(
        CanvasControl sender,
        CanvasDrawingSession drawingSession,
        LyricsLayoutEntry entry,
        LyricsLineVisualState visual,
        float viewportWidth,
        float centerY)
    {
        if (_baseBrush is null || _highlightBrush is null || _partialBrush is null)
        {
            return;
        }

        var x = HorizontalPadding;
        var y = centerY - ((float)entry.Height / 2);
        var originalTransform = drawingSession.Transform;
        drawingSession.Transform = Matrix3x2.CreateScale(
            (float)visual.Scale,
            new Vector2(viewportWidth / 2, centerY)) * originalTransform;
        try
        {
            using var opacityLayer = drawingSession.CreateLayer((float)visual.Opacity);
            var translationColor = InterpolateColor(
                TranslationInactiveColor,
                TranslationActiveColor,
                visual.Activation);
            if (visual.BlurAmount <= 0.01)
            {
                if (entry.Text.Length > 0 && _shadowBrush is not null)
                {
                    entry.Layout.SetBrush(0, entry.Text.Length, _shadowBrush);
                    drawingSession.DrawTextLayout(entry.Layout, x, y + 1.5f, TextShadowColor);
                }

                ResetAndApplyKaraokeBrushes(entry, visual);
                drawingSession.DrawTextLayout(entry.Layout, x, y, Color.FromArgb(255, 136, 136, 136));
                if (entry.TranslationLayout is { } translationLayout)
                {
                    drawingSession.DrawTextLayout(translationLayout, x, y + entry.TranslationOffsetY + 1.0f, TextShadowColor);
                    drawingSession.DrawTextLayout(translationLayout, x, y + entry.TranslationOffsetY, translationColor);
                }

                return;
            }

            ResetAndApplyKaraokeBrushes(entry, visual);

            CanvasCommandList? dynamicCommandList = null;
            var effectSource = entry.StaticCommandList;
            if (visual.KaraokeProgress > 0 || visual.Activation > 0.001)
            {
                dynamicCommandList = new CanvasCommandList(sender);
                using var commandSession = dynamicCommandList.CreateDrawingSession();
                commandSession.Clear(Microsoft.UI.Colors.Transparent);
                commandSession.DrawTextLayout(entry.Layout, 0, 0, Color.FromArgb(255, 136, 136, 136));
                if (entry.TranslationLayout is { } dynamicTranslation)
                {
                    commandSession.DrawTextLayout(dynamicTranslation, 0, entry.TranslationOffsetY, translationColor);
                }

                effectSource = dynamicCommandList;
            }

            try
            {
                using var blur = new GaussianBlurEffect
                {
                    Source = effectSource,
                    BlurAmount = (float)visual.BlurAmount,
                    BorderMode = EffectBorderMode.Soft,
                    Optimization = EffectOptimization.Balanced
                };
                var layoutBounds = entry.Layout.LayoutBounds;
                if (entry.TranslationLayout is { } boundsTranslation)
                {
                    var transBounds = boundsTranslation.LayoutBounds;
                    var left = Math.Min(layoutBounds.Left, transBounds.Left);
                    var top = Math.Min(layoutBounds.Top, transBounds.Top + entry.TranslationOffsetY);
                    var right = Math.Max(layoutBounds.Right, transBounds.Right);
                    var bottom = Math.Max(layoutBounds.Bottom, transBounds.Bottom + entry.TranslationOffsetY);
                    layoutBounds = new Rect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
                }

                var padding = visual.BlurAmount * BlurPaddingMultiplier;
                using var crop = new CropEffect
                {
                    Source = blur,
                    SourceRectangle = new Rect(
                        Math.Max(0, layoutBounds.X - padding),
                        Math.Max(0, layoutBounds.Y - padding),
                        Math.Max(1, layoutBounds.Width + (padding * 2)),
                        Math.Max(1, layoutBounds.Height + (padding * 2))),
                    BorderMode = EffectBorderMode.Soft
                };
                drawingSession.DrawImage(crop, x, y);
                drawingSession.DrawTextLayout(
                    entry.Layout,
                    x,
                    y,
                    ApplyOpacity(Color.FromArgb(255, 136, 136, 136), CrispOverlayOpacity));
                if (entry.TranslationLayout is { } crispTranslation)
                {
                    drawingSession.DrawTextLayout(
                        crispTranslation,
                        x,
                        y + entry.TranslationOffsetY,
                        ApplyOpacity(translationColor, CrispOverlayOpacity));
                }
            }
            finally
            {
                dynamicCommandList?.Dispose();
            }
        }
        finally
        {
            drawingSession.Transform = originalTransform;
        }
    }

    private void ResetAndApplyKaraokeBrushes(
        LyricsLayoutEntry entry,
        LyricsLineVisualState visual)
    {
        if (_baseBrush is null || _highlightBrush is null || _partialBrush is null || entry.Text.Length == 0)
        {
            return;
        }

        entry.Layout.SetBrush(0, entry.Text.Length, _baseBrush);
        if (entry.PaintableIndexes.Length == 0 || visual.KaraokeProgress <= 0 || visual.Activation <= 0)
        {
            return;
        }

        var highlightColor = InterpolateColor(
            Color.FromArgb(255, 136, 136, 136),
            Microsoft.UI.Colors.White,
            visual.Activation);
        _highlightBrush.Color = highlightColor;
        var exactProgress = Math.Clamp(visual.KaraokeProgress, 0, 1) * entry.PaintableIndexes.Length;
        var completed = Math.Min(entry.PaintableIndexes.Length, (int)Math.Floor(exactProgress));
        for (var index = 0; index < completed; index++)
        {
            entry.Layout.SetBrush(entry.PaintableIndexes[index], 1, _highlightBrush);
        }

        if (completed >= entry.PaintableIndexes.Length)
        {
            return;
        }

        var partial = exactProgress - completed;
        if (partial <= 0)
        {
            return;
        }

        _partialBrush.Color = InterpolateColor(
            Color.FromArgb(255, 136, 136, 136),
            highlightColor,
            partial);
        entry.Layout.SetBrush(entry.PaintableIndexes[completed], 1, _partialBrush);
    }

    private void RebuildLayoutCache()
    {
        if (!_resourcesReady || !IsLoaded || StageCanvas.ActualWidth <= 0)
        {
            return;
        }

        DisposeLayoutCache();
        var layoutWidth = Math.Max(1, (float)StageCanvas.ActualWidth - (HorizontalPadding * 2));
        var primaryFontSize = _lyricFontSize > 0 ? _lyricFontSize : LyricsSceneController.CurrentFontSize;
        using var format = new CanvasTextFormat
        {
            FontFamily = "Segoe UI Variable Display",
            FontSize = (float)primaryFontSize,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Top,
            WordWrapping = CanvasWordWrapping.Wrap
        };
        using var translationFormat = new CanvasTextFormat
        {
            FontFamily = "Segoe UI Variable Display",
            FontSize = ComputeTranslationFontSize(primaryFontSize),
            FontWeight = FontWeights.Medium,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
            VerticalAlignment = CanvasVerticalAlignment.Top,
            WordWrapping = CanvasWordWrapping.Wrap
        };
        var heights = new double[_lyrics.Count];
        for (var index = 0; index < _lyrics.Count; index++)
        {
            var line = _lyrics[index];
            var text = line.Text ?? string.Empty;
            var layout = new CanvasTextLayout(StageCanvas, text, format, layoutWidth, 4096);
            var contentHeight = layout.LineMetrics.Sum(metric => (double)metric.Height);
            CanvasTextLayout? translationLayout = null;
            float translationOffsetY = 0;
            if (line.HasTranslation)
            {
                var translation = line.Translation!.Trim();
                if (translation.Length > 0)
                {
                    translationLayout = new CanvasTextLayout(StageCanvas, translation, translationFormat, layoutWidth, 4096);
                    var gap = Math.Max(4d, Math.Round(primaryFontSize * 0.10));
                    translationOffsetY = (float)(contentHeight + gap);
                    contentHeight = translationOffsetY + translationLayout.LineMetrics.Sum(metric => (double)metric.Height);
                }
            }

            var height = Math.Max(MinimumLineHeight, contentHeight + 16);
            var staticCommandList = new CanvasCommandList(StageCanvas);
            using (var staticSession = staticCommandList.CreateDrawingSession())
            {
                staticSession.Clear(Microsoft.UI.Colors.Transparent);
                staticSession.DrawTextLayout(layout, 0, 0, Color.FromArgb(255, 136, 136, 136));
                if (translationLayout is not null)
                {
                    staticSession.DrawTextLayout(translationLayout, 0, translationOffsetY, TranslationInactiveColor);
                }
            }
            heights[index] = height;
            _layoutCache.Add(new LyricsLayoutEntry(
                text,
                layout,
                translationLayout,
                translationOffsetY,
                staticCommandList,
                height,
                text.Select((character, characterIndex) => (character, characterIndex))
                    .Where(item => !char.IsWhiteSpace(item.character))
                    .Select(item => item.characterIndex)
                    .ToArray()));
        }

        _scene.SetLineMetrics(heights, LineGap);
        StageCanvas.Invalidate();
    }

    private void StageCanvas_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(StageCanvas).Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        _scene.ScrollBy(-delta * 0.35, ActualHeight);
        NotifyManualBrowseInteraction();
        StageCanvas.Invalidate();
        e.Handled = true;
    }

    private void StageCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(StageCanvas);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _capturedPointerId = e.Pointer.PointerId;
        _pointerPressedAt = point.Position;
        _lastPointerPosition = point.Position;
        _dragExceededThreshold = false;
        _isDragging = StageCanvas.CapturePointer(e.Pointer);
    }

    private void StageCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging || e.Pointer.PointerId != _capturedPointerId)
        {
            return;
        }

        var position = e.GetCurrentPoint(StageCanvas).Position;
        if (!_dragExceededThreshold && Distance(position, _pointerPressedAt) >= DragThreshold)
        {
            _dragExceededThreshold = true;
        }

        if (_dragExceededThreshold)
        {
            _scene.ScrollBy(_lastPointerPosition.Y - position.Y, ActualHeight);
            NotifyManualBrowseInteraction();
            StageCanvas.Invalidate();
        }

        _lastPointerPosition = position;
        e.Handled = _dragExceededThreshold;
    }

    private void StageCanvas_PointerReleased(object sender, PointerRoutedEventArgs e) =>
        ReleasePointer(e);

    private void StageCanvas_PointerCanceled(object sender, PointerRoutedEventArgs e) =>
        ReleasePointer(e);

    private void StageCanvas_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_scene.IsManualBrowsing)
        {
            ManualBrowseChanged?.Invoke(this, new LyricsManualBrowseChangedEventArgs(true));
        }
    }

    private void StageCanvas_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (_dragExceededThreshold)
        {
            _dragExceededThreshold = false;
            return;
        }

        var position = e.GetPosition(StageCanvas);
        var lineIndex = _scene.HitTest(position.Y, ActualHeight);
        if (lineIndex >= 0)
        {
            LyricInvoked?.Invoke(this, new LyricsLineInvokedEventArgs(lineIndex));
            e.Handled = true;
        }
    }

    private void ReleasePointer(PointerRoutedEventArgs e)
    {
        if (!_isDragging || e.Pointer.PointerId != _capturedPointerId)
        {
            return;
        }

        StageCanvas.ReleasePointerCapture(e.Pointer);
        _isDragging = false;
        _capturedPointerId = 0;
        if (_scene.IsManualBrowsing)
        {
            NotifyManualBrowseInteraction();
        }
    }

    private void BeginManualBrowse()
    {
        _scene.BeginManualBrowse();
        NotifyManualBrowseInteraction();
        StageCanvas.Invalidate();
    }

    private void NotifyManualBrowseInteraction() =>
        ManualBrowseChanged?.Invoke(this, new LyricsManualBrowseChangedEventArgs(true));

    private void EnsureRenderingSubscription()
    {
        if (_renderingSubscribed || !IsLoaded || !_scene.NeedsFrames)
        {
            return;
        }

        CompositionTarget.Rendering += CompositionTarget_Rendering;
        _renderingSubscribed = true;
    }

    private void StopRenderingSubscription()
    {
        if (!_renderingSubscribed)
        {
            return;
        }

        CompositionTarget.Rendering -= CompositionTarget_Rendering;
        _renderingSubscribed = false;
    }

    private void EnsureClockStarted()
    {
        if (!_clock.IsRunning)
        {
            _clock.Start();
        }
    }

    private void UpdateAccessibleLine()
    {
        if (_lastAccessibleLine == _scene.ActiveIndex)
        {
            return;
        }

        _lastAccessibleLine = _scene.ActiveIndex;
        AutomationProperties.SetName(this, AccessibleLyricText);
        FrameworkElementAutomationPeer.FromElement(this)?.RaiseAutomationEvent(
            AutomationEvents.LiveRegionChanged);
    }

    private void DisposeLayoutCache()
    {
        foreach (var entry in _layoutCache)
        {
            entry.Dispose();
        }

        _layoutCache.Clear();
    }

    private void DisposeBrushes()
    {
        _baseBrush?.Dispose();
        _highlightBrush?.Dispose();
        _partialBrush?.Dispose();
        _shadowBrush?.Dispose();
        _baseBrush = null;
        _highlightBrush = null;
        _partialBrush = null;
        _shadowBrush = null;
    }

    private static double Distance(Point first, Point second)
    {
        var x = first.X - second.X;
        var y = first.Y - second.Y;
        return Math.Sqrt((x * x) + (y * y));
    }

    private static Color InterpolateColor(Color from, Color to, double progress)
    {
        var amount = Math.Clamp(progress, 0, 1);
        return Color.FromArgb(
            (byte)(from.A + ((to.A - from.A) * amount)),
            (byte)(from.R + ((to.R - from.R) * amount)),
            (byte)(from.G + ((to.G - from.G) * amount)),
            (byte)(from.B + ((to.B - from.B) * amount)));
    }

    private static Color ApplyOpacity(Color color, float opacity) => Color.FromArgb(
        (byte)Math.Round(color.A * Math.Clamp(opacity, 0, 1)),
        color.R,
        color.G,
        color.B);

    private sealed class LyricsLayoutEntry(
        string text,
        CanvasTextLayout layout,
        CanvasTextLayout? translationLayout,
        float translationOffsetY,
        CanvasCommandList staticCommandList,
        double height,
        int[] paintableIndexes) : IDisposable
    {
        public string Text { get; } = text;
        public CanvasTextLayout Layout { get; } = layout;
        public CanvasTextLayout? TranslationLayout { get; } = translationLayout;
        public float TranslationOffsetY { get; } = translationOffsetY;
        public CanvasCommandList StaticCommandList { get; } = staticCommandList;
        public double Height { get; } = height;
        public int[] PaintableIndexes { get; } = paintableIndexes;

        public void Dispose()
        {
            StaticCommandList.Dispose();
            TranslationLayout?.Dispose();
            Layout.Dispose();
        }
    }

    private sealed class LyricsStageAutomationPeer(LyricsStageControl owner)
        : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetNameCore() => owner.AccessibleLyricText;

        protected override AutomationControlType GetAutomationControlTypeCore() =>
            AutomationControlType.Text;

        protected override string GetLocalizedControlTypeCore() => "lyrics";
    }
}
