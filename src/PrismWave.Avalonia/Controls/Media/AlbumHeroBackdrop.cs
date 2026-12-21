using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using PrismWave_WinUI.Infrastructure;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>
/// Full-bleed Style-A album hero backdrop: keeps the centered upper cover crisp,
/// composites three precomputed off-UI-thread progressive blur tiers, and dissolves
/// seamlessly into the page's <c>PrismBackgroundBrush</c> with luminance-aware text legibility.
/// </summary>
public sealed class AlbumHeroBackdrop : Control
{
    public static readonly StyledProperty<string?> SourcePathProperty =
        AvaloniaProperty.Register<AlbumHeroBackdrop, string?>(nameof(SourcePath));

    public static readonly StyledProperty<IBrush?> BaseBrushProperty =
        AvaloniaProperty.Register<AlbumHeroBackdrop, IBrush?>(nameof(BaseBrush));

    public static readonly StyledProperty<Color> BackdropBaseColorProperty =
        AvaloniaProperty.Register<AlbumHeroBackdrop, Color>(
            nameof(BackdropBaseColor),
            Color.Parse("#17171B"));

    public static readonly StyledProperty<double> FocusYProperty =
        AvaloniaProperty.Register<AlbumHeroBackdrop, double>(nameof(FocusY), 0.50);

    private const int DecodeMaxEdge = 1024;
    private const int TierMidMaxEdge = 320;
    private const float TierMidSigma = 6.5f;
    private const int TierDeepMaxEdge = 192;
    private const float TierDeepSigma = 10.5f;
    private const int TierWashMaxEdge = 144;
    private const float TierWashSigma = 13.5f;

    private static readonly SKColor DefaultBaseColor = new(0x17, 0x17, 0x1B, 0xFF);
    private static readonly SKColor DefaultDominantTint = new(0x28, 0x29, 0x33, 0xFF);
    private static readonly float[] SmoothstepStops = [0f, 0.25f, 0.50f, 0.75f, 1f];
    private static readonly SKColor[] SmoothstepMaskColors =
    [
        new SKColor(255, 255, 255, 0),
        new SKColor(255, 255, 255, 40),
        new SKColor(255, 255, 255, 128),
        new SKColor(255, 255, 255, 215),
        new SKColor(255, 255, 255, 255)
    ];

    private HeroArtworkTiers? _tiers;
    private CancellationTokenSource? _loadCts;
    private string? _loadedSource;
    private SKColor _baseColor = DefaultBaseColor;
    private SKColor _dominantTint = DefaultDominantTint;
    private int _loadRevision;
    private bool _attached;

    public AlbumHeroBackdrop()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;

        AttachedToVisualTree += (_, _) =>
        {
            _attached = true;
            ActualThemeVariantChanged -= HandleActualThemeVariantChanged;
            ActualThemeVariantChanged += HandleActualThemeVariantChanged;
            ResolveBaseColor();
            LoadSource(SourcePath);
        };

