using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace PrismWave.Avalonia.Controls.Lyrics;

/// <summary>
/// 单行歌词渲染器：持有该行的 base/highlight FormattedText，绘制当前行内容与卡拉OK揭示。
/// 由 LyricsStage 持有为子视觉并逐帧定位。
/// 非活动行在换行和手动浏览时，在缓存的高斯模糊位图与清晰文字之间交叉淡化。
/// IsHitTestVisible 恒为 false，指针交互统一由 LyricsStage 处理。
/// </summary>
public sealed class LyricsLinePresenter : Control
{
    // 相邻行的场景模糊量为 1，远行为 1.9。两者在稳态都只显示模糊层。
    private const double MaxBlurAmount = 1.0;
    private const double BlurSigma = 1.9;

    /// <summary>模糊位图外扩边距（≥3σ≈6），避免高斯尾部被位图边缘截断发暗。</summary>
    private const int BlurPadding = 8;
    private const int EdgePadding = 18;
    private const double EdgeSigma = 5.5;

    private FormattedText? _baseText;
    private FormattedText? _highlightText;
    private Func<FormattedText>? _highlightFactory;
    private FormattedText? _translationText;
    private double _translationTop;
    private string? _translation;
    private readonly MatrixTransform _transform = new();
    private WriteableBitmap? _blurredBitmap;
    private WriteableBitmap? _edgeBitmap;
    private WriteableBitmap? _translationEdgeBitmap;
    private Rect _edgeViewport;
    private double _inkOpacity = 1;
    private double _blurMix;
    private double _karaokeProgress;
    private double _activation;
    private double _horizontalOffset;
    private double _translationHorizontalOffset;
    private string _text = string.Empty;
    private LyricsKaraokeReveal? _karaokeReveal;
    private DrawingGroup? _baseDrawing;
    private DrawingGroup? _highlightDrawing;
    private DrawingGroup? _translationDrawing;
    private bool _hasAppliedState;
    private double _lastTop, _lastScale, _lastOpacity, _lastBlurAmount, _lastKaraoke, _lastActivation, _lastHorizontalOffset, _lastTranslationHorizontalOffset, _lastBrowseClarity;
    private Rect _lastStageViewport;

    /// <summary>行盒高度（含行距余量与可选双语译文高度），由布局缓存提供。</summary>
    public double LineHeight { get; private set; }

    /// <summary>是否包含双语译文行。</summary>
    public bool HasTranslation => _translationText is not null;

    /// <summary>当前行的译文文本（若无则为 null）。</summary>
    public string? TranslationText => _translation;

    /// <summary>译文行相对主歌词顶部的纵向偏移（DIP）。</summary>
    public double TranslationTop => _translationTop;