        DetachedFromVisualTree += (_, _) =>
        {
            _attached = false;
            ActualThemeVariantChanged -= HandleActualThemeVariantChanged;
            CancelPendingLoad();
            ++_loadRevision;
            _loadedSource = null;
            SwapTiers(null);
        };
    }

    public string? SourcePath
    {
        get => GetValue(SourcePathProperty);
        set => SetValue(SourcePathProperty, value);
    }

    public IBrush? BaseBrush
    {
        get => GetValue(BaseBrushProperty);
        set => SetValue(BaseBrushProperty, value);
    }

    public Color BackdropBaseColor
    {
        get => GetValue(BackdropBaseColorProperty);
        set => SetValue(BackdropBaseColorProperty, value);
    }

    public double FocusY
    {
        get => GetValue(FocusYProperty);
        set => SetValue(FocusYProperty, value);
    }

    internal bool IsArtworkLoaded => _tiers is not null;
    internal bool HasActiveTiers => _tiers is { IsDisposed: false };
    internal int BlurTierCount => _tiers is null ? 0 : HeroArtworkTiers.ProgressiveBlurTierCount;
    internal Color DominantTintColor => Color.FromRgb(_dominantTint.Red, _dominantTint.Green, _dominantTint.Blue);
    internal Color ResolvedBaseColor => Color.FromRgb(_baseColor.Red, _baseColor.Green, _baseColor.Blue);
    internal string? LoadedSource => _loadedSource;
    internal HeroArtworkTiers? CurrentTiers => _tiers;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SourcePathProperty)
        {
            if (_attached)
            {
                LoadSource(change.GetNewValue<string?>());
            }
        }
        else if (change.Property == BaseBrushProperty || change.Property == BackdropBaseColorProperty)
        {
            ResolveBaseColor();
            InvalidateVisual();
        }
        else if (change.Property == FocusYProperty)
        {
            InvalidateVisual();
        }
    }

    private void HandleActualThemeVariantChanged(object? sender, EventArgs e)
    {
        ResolveBaseColor();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var focusY = (float)Math.Clamp(FocusY, 0.0, 1.0);
        context.Custom(new AlbumHeroDrawOperation(bounds, _tiers, _baseColor, focusY));
    }

    private void ResolveBaseColor()
    {
        if (BaseBrush is ISolidColorBrush explicitBrush)
        {
            _baseColor = ToOpaqueSkColor(explicitBrush.Color);
            return;
        }

        if (this.TryFindResource("PrismBackgroundBrush", ActualThemeVariant, out var resource) &&
            resource is ISolidColorBrush themeBrush)
        {
            _baseColor = ToOpaqueSkColor(themeBrush.Color);
            return;
        }

        _baseColor = ToOpaqueSkColor(BackdropBaseColor);
    }

    private void LoadSource(string? source)
    {
        var normalized = string.IsNullOrWhiteSpace(source) ? null : source.Trim();
        if (normalized is null)
        {
            CancelPendingLoad();
            ++_loadRevision;
            _loadedSource = null;
            SwapTiers(null);
            InvalidateVisual();
            return;
        }

        if (string.Equals(_loadedSource, normalized, StringComparison.Ordinal) && _tiers is not null)
        {
            // Cancel any in-flight load (e.g., A -> B -> A rapid switch) so stale B cannot overwrite A.
            CancelPendingLoad();
            ++_loadRevision;
            return;
        }

        CancelPendingLoad();
        var revision = ++_loadRevision;
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        _ = LoadArtworkAsync(normalized, revision, cts);
    }

    private async Task LoadArtworkAsync(string source, int revision, CancellationTokenSource cts)
    {
        var token = cts.Token;
        HeroArtworkTiers? built = null;
        try
        {
            var bitmap = await CoverBitmapCache.GetOrLoadAsync(
                source,
                DecodeMaxEdge,
                () => StableCoverImage.ReadBitmapAsync(source, DecodeMaxEdge),
                token).ConfigureAwait(false);

            if (token.IsCancellationRequested)
            {
                return;
            }

            if (bitmap is null)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (revision == _loadRevision && _attached)
                    {
                        _loadedSource = null;
                        SwapTiers(null);
                        InvalidateVisual();
                    }
                });
                return;
            }

            // Copy pixels and build all three progressive blur tiers entirely off the UI thread.
            built = await Task.Run(() => BuildArtworkTiers(bitmap, token), token).ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var candidate = built;
                built = null;
                if (candidate is null)
                {
                    return;
                }

                if (token.IsCancellationRequested || revision != _loadRevision || !_attached)
                {
                    candidate.Release();
                    return;
                }

                _loadedSource = source;
                SwapTiers(candidate);
                InvalidateVisual();
            });
        }
        catch (OperationCanceledException)
        {
            built?.Release();
        }
        catch (Exception error)
        {
            built?.Release();
            StartupLog.Write($"album.hero.load.failed: {error.GetType().Name}");
            Dispatcher.UIThread.Post(() =>
            {
                if (revision == _loadRevision && _attached)
                {
                    _loadedSource = null;
                    SwapTiers(null);
                    InvalidateVisual();
                }
            });
        }
        finally
        {
            ReleaseLoadCts(cts);
        }
    }

    private void SwapTiers(HeroArtworkTiers? next)
    {
        var previous = _tiers;
        _tiers = next;
        _dominantTint = next?.DominantTint ?? DefaultDominantTint;
        previous?.Release();
    }

    private void CancelPendingLoad()
    {
        var cts = _loadCts;
        _loadCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            // Disposal is owned exclusively by LoadArtworkAsync's finally block on the UI thread.
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ReleaseLoadCts(CancellationTokenSource cts)
    {
        void Cleanup()
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
            }

            cts.Dispose();
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Cleanup();
        }
        else
        {
            Dispatcher.UIThread.Post(Cleanup);
        }
    }

    internal static HeroArtworkTiers BuildArtworkTiers(Bitmap source, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();

        var size = source.PixelSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            throw new InvalidOperationException("Album hero bitmap has invalid dimensions.");
        }

        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var pixels = new SKBitmap(info);
        source.CopyPixels(new PixelRect(size), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
        return BuildArtworkTiers(pixels, token);
    }

    internal static HeroArtworkTiers BuildArtworkTiers(SKBitmap pixels, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        token.ThrowIfCancellationRequested();

        if (pixels.Width <= 0 || pixels.Height <= 0)
        {
            throw new InvalidOperationException("Album hero bitmap has invalid dimensions.");
        }

        var (dominantTint, averageLuminance) = AnalyzeArtworkTone(pixels);
        SKImage? sharp = null;
        SKImage? blurMid = null;
        SKImage? blurDeep = null;
        SKImage? blurWash = null;
        try
        {
            token.ThrowIfCancellationRequested();
            sharp = SKImage.FromPixelCopy(pixels.Info, pixels.GetPixels(), pixels.RowBytes)
                    ?? throw new InvalidOperationException("Failed to copy album hero source pixels.");

            token.ThrowIfCancellationRequested();
            blurMid = CreateBlurredTier(sharp, TierMidMaxEdge, TierMidSigma);

            token.ThrowIfCancellationRequested();
            blurDeep = CreateBlurredTier(sharp, TierDeepMaxEdge, TierDeepSigma);

            token.ThrowIfCancellationRequested();
            blurWash = CreateBlurredTier(sharp, TierWashMaxEdge, TierWashSigma);

            token.ThrowIfCancellationRequested();
            var p90WashLuminance = SampleWashP90Luminance(blurWash);
            var effectiveLuminance = MathF.Max(averageLuminance, p90WashLuminance);

            return new HeroArtworkTiers(sharp, blurMid, blurDeep, blurWash, dominantTint, averageLuminance, effectiveLuminance);
        }
        catch
        {
            blurWash?.Dispose();
            blurDeep?.Dispose();
            blurMid?.Dispose();
            sharp?.Dispose();
            throw;
        }
    }

    internal static SKRect ComputeCoverCrop(SKRect bounds, int imageWidth, int imageHeight, float focusY)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || imageWidth <= 0 || imageHeight <= 0)
        {
            return bounds;
        }

        var scale = Math.Max(bounds.Width / imageWidth, bounds.Height / imageHeight);
        var scaledWidth = imageWidth * scale;
        var scaledHeight = imageHeight * scale;
        var clampedFocus = Math.Clamp(focusY, 0f, 1f);
        var left = bounds.Left + (bounds.Width - scaledWidth) * 0.5f;
        var top = bounds.Top + (bounds.Height - scaledHeight) * clampedFocus;
        return new SKRect(left, top, left + scaledWidth, top + scaledHeight);
    }

    internal static void RenderToCanvas(
        SKCanvas canvas,
        SKRect bounds,
        HeroArtworkTiers? tiers,
        SKColor baseColor,
        float focusY,
        float opacity = 1f)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var opaqueBase = baseColor.WithAlpha(255);
        var saveCount = canvas.Save();
        try
        {
            canvas.ClipRect(bounds);
            if (opacity < 0.999f)
            {
                using var layerPaint = new SKPaint
                {
                    Color = new SKColor(255, 255, 255, (byte)Math.Clamp(Math.Round(opacity * 255f), 0, 255))
                };
                canvas.SaveLayer(bounds, layerPaint);
            }

            using (var basePaint = new SKPaint { Color = opaqueBase, Style = SKPaintStyle.Fill })
            {
                canvas.DrawRect(bounds, basePaint);
            }

            if (tiers is null)
            {
                DrawFallbackAmbient(canvas, bounds, opaqueBase);
                return;
            }

            var dest = ComputeCoverCrop(bounds, tiers.Sharp.Width, tiers.Sharp.Height, focusY);

            // 1. Razor-sharp centered upper cover zone.
            using (var sharpPaint = new SKPaint { IsAntialias = true, IsDither = true, FilterQuality = SKFilterQuality.High })
            {
                canvas.DrawImage(tiers.Sharp, dest, sharpPaint);
            }

            // 2. Three smoothstep-masked progressive blur tiers:
            //    0.00..0.36 sharp -> 0.36..0.60 BlurMid -> 0.52..0.76 BlurDeep -> 0.66..0.88 BlurWash.
            DrawProgressiveBlurTier(canvas, bounds, dest, tiers.BlurMid, 0.36f, 0.60f);
            DrawProgressiveBlurTier(canvas, bounds, dest, tiers.BlurDeep, 0.52f, 0.76f);
            DrawProgressiveBlurTier(canvas, bounds, dest, tiers.BlurWash, 0.66f, 0.88f);

            // 3. Gentle top vignette behind the floating circular back button.
            DrawTopControlVignette(canvas, bounds);

            // 4. Luminance-aware dominant-color readability scrim melting 100% into PrismBackgroundBrush.
            DrawBottomSeamlessFade(canvas, bounds, tiers.DominantTint, tiers.EffectiveLuminance, opaqueBase);
        }
        finally
        {
            canvas.RestoreToCount(saveCount);
        }
    }

    private static void DrawProgressiveBlurTier(
        SKCanvas canvas,
        SKRect bounds,
        SKRect coverDest,
        SKImage tierImage,
        float startRatio,
        float endRatio)
    {
        var scaleX = coverDest.Width / tierImage.Width;
        var scaleY = coverDest.Height / tierImage.Height;
        var matrix = SKMatrix.CreateScaleTranslation(scaleX, scaleY, coverDest.Left, coverDest.Top);

        var yStart = bounds.Top + bounds.Height * startRatio;
        var yEnd = bounds.Top + bounds.Height * endRatio;

        using var imageShader = tierImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, matrix);
        using var maskShader = SKShader.CreateLinearGradient(
            new SKPoint(bounds.Left, yStart),
            new SKPoint(bounds.Left, yEnd),
            SmoothstepMaskColors,
            SmoothstepStops,
            SKShaderTileMode.Clamp);
        using var composed = SKShader.CreateCompose(imageShader, maskShader, SKBlendMode.DstIn);
        using var paint = new SKPaint
        {
            Shader = composed,
            IsAntialias = true,
            IsDither = true,
            FilterQuality = SKFilterQuality.Medium
        };

        canvas.DrawRect(new SKRect(bounds.Left, yStart, bounds.Right, bounds.Bottom), paint);
    }

    private static void DrawTopControlVignette(SKCanvas canvas, SKRect bounds)
    {
        var yEnd = bounds.Top + bounds.Height * 0.24f;
        var colors = new[]
        {
            new SKColor(14, 14, 18, 76),
            new SKColor(14, 14, 18, 24),
            new SKColor(14, 14, 18, 0)
        };
        var stops = new[] { 0f, 0.5f, 1f };

        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(bounds.Left, bounds.Top),
            new SKPoint(bounds.Left, yEnd),
            colors,
            stops,
            SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsDither = true };
        canvas.DrawRect(new SKRect(bounds.Left, bounds.Top, bounds.Right, yEnd), paint);
    }

    private static void DrawBottomSeamlessFade(
        SKCanvas canvas,
        SKRect bounds,
        SKColor dominantTint,
        float effectiveLuminance,
        SKColor baseColor)
    {
        var yStart = bounds.Top + bounds.Height * 0.34f;
        var yEnd = bounds.Bottom;

        // Strengthen mid-zone readability smoothly for bright/pure-white and split dark/white covers
        // while keeping normal/dark covers rich and vivid, dissolving seamlessly into opaque baseColor.
        var boost = MathF.Pow(Math.Clamp(effectiveLuminance, 0f, 1f), 0.65f);
        var colors = new[]
        {
            dominantTint.WithAlpha(0),
            LerpColor(dominantTint, baseColor, 0.35f).WithAlpha(LerpAlpha(34, 62, boost)),
            LerpColor(dominantTint, baseColor, 0.48f).WithAlpha(LerpAlpha(92, 138, boost)),
            LerpColor(dominantTint, baseColor, 0.60f).WithAlpha(LerpAlpha(156, 194, boost)),
            LerpColor(dominantTint, baseColor, 0.74f).WithAlpha(LerpAlpha(204, 228, boost)),
            LerpColor(dominantTint, baseColor, 0.88f).WithAlpha(LerpAlpha(236, 245, boost)),
            baseColor.WithAlpha(251),
            baseColor.WithAlpha(255)
        };
        var stops = new[] { 0f, 0.21f, 0.36f, 0.52f, 0.67f, 0.82f, 0.93f, 1f };

        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(bounds.Left, yStart),
            new SKPoint(bounds.Left, yEnd),
            colors,
            stops,
            SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsDither = true };
        canvas.DrawRect(new SKRect(bounds.Left, yStart, bounds.Right, yEnd), paint);
    }

    private static void DrawFallbackAmbient(SKCanvas canvas, SKRect bounds, SKColor baseColor)
    {
        var topTone = LerpColor(baseColor, new SKColor(0x36, 0x38, 0x48, 0xFF), 0.55f);
        var midTone = LerpColor(baseColor, new SKColor(0x26, 0x27, 0x33, 0xFF), 0.45f);
        var colors = new[] { topTone, midTone, baseColor, baseColor };
        var stops = new[] { 0f, 0.48f, 0.90f, 1f };

        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(bounds.Left, bounds.Top),
            new SKPoint(bounds.Left, bounds.Bottom),
            colors,
            stops,
            SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsDither = true };
        canvas.DrawRect(bounds, paint);
    }

    private static SKImage CreateBlurredTier(SKImage source, int maxEdge, float sigma)
    {
        var (width, height) = ScaleDimensions(source.Width, source.Height, maxEdge);
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info)
                            ?? throw new InvalidOperationException("Failed to allocate album hero blur surface.");
        using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.Medium,
            ImageFilter = filter
        };

        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawImage(source, new SKRect(0, 0, width, height), paint);
        surface.Canvas.Flush();
        return surface.Snapshot()
               ?? throw new InvalidOperationException("Failed to snapshot album hero blur tier.");
    }

    private static (int Width, int Height) ScaleDimensions(int width, int height, int maxEdge)
    {
        var longest = Math.Max(width, height);
        if (longest <= maxEdge)
        {
            return (Math.Max(1, width), Math.Max(1, height));
        }

        var ratio = maxEdge / (double)longest;
        return (
            Math.Max(1, (int)Math.Round(width * ratio)),
            Math.Max(1, (int)Math.Round(height * ratio)));
    }

    private static (SKColor DominantTint, float AverageLuminance) AnalyzeArtworkTone(SKBitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var stepX = Math.Max(1, width / 24);
        var stepY = Math.Max(1, height / 24);
        var lowerStartY = (int)(height * 0.38f);

        double weightedR = 0;
        double weightedG = 0;
        double weightedB = 0;
        double totalWeight = 0;
        double luminanceSum = 0;
        var luminanceCount = 0;

        for (var y = 0; y < height; y += stepY)
        {
            for (var x = 0; x < width; x += stepX)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Alpha < 24)
                {
                    continue;
                }

                luminanceSum += ComputeRelativeLuminance(pixel);
                luminanceCount++;

                if (y >= lowerStartY)
                {
                    var chroma = Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue)) -
                                 Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue));
                    var weight = 1.0 + (chroma / 255.0) * 1.6;
                    weightedR += pixel.Red * weight;
                    weightedG += pixel.Green * weight;
                    weightedB += pixel.Blue * weight;
                    totalWeight += weight;
                }
            }
        }

        var averageLuminance = luminanceCount > 0 ? (float)(luminanceSum / luminanceCount) : 0.12f;
        if (totalWeight <= 0)
        {
            return (DefaultDominantTint, averageLuminance);
        }

        var avg = new SKColor(
            (byte)Math.Clamp(Math.Round(weightedR / totalWeight), 0, 255),
            (byte)Math.Clamp(Math.Round(weightedG / totalWeight), 0, 255),
            (byte)Math.Clamp(Math.Round(weightedB / totalWeight), 0, 255),
            255);

        avg.ToHsl(out var hue, out var saturation, out var lightness);
        SKColor dominantTint;
        if (saturation < 10f || lightness > 94f || lightness < 6f)
        {
            dominantTint = SKColor.FromHsl(hue, Math.Min(saturation, 10f), Math.Clamp(lightness * 0.20f, 12f, 17f));
        }
        else
        {
            var clampedSat = Math.Clamp(saturation * 0.92f, 22f, 56f);
            var clampedLight = Math.Clamp(lightness * 0.36f, 13f, 22f);
            dominantTint = SKColor.FromHsl(hue, clampedSat, clampedLight);
        }

        return (dominantTint, averageLuminance);
    }

    private static float SampleWashP90Luminance(SKImage blurWash)
    {
        using var washBitmap = SKBitmap.FromImage(blurWash);
        if (washBitmap is null || washBitmap.Width <= 0 || washBitmap.Height <= 0)
        {
            return 0f;
        }

        const int grid = 16;
        Span<float> samples = stackalloc float[grid * grid];
        var count = 0;

        for (var gy = 0; gy < grid; gy++)
        {
            var y = Math.Clamp((int)((gy + 0.5f) * washBitmap.Height / grid), 0, washBitmap.Height - 1);
            for (var gx = 0; gx < grid; gx++)
            {
                var x = Math.Clamp((int)((gx + 0.5f) * washBitmap.Width / grid), 0, washBitmap.Width - 1);
                var pixel = washBitmap.GetPixel(x, y);
                if (pixel.Alpha < 24)
                {
                    continue;
                }

                samples[count++] = (float)ComputeRelativeLuminance(pixel);
            }
        }

        if (count == 0)
        {
            return 0f;
        }

        var filled = samples[..count];
        filled.Sort();
        var p90Index = Math.Clamp((int)Math.Floor((count - 1) * 0.90f), 0, count - 1);
        return filled[p90Index];
    }

    private static double ComputeRelativeLuminance(SKColor color)
    {
        static double Linearize(byte channel)
        {
            var srgb = channel / 255.0;
            return srgb <= 0.03928 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.Red) +
               0.7152 * Linearize(color.Green) +
               0.0722 * Linearize(color.Blue);
    }

    private static SKColor LerpColor(SKColor from, SKColor to, float t)
    {
        var k = Math.Clamp(t, 0f, 1f);
        return new SKColor(
            (byte)Math.Round(from.Red + (to.Red - from.Red) * k),
            (byte)Math.Round(from.Green + (to.Green - from.Green) * k),
            (byte)Math.Round(from.Blue + (to.Blue - from.Blue) * k),
            255);
    }

    private static byte LerpAlpha(byte from, byte to, float t)
    {
        var k = Math.Clamp(t, 0f, 1f);
        return (byte)Math.Clamp(Math.Round(from + (to - from) * k), 0, 255);
    }

    private static SKColor ToOpaqueSkColor(Color color) => new(color.R, color.G, color.B, 255);

    internal sealed class HeroArtworkTiers
    {
        internal const int ProgressiveBlurTierCount = 3;

        private int _refCount = 1;

        internal HeroArtworkTiers(
            SKImage sharp,
            SKImage blurMid,
            SKImage blurDeep,
            SKImage blurWash,
            SKColor dominantTint,
            float averageLuminance,
            float effectiveLuminance)
        {
            Sharp = sharp;
            BlurMid = blurMid;
            BlurDeep = blurDeep;
            BlurWash = blurWash;
            DominantTint = dominantTint;
            AverageLuminance = Math.Clamp(averageLuminance, 0f, 1f);
            EffectiveLuminance = Math.Clamp(effectiveLuminance, 0f, 1f);
        }

        internal SKImage Sharp { get; }
        internal SKImage BlurMid { get; }
        internal SKImage BlurDeep { get; }
        internal SKImage BlurWash { get; }
        internal SKColor DominantTint { get; }
        internal float AverageLuminance { get; }
        internal float EffectiveLuminance { get; }
        internal bool IsDisposed => Volatile.Read(ref _refCount) <= 0;

        internal bool TryRetain()
        {
            while (true)
            {
                var current = Volatile.Read(ref _refCount);
                if (current <= 0)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                {
                    return true;
                }
            }
        }

        internal void Release()
        {
            if (Interlocked.Decrement(ref _refCount) == 0)
            {
                BlurWash.Dispose();
                BlurDeep.Dispose();
                BlurMid.Dispose();
                Sharp.Dispose();
            }
        }
    }

    private sealed class AlbumHeroDrawOperation : ICustomDrawOperation
    {
        private readonly SKColor _baseColor;
        private readonly float _focusY;
        private HeroArtworkTiers? _tiers;

        internal AlbumHeroDrawOperation(Rect bounds, HeroArtworkTiers? tiers, SKColor baseColor, float focusY)
        {
            Bounds = bounds;
            _baseColor = baseColor;
            _focusY = focusY;
            _tiers = tiers is not null && tiers.TryRetain() ? tiers : null;
        }

        public Rect Bounds { get; }
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose()
        {
            Interlocked.Exchange(ref _tiers, null)?.Release();
        }

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
            if (feature is null)
            {
                var baseColor = Color.FromRgb(_baseColor.Red, _baseColor.Green, _baseColor.Blue);
                var brush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.FromRgb(0x2A, 0x2B, 0x36), 0),
                        new GradientStop(baseColor, 1)
                    }
                };
                context.FillRectangle(brush.ToImmutable(), Bounds);
                return;
            }

            using var lease = feature.Lease();
            var opacity = (float)Math.Clamp(lease.CurrentOpacity, 0, 1);
            var rect = new SKRect(
                (float)Bounds.Left,
                (float)Bounds.Top,
                (float)Bounds.Right,
                (float)Bounds.Bottom);
            RenderToCanvas(lease.SkCanvas, rect, _tiers, _baseColor, _focusY, opacity);
        }
    }
}