    public LyricsLinePresenter()
    {
        IsHitTestVisible = false;
        // Avalonia 的 RenderTransformOrigin 默认是元素中心（与 WPF 的 (0,0) 不同）；
        // 不显式归零时，矩阵会在缩放外叠加 (中心 × (1-scale)) 的平移，非活动行整体右下漂移、与活动行重叠。
        RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute);
        RenderTransform = _transform;
    }

    public void SetContent(FormattedText baseText, FormattedText highlightText, double lineHeight, string text) =>
        SetContent(baseText, highlightText, lineHeight, text, translationText: null, translationTop: 0, translation: null);

    public void SetContent(
        FormattedText baseText,
        FormattedText highlightText,
        double lineHeight,
        string text,
        FormattedText? translationText,
        double translationTop,
        string? translation)
    {
        _text = text;
        _hasAppliedState = false;
        ReleaseDrawings();
        _baseText = baseText;
        _highlightText = highlightText;
        _highlightFactory = null;
        _translationText = translationText;
        _translationTop = translationText is null ? 0 : Math.Max(0, translationTop);
        _translation = translationText is null ? null : translation;
        LineHeight = lineHeight;
        ReleaseBlurredBitmap();
        InvalidateVisual();
    }

    internal void SetContent(FormattedText baseText, Func<FormattedText> highlightFactory, double lineHeight, string text) =>
        SetContent(baseText, highlightFactory, lineHeight, text, translationText: null, translationTop: 0, translation: null);

    internal void SetContent(
        FormattedText baseText,
        Func<FormattedText> highlightFactory,
        double lineHeight,
        string text,
        FormattedText? translationText,
        double translationTop,
        string? translation)
    {
        _text = text;
        _hasAppliedState = false;
        ReleaseDrawings();
        _baseText = baseText;
        _highlightText = null;
        _highlightFactory = highlightFactory;
        _translationText = translationText;
        _translationTop = translationText is null ? 0 : Math.Max(0, translationTop);
        _translation = translationText is null ? null : translation;
        LineHeight = lineHeight;
        ReleaseBlurredBitmap();
        InvalidateMeasure();
        InvalidateVisual();
    }

    internal void ClearContent()
    {
        _hasAppliedState = false;
        _baseText = null;
        _highlightText = null;
        _highlightFactory = null;
        _translationText = null;
        _translationTop = 0;
        _translation = null;
        ReleaseDrawings();
        _text = string.Empty;
        ReleaseBlurredBitmap();
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && !IsVisible)
        {
            _hasAppliedState = false;
            ReleaseBlurredBitmap();
            ReleaseDrawings();
            if (_highlightFactory is not null) _highlightText = null;
        }
    }

    /// <summary>逐帧应用视觉状态。blurAmount>0.02 时启用模糊位图混合（当前行 blurAmount=0 保持锐利）。</summary>
    public void ApplyState(
        double top,
        double scale,
        double opacity,
        double blurAmount,
        double karaokeProgress,
        double activation,
        double horizontalOffset = 0,
        Rect viewport = default,
        double browseClarity = 0,
        double translationHorizontalOffset = 0)
    {
        if (_hasAppliedState
            && _lastTop == top
            && _lastScale == scale
            && _lastOpacity == opacity
            && _lastBlurAmount == blurAmount
            && _lastKaraoke == karaokeProgress
            && _lastActivation == activation
            && _lastHorizontalOffset == horizontalOffset
            && _lastTranslationHorizontalOffset == translationHorizontalOffset
            && _lastStageViewport == viewport
            && _lastBrowseClarity == browseClarity)
        {
            return;
        }

        _hasAppliedState = true;
        _lastTop = top;
        _lastScale = scale;
        _lastOpacity = opacity;
        _lastBlurAmount = blurAmount;
        _lastKaraoke = karaokeProgress;
        _lastActivation = activation;
        _lastHorizontalOffset = horizontalOffset;
        _lastTranslationHorizontalOffset = translationHorizontalOffset;
        _lastStageViewport = viewport;
        _lastBrowseClarity = browseClarity;

        // Avalonia Matrix 为行向量约定（p' = p*M1*M2，M1 先作用），关于锚点 (0, LineHeight/2) 缩放：
        // T(0,-a) × S × T(0,+a)，再并上位移。顺序写反会把内容拉向原点。
        var anchorY = LineHeight / 2;
        var matrix = Matrix.CreateTranslation(0, -anchorY)
            * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(0, anchorY + top);
        if (_transform.Matrix != matrix) _transform.Matrix = matrix;
        var previousBlur = _blurMix;
        var contentChanged = false;
        // Fade near and distant rows together without changing the viewport's edge blur.
        _blurMix = Math.Clamp(blurAmount / MaxBlurAmount, 0, 1) * (1 - browseClarity);
        if (_blurMix > 0.02 && _blurredBitmap is null && _baseText is not null)
        {
            _blurredBitmap = BuildCombinedBlurredBitmap(_baseText, _translationText, _translationTop, BlurSigma, BlurPadding);
            contentChanged = true;
        }

        contentChanged |= previousBlur != _blurMix || _karaokeProgress != karaokeProgress || _activation != activation;
        _karaokeProgress = karaokeProgress;
        contentChanged |= _horizontalOffset != horizontalOffset || _translationHorizontalOffset != translationHorizontalOffset;
        _horizontalOffset = horizontalOffset;
        _translationHorizontalOffset = translationHorizontalOffset;
        _activation = activation;
        var local = EdgeViewport(viewport);
        // Skia also applies inherited opacity to the mask. Apply row opacity to ink only.
        var inkOpacity = local.Width > 0 ? opacity : 1;
        var visualOpacity = local.Width > 0 ? 1 : opacity;
        if (Opacity != visualOpacity) Opacity = visualOpacity;
        contentChanged |= _edgeViewport != local || _inkOpacity != inkOpacity;
        _edgeViewport = local;
        _inkOpacity = inkOpacity;
        if (contentChanged) InvalidateVisual();
    }

    private Rect EdgeViewport(Rect viewport)
    {
        // Map the fixed stage back into the existing presenter's local coordinates.
        // Only the mask moves here; RenderTransform remains the sole owner of line placement.
        if (viewport.Width <= 0 || _baseText is not { } text) return default;
        var bounds = viewport.TransformToAABB(_transform.Matrix.Invert());
        var primaryHeight = _translationText is null ? LineHeight : Math.Max(text.Height, _translationTop);
        var ink = new Rect(-_horizontalOffset, 0, text.Width, primaryHeight).Inflate(EdgePadding);
        if (_translationText is { } translation)
        {
            ink = ink.Union(new Rect(-_translationHorizontalOffset, _translationTop, translation.Width, translation.Height).Inflate(EdgePadding));
        }

        var mask = LyricsEdgeFade.MaskBounds(bounds, ink, _horizontalOffset);
        if (mask.Width <= 0)
        {
            ReleaseEdgeBitmap();
            return default;
        }

        _edgeBitmap ??= BuildBlurredBitmap(text, primaryHeight, EdgeSigma, EdgePadding);
        if (_translationText is { } secondary)
        {
            _translationEdgeBitmap ??= BuildBlurredBitmap(secondary, secondary.Height, EdgeSigma, EdgePadding);
        }

        return mask;
    }

    private void ReleaseEdgeBitmap()
    {
        _edgeBitmap?.Dispose();
        _edgeBitmap = null;
        _translationEdgeBitmap?.Dispose();
        _translationEdgeBitmap = null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = _baseText is null
            ? 0
            : Math.Max(_baseText.Width, Math.Max(_highlightText?.Width ?? 0, _translationText?.Width ?? 0));
        return new Size(width, LineHeight);
    }

    public override void Render(DrawingContext context)
    {
        if (_baseText is null)
        {
            return;
        }

        if (_edgeViewport.Width > 0 && _edgeBitmap is { } edge)
        {
            var ink = new Rect(-EdgePadding - _horizontalOffset, -EdgePadding,
                edge.PixelSize.Width, edge.PixelSize.Height);
            var combinedInk = ink;
            Rect transInk = default;
            if (_translationEdgeBitmap is { } transEdge)
            {
                transInk = new Rect(-EdgePadding - _translationHorizontalOffset, _translationTop - EdgePadding,
                    transEdge.PixelSize.Width, transEdge.PixelSize.Height);
                combinedInk = combinedInk.Union(transInk);
            }

            using var clip = context.PushClip(combinedInk.Intersect(_edgeViewport));
            var pushInk = _inkOpacity < 0.999;
            using (context.PushOpacityMask(LyricsEdgeFade.BlurMask, _edgeViewport))
            using (pushInk ? context.PushOpacity(_inkOpacity) : default)
            {
                context.DrawImage(edge, ink);
                if (_translationEdgeBitmap is { } transEdgeDraw)
                {
                    using var transOpacity = context.PushOpacity(GetTranslationOpacity());
                    context.DrawImage(transEdgeDraw, transInk);
                }
            }

            using (context.PushOpacityMask(LyricsEdgeFade.NormalMask, _edgeViewport))
            using (pushInk ? context.PushOpacity(_inkOpacity) : default)
                DrawLine(context);
            return;
        }
        DrawLine(context);
    }

    private void DrawLine(DrawingContext context)
    {
        if (_blurMix <= 0.02)
        {
            DrawSharp(context, 1);
        }
        else
        {
            // 过渡期交叉淡化：清晰层透明度按平方衰减，让锐利残影快速消隐，
            // 避免"清晰字核+雾晕"叠加产生运动模糊观感；稳态非活动行 mix=1 时无清晰层。
            if (_blurMix < 0.999)
            {
                var sharpResidue = 1 - _blurMix;
                DrawSharp(context, sharpResidue * sharpResidue);
            }

            if (_blurredBitmap is { } blurred)
            {
                // 位图为 96 DPI、1px=1DIP，按像素尺寸 1:1 blit，与清晰文本精确对位
                using var horizontal = _horizontalOffset != 0
                    ? context.PushTransform(Matrix.CreateTranslation(-_horizontalOffset, 0))
                    : default;
                using var opacityPush = context.PushOpacity(_blurMix);
                context.DrawImage(blurred, new Rect(
                    -BlurPadding,
                    -BlurPadding,
                    blurred.PixelSize.Width,
                    blurred.PixelSize.Height));
            }
        }
    }

    private void DrawSharp(DrawingContext context, double opacity)
    {
        if (_baseText is null) return;
        using var opacityPush = opacity < 0.999 ? context.PushOpacity(opacity) : default;
        using (var primaryOffset = _horizontalOffset != 0
            ? context.PushTransform(Matrix.CreateTranslation(-_horizontalOffset, 0))
            : default)
        {
            (_baseDrawing ??= RecordText(_baseText)).Draw(context);
            if (_karaokeProgress > 0 && _activation > 0.001)
                _highlightText ??= _highlightFactory?.Invoke();
            if (_highlightText is not null && _karaokeProgress > 0 && _activation > 0.001)
            {
                using var highlightPush = context.PushOpacity(Math.Clamp(_activation, 0, 1));
                var highlight = _highlightDrawing ??= RecordText(_highlightText);
                if (_karaokeProgress >= 1)
                {
                    highlight.Draw(context);
                }
                else
                {
                    _karaokeReveal ??= new LyricsKaraokeReveal(_text, _baseText);
                    var reveal = _karaokeReveal.Resolve(_karaokeProgress);
                    if (reveal.Completed is { } completed)
                    {
                        using var prefixClip = context.PushGeometryClip(completed);
                        highlight.Draw(context);
                    }
                    if (reveal.Partial.Width > 0)
                    {
                        using var partialClip = context.PushClip(reveal.Partial);
                        highlight.Draw(context);
                    }
                }
            }
        }

        if (_translationText is not null)
        {
            using var translationOffset = context.PushTransform(
                Matrix.CreateTranslation(-_translationHorizontalOffset, _translationTop));
            using var translationOpacity = context.PushOpacity(GetTranslationOpacity());
            (_translationDrawing ??= RecordText(_translationText)).Draw(context);
        }
    }

    private double GetTranslationOpacity() => 0.76 + (0.18 * Math.Clamp(_activation, 0, 1));

    private static DrawingGroup RecordText(FormattedText text)
    {
        var drawing = new DrawingGroup();
        using var context = drawing.Open();
        context.DrawText(text, default);
        return drawing;
    }

    private void ReleaseDrawings()
    {
        _baseDrawing = _highlightDrawing = _translationDrawing = null;
        _karaokeReveal = null;
    }

    /// <summary>
    /// 对齐 WinUI 版的模糊结构：文本离屏渲染 → 拷出 premultiplied BGRA →
    /// Skia 原生双轴高斯模糊 → 写回 WriteableBitmap。
    /// </summary>
    private static WriteableBitmap BuildBlurredBitmap(FormattedText text, double boxHeight, double sigma, int padding)
    {
        // 位图 96 DPI、1px=1DIP：与 FormattedText 的 DIP 布局同空间，blit 1:1 对位
        var width = Math.Max(1, (int)Math.Ceiling(text.Width)) + padding * 2;
        var height = Math.Max(1, (int)Math.Ceiling(boxHeight)) + padding * 2;
        using var source = new RenderTargetBitmap(new PixelSize(width, height));
        using (var context = source.CreateDrawingContext())
        {
            context.DrawText(text, new Point(padding, padding));
        }

        return LyricsBitmapBlur.Create(source, sigma);
    }

    private WriteableBitmap BuildCombinedBlurredBitmap(
        FormattedText primary,
        FormattedText? translation,
        double translationTop,
        double sigma,
        int padding)
    {
        if (translation is null)
        {
            return BuildBlurredBitmap(primary, LineHeight, sigma, padding);
        }

        var contentWidth = Math.Max(primary.Width, translation.Width);
        var width = Math.Max(1, (int)Math.Ceiling(contentWidth)) + padding * 2;
        var height = Math.Max(1, (int)Math.Ceiling(LineHeight)) + padding * 2;
        using var source = new RenderTargetBitmap(new PixelSize(width, height));
        using (var context = source.CreateDrawingContext())
        {
            context.DrawText(primary, new Point(padding, padding));
            using var translationOpacity = context.PushOpacity(0.76);
            context.DrawText(translation, new Point(padding, padding + translationTop));
        }

        return LyricsBitmapBlur.Create(source, sigma);
    }

    private void ReleaseBlurredBitmap()
    {
        _blurredBitmap?.Dispose();
        _blurredBitmap = null;
        ReleaseEdgeBitmap();
        _edgeViewport = default;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ReleaseDrawings();
        ReleaseBlurredBitmap();
    }
}
