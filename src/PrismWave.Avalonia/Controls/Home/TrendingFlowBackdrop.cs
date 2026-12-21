using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Controls.Media;
using PrismWave_WinUI.Infrastructure;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Home;

/// <summary>
/// Multi-cover color-extracted GPU SkSL flowing ambient backdrop for <see cref="TrendingBanner"/>.
/// Extracts 1-2 vibrant, white-text-safe dominant colors per cover off the UI thread (reusing
/// <see cref="CoverBitmapCache"/> and <see cref="RemoteCoverStore"/>), crossfades palettes smoothly
/// over 680 ms, renders via Skia M88 <see cref="SKRuntimeEffect"/> with automatic off-UI-thread CPU
/// fallback, and pauses automatically when hidden, minimized, detached, or when animations are disabled.
/// </summary>
public sealed class TrendingFlowBackdrop : Control
{
    internal const int PaletteColorCount = 6;
    internal const double PaletteTransitionMilliseconds = 680d;
    internal static readonly TimeSpan SteadyFlowInterval = TimeSpan.FromMilliseconds(33);

    private const int ExtractDecodeMaxEdge = 48;
    private const double MaxRelativeLuminanceForWhiteText = 0.175d;
    private const byte MinChannelFloor = 24;

    private static readonly int[] ReusableCacheEdges = [256, 384, 1600, 128];

    internal static readonly Color[] FallbackPalette =
    [
        Color.Parse("#362334"),
        Color.Parse("#462A3E"),
        Color.Parse("#2B253A"),
        Color.Parse("#281E30"),
        Color.Parse("#3E2638"),
        Color.Parse("#242336")
    ];

    private static readonly IBrush FallbackBrush = new SolidColorBrush(Color.Parse("#2B202E"));

    public static readonly StyledProperty<string?> CoverOneUrlProperty = AvaloniaProperty.Register<
        TrendingFlowBackdrop, string?>(nameof(CoverOneUrl));

    public static readonly StyledProperty<string?> CoverTwoUrlProperty = AvaloniaProperty.Register<
        TrendingFlowBackdrop, string?>(nameof(CoverTwoUrl));

    public static readonly StyledProperty<string?> CoverThreeUrlProperty = AvaloniaProperty.Register<
        TrendingFlowBackdrop, string?>(nameof(CoverThreeUrl));

    public static readonly StyledProperty<string?> CoverFourUrlProperty = AvaloniaProperty.Register<
        TrendingFlowBackdrop, string?>(nameof(CoverFourUrl));

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Visual> _visibilityAncestors = [];
    private Window? _hostWindow;
    private Color[] _previousPalette = FallbackPalette;
    private Color[] _currentPalette = FallbackPalette;
    private TrendingFlowFrame? _cachedFrame;
    private double? _transitionStartedMs;
    private CancellationTokenSource? _extractCts;
    private string? _lastRequestedSourcesKey;
    private bool _extractScheduled;
    private int _extractRevision;
    private int _frameRevision;
    private bool _attached;
    private bool _buildingFrame;
    private bool _frameRequested;
    private bool _frameReady;
    private DispatcherTimer? _steadyTimer;
    private TopLevel? _steadyTopLevel;
    private int _steadyRevision;
    private TimeSpan? _lastSteadyFrameAt;
    private bool _animationRunning;
    private int _animationRevision;
    // 0 = unknown, 1 = GPU SkSL shader active, -1 = CPU off-UI-thread fallback.
    private int _gpuBackendState;
    private double _frozenSeconds;

    public TrendingFlowBackdrop()
    {
        IsHitTestVisible = false;
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    public string? CoverOneUrl { get => GetValue(CoverOneUrlProperty); set => SetValue(CoverOneUrlProperty, value); }
    public string? CoverTwoUrl { get => GetValue(CoverTwoUrlProperty); set => SetValue(CoverTwoUrlProperty, value); }
    public string? CoverThreeUrl { get => GetValue(CoverThreeUrlProperty); set => SetValue(CoverThreeUrlProperty, value); }
    public string? CoverFourUrl { get => GetValue(CoverFourUrlProperty); set => SetValue(CoverFourUrlProperty, value); }

    internal Color[] CurrentPalette => _currentPalette;
    internal Color[] PreviousPalette => _previousPalette;
    internal bool HasExtractedCoverPalette { get; private set; }
    internal bool IsAnimationRunning => _animationRunning;
    internal bool IsTransitionActive => _transitionStartedMs is not null;
    internal bool HasCachedFrame => _cachedFrame is not null || Volatile.Read(ref _gpuBackendState) == 1;
    internal bool UsingGpuShader => Volatile.Read(ref _gpuBackendState) == 1;
    internal int FramesBuilt { get; private set; }
    internal bool LastFrameBuiltOnUiThread { get; private set; }
    internal Action<Action<TimeSpan>>? AnimationFrameSchedulerOverride { get; set; }
    internal Func<double>? ElapsedMillisecondsOverride { get; set; }
    internal Func<string, CancellationToken, Task<SKBitmap?>>? ArtworkLoaderOverride { get; set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CoverOneUrlProperty
            || change.Property == CoverTwoUrlProperty
            || change.Property == CoverThreeUrlProperty
            || change.Property == CoverFourUrlProperty)
        {
            if (_attached)
            {
                QueuePaletteExtraction();
            }
        }
        else if (change.Property == IsVisibleProperty || change.Property == OpacityProperty)
        {
            UpdateAnimationState();
        }
        else if (change.Property == BoundsProperty
                 && _attached
                 && change.GetOldValue<Rect>().Size != change.GetNewValue<Rect>().Size)
        {
            MarkFrameDirty();
        }
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var gpuState = Volatile.Read(ref _gpuBackendState);
        if (gpuState >= 0 && TrendingFlowGpuShader.IsSupported)
        {
            var transition = ComputeTransitionProgress(out _);
            var seconds = ResolveRenderSeconds();
            var blendedPalette = BlendPalette(_previousPalette, _currentPalette, transition);
            context.Custom(TrendingFlowGpuShader.CreateOperation(
                bounds,
                blendedPalette,
                seconds,
                _cachedFrame,
                gpuState == 0 ? OnGpuBackendObserved : null));
            if (gpuState == 0 && !_frameReady && !_buildingFrame)
            {
                RequestFrame();
            }

            return;
        }

        if (_cachedFrame is { } frame)
        {
            context.Custom(frame.CreateOperation(bounds));
        }
        else
        {
            context.DrawRectangle(FallbackBrush, null, bounds);
        }

        if (!_frameReady && !_buildingFrame)
        {
            RequestFrame();
        }
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = true;
        foreach (var ancestor in this.GetVisualAncestors())
        {
            _visibilityAncestors.Add(ancestor);
            ancestor.PropertyChanged += AncestorVisibilityChanged;
        }

        if (TopLevel.GetTopLevel(this) is Window window)
        {
            _hostWindow = window;
            _hostWindow.PropertyChanged += HostWindowPropertyChanged;
        }

        MotionPreferences.Changed += MotionPreferences_Changed;
        UpdateAnimationState();
        _lastRequestedSourcesKey = null;
        QueuePaletteExtraction();
        if (!_frameReady && !_buildingFrame)
        {
            RequestFrame();
        }
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        foreach (var ancestor in _visibilityAncestors)
        {
            ancestor.PropertyChanged -= AncestorVisibilityChanged;
        }

        _visibilityAncestors.Clear();
        if (_hostWindow is not null)
        {
            _hostWindow.PropertyChanged -= HostWindowPropertyChanged;
            _hostWindow = null;
        }

        MotionPreferences.Changed -= MotionPreferences_Changed;
        StopAnimation();
        CancelPaletteExtraction();
        _extractScheduled = false;
        ++_extractRevision;
        ++_frameRevision;
        _frameRequested = false;
        _frameReady = false;
        _steadyTopLevel = null;
        _cachedFrame?.Dispose();
        _cachedFrame = null;
    }

    private void QueuePaletteExtraction()
    {
        if (!_attached || _extractScheduled)
        {
            return;
        }

        _extractScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _extractScheduled = false;
            if (_attached)
            {
                StartPaletteExtraction();
            }
        }, DispatcherPriority.Background);
    }

    private void StartPaletteExtraction()
    {
        if (!_attached)
        {
            return;
        }

        var sources = CollectCoverSources();
        var sourcesKey = string.Join('|', sources);
        if (string.Equals(_lastRequestedSourcesKey, sourcesKey, StringComparison.Ordinal))
        {
            return;
        }

        _lastRequestedSourcesKey = sourcesKey;
        CancelPaletteExtraction();
        var revision = ++_extractRevision;

        if (sources.Length == 0)
        {
            HasExtractedCoverPalette = false;
            ApplyPalette(FallbackPalette);
            return;
        }

        var cts = new CancellationTokenSource();
        _extractCts = cts;
        var loaderOverride = ArtworkLoaderOverride;
        _ = ExtractPaletteFromSourcesAsync(sources, revision, cts, loaderOverride);
    }

    private async Task ExtractPaletteFromSourcesAsync(
        string[] sources,
        int revision,
        CancellationTokenSource cts,
        Func<string, CancellationToken, Task<SKBitmap?>>? loaderOverride)
    {
        var token = cts.Token;
        try
        {
            var swatchesPerCover = await Task.Run(async () =>
            {
                var tasks = sources.Select(src => ExtractSingleCoverSwatchesAsync(src, loaderOverride, token));
                var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                var collected = new List<IReadOnlyList<Color>>(results.Length);
                foreach (var swatches in results)
                {
                    if (swatches.Count > 0)
                    {
                        collected.Add(swatches);
                    }
                }

                return collected;
            }, token).ConfigureAwait(false);

            if (token.IsCancellationRequested)
            {
                return;
            }

            var extracted = swatchesPerCover.Count > 0;
            var palette = extracted ? AssembleFlowPalette(swatchesPerCover) : FallbackPalette;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!_attached || revision != _extractRevision || token.IsCancellationRequested)
                {
                    return;
                }

                HasExtractedCoverPalette = extracted;
                ApplyPalette(palette);
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            StartupLog.Write("home.trending.backdrop.extract.failed", error);
        }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_extractCts, cts))
                {
                    _extractCts = null;
                }

                cts.Dispose();
            }, DispatcherPriority.Background);
        }
    }

    private void CancelPaletteExtraction()
    {
        var cts = _extractCts;
        _extractCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private string[] CollectCoverSources()
    {
        var raw = new[] { CoverOneUrl, CoverTwoUrl, CoverThreeUrl, CoverFourUrl };
        var unique = new List<string>(4);
        foreach (var item in raw)
        {
            if (string.IsNullOrWhiteSpace(item))
            {
                continue;
            }

            var trimmed = item.Trim();
            if (!unique.Contains(trimmed, StringComparer.Ordinal))
            {
                unique.Add(trimmed);
            }
        }

        return [.. unique];
    }

    private static async Task<IReadOnlyList<Color>> ExtractSingleCoverSwatchesAsync(
        string source,
        Func<string, CancellationToken, Task<SKBitmap?>>? loaderOverride,
        CancellationToken cancellationToken)
    {
        try
        {
            if (loaderOverride is not null)
            {
                using var customBitmap = await loaderOverride(source, cancellationToken).ConfigureAwait(false);
                return customBitmap is null ? Array.Empty<Color>() : ExtractCoverSwatches(customBitmap);
            }

            // 1. Reuse already-decoded CoverBitmapCache entries first (zero network, zero disk I/O).
            foreach (var edge in ReusableCacheEdges)
            {
                if (CoverBitmapCache.TryGet(source, edge, out var cachedBitmap) && cachedBitmap is not null)
                {
                    using var sampled = CopyDownsampled(cachedBitmap, ExtractDecodeMaxEdge);
                    if (sampled is not null)
                    {
                        return ExtractCoverSwatches(sampled);
                    }
                }
            }

            // 2. Remote URI: reuse RemoteCoverStore's in-flight coalescing & disk cache (zero extra bursts).
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && !uri.IsFile)
            {
                var bytes = await RemoteCoverStore.Shared.GetAsync(uri).WaitAsync(cancellationToken).ConfigureAwait(false);
                using var stream = new MemoryStream(bytes, writable: false);
                using var decoded = DecodeScaledSkBitmap(stream, ExtractDecodeMaxEdge);
                return decoded is null ? Array.Empty<Color>() : ExtractCoverSwatches(decoded);
            }

            // 3. Local file path.
            var filePath = uri?.IsFile == true ? uri.LocalPath : source;
            if (!File.Exists(filePath))
            {
                return Array.Empty<Color>();
            }

            await using var fileStream = File.OpenRead(filePath);
            using var localBitmap = DecodeScaledSkBitmap(fileStream, ExtractDecodeMaxEdge);
            return localBitmap is null ? Array.Empty<Color>() : ExtractCoverSwatches(localBitmap);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Array.Empty<Color>();
        }
    }

    private static SKBitmap? CopyDownsampled(Bitmap source, int maxEdge)
    {
        var size = source.PixelSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return null;
        }

        var fullInfo = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var fullBitmap = new SKBitmap(fullInfo);
        source.CopyPixels(new PixelRect(size), fullBitmap.GetPixels(), fullBitmap.ByteCount, fullBitmap.RowBytes);

        var longest = Math.Max(size.Width, size.Height);
        if (longest <= maxEdge)
        {
            return fullBitmap.Copy();
        }

        var scale = (float)maxEdge / longest;
        var targetW = Math.Max(1, (int)MathF.Round(size.Width * scale));
        var targetH = Math.Max(1, (int)MathF.Round(size.Height * scale));
        var resized = fullBitmap.Resize(new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.Low);
        return resized;
    }

    private static SKBitmap? DecodeScaledSkBitmap(Stream stream, int maxEdge)
    {
        using var managed = new SKManagedStream(stream, disposeManagedStream: false);
        using var codec = SKCodec.Create(managed);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
        {
            return null;
        }

        var longest = Math.Max(codec.Info.Width, codec.Info.Height);
        var scale = Math.Min(1f, (float)maxEdge / longest);
        var scaled = codec.GetScaledDimensions(scale);
        var decodeInfo = new SKImageInfo(
            Math.Max(1, scaled.Width),
            Math.Max(1, scaled.Height),
            SKColorType.Bgra8888,
            SKAlphaType.Premul);
        var bitmap = new SKBitmap(decodeInfo);
        if (codec.GetPixels(decodeInfo, bitmap.GetPixels()) != SKCodecResult.Success)
        {
            bitmap.Dispose();
            return null;
        }

        if (Math.Max(bitmap.Width, bitmap.Height) <= maxEdge)
        {
            return bitmap;
        }

        var finalScale = (float)maxEdge / Math.Max(bitmap.Width, bitmap.Height);
        var targetW = Math.Max(1, (int)MathF.Round(bitmap.Width * finalScale));
        var targetH = Math.Max(1, (int)MathF.Round(bitmap.Height * finalScale));
        var resized = bitmap.Resize(new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.Low);
        bitmap.Dispose();
        return resized;
    }

    /// <summary>
    /// Extracts 1-2 distinct, vibrant, white-text-safe dominant colors from a single cover bitmap.
    /// </summary>
    internal static IReadOnlyList<Color> ExtractCoverSwatches(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            return Array.Empty<Color>();
        }

        const int bins = 8 * 8 * 8;
        Span<Vector3> sums = stackalloc Vector3[bins];
        Span<int> counts = stackalloc int[bins];
        sums.Clear();
        counts.Clear();

        var stepX = Math.Max(1, bitmap.Width / ExtractDecodeMaxEdge);
        var stepY = Math.Max(1, bitmap.Height / ExtractDecodeMaxEdge);

        for (var y = 0; y < bitmap.Height; y += stepY)
        {
            for (var x = 0; x < bitmap.Width; x += stepX)
            {
                var c = bitmap.GetPixel(x, y);
                if (c.Alpha < 24)
                {
                    continue;
                }

                var bin = (c.Red >> 5) * 64 + (c.Green >> 5) * 8 + (c.Blue >> 5);
                sums[bin] += new Vector3(c.Red, c.Green, c.Blue);
                counts[bin]++;
            }
        }

        var anyPopulated = false;
        for (var bin = 0; bin < bins; bin++)
        {
            if (counts[bin] == 0)
            {
                continue;
            }

            anyPopulated = true;
            var mean = sums[bin] / counts[bin];
            var mapped = ToneMapSwatch(Color.FromRgb(
                (byte)Math.Clamp(MathF.Round(mean.X), 0, 255),
                (byte)Math.Clamp(MathF.Round(mean.Y), 0, 255),
                (byte)Math.Clamp(MathF.Round(mean.Z), 0, 255)));
            sums[bin] = new Vector3(mapped.R, mapped.G, mapped.B);
        }

        if (!anyPopulated)
        {
            return Array.Empty<Color>();
        }

        // Swatch 1: highest vibrancy-weighted dominant bin.
        var primary = new Vector3(54, 35, 52);
        var primaryScore = -1f;
        for (var bin = 0; bin < bins; bin++)
        {
            if (counts[bin] == 0)
            {
                continue;
            }

            var rgb = sums[bin];
            var chroma = MathF.Max(rgb.X, MathF.Max(rgb.Y, rgb.Z)) - MathF.Min(rgb.X, MathF.Min(rgb.Y, rgb.Z));
            var score = MathF.Sqrt(counts[bin]) * (1f + chroma / 95f);
            if (score > primaryScore)
            {
                primaryScore = score;
                primary = rgb;
            }
        }

        var primaryColor = ClampForWhiteTextLegibility(Color.FromRgb((byte)primary.X, (byte)primary.Y, (byte)primary.Z));

        // Swatch 2: distinct accent bin if RGB separation >= 34.
        var secondary = primary;
        var secondaryScore = -1f;
        var hasSecondary = false;
        for (var bin = 0; bin < bins; bin++)
        {
            if (counts[bin] == 0)
            {
                continue;
            }

            var rgb = sums[bin];
            var distSq = Vector3.DistanceSquared(rgb, primary);
            if (distSq < 34f * 34f)
            {
                continue;
            }

            var chroma = MathF.Max(rgb.X, MathF.Max(rgb.Y, rgb.Z)) - MathF.Min(rgb.X, MathF.Min(rgb.Y, rgb.Z));
            var score = MathF.Sqrt(counts[bin]) * (0.12f + distSq / (72f * 72f)) * (1f + chroma / 110f);
            if (score > secondaryScore)
            {
                secondaryScore = score;
                secondary = rgb;
                hasSecondary = true;
            }
        }

        if (!hasSecondary)
        {
            return [primaryColor];
        }

        var secondaryColor = ClampForWhiteTextLegibility(Color.FromRgb((byte)secondary.X, (byte)secondary.Y, (byte)secondary.Z));
        return [primaryColor, secondaryColor];
    }

    /// <summary>
    /// Assembles a harmonious 6-color flowing palette from up to 4 covers' extracted swatches,
    /// guaranteeing every slot passes white-text legibility clamping.
    /// </summary>
    internal static Color[] AssembleFlowPalette(IReadOnlyList<IReadOnlyList<Color>> coverSwatches)
    {
        if (coverSwatches.Count == 0)
        {
            return [.. FallbackPalette];
        }

        var chosen = new List<Color>(PaletteColorCount);

        // Pass 1: primary color from each cover so every cover in the collage is represented.
        foreach (var swatches in coverSwatches)
        {
            if (swatches.Count > 0 && chosen.Count < PaletteColorCount)
            {
                chosen.Add(ClampForWhiteTextLegibility(swatches[0]));
            }
        }

        // Pass 2: secondary colors ordered by distinctiveness from already-chosen colors.
        var secondaries = new List<Color>(coverSwatches.Count);
        foreach (var swatches in coverSwatches)
        {
            if (swatches.Count > 1)
            {
                secondaries.Add(ClampForWhiteTextLegibility(swatches[1]));
            }
        }

        while (chosen.Count < PaletteColorCount && secondaries.Count > 0)
        {
            var bestIdx = 0;
            var bestMinDist = -1f;
            for (var i = 0; i < secondaries.Count; i++)
            {
                var minDist = MinRgbDistanceSquared(secondaries[i], chosen);
                if (minDist > bestMinDist)
                {
                    bestMinDist = minDist;
                    bestIdx = i;
                }
            }

            chosen.Add(secondaries[bestIdx]);
            secondaries.RemoveAt(bestIdx);
        }

        // Pass 3: synthesize harmonious companion depth/hue variations if fewer than 6 swatches existed.
        if (chosen.Count == 0)
        {
            return [.. FallbackPalette];
        }

        var seedCount = chosen.Count;
        var variationIndex = 0;
        while (chosen.Count < PaletteColorCount)
        {
            var baseColor = chosen[variationIndex % seedCount];
            var hueShift = variationIndex switch
            {
                0 => 18f,
                1 => -18f,
                2 => 32f,
                3 => -28f,
                _ => 12f
            };
            var lightScale = (variationIndex % 2 == 0) ? 0.84f : 1.12f;
            chosen.Add(CreateHarmoniousVariant(baseColor, hueShift, lightScale));
            variationIndex++;
        }

        return [.. chosen];
    }

    internal static Color ToneMapSwatch(Color raw)
    {
        new SKColor(raw.R, raw.G, raw.B).ToHsl(out var h, out var s, out var l);
        var saturation = s < 8f || l is < 4f or > 96f
            ? 0f
            : Math.Clamp(s * 1.28f, 26f, 78f);
        var lightness = Math.Clamp(18f + l * 0.44f, 18f, 44f);
        var sk = SKColor.FromHsl(h, saturation, lightness);
        return ClampForWhiteTextLegibility(Color.FromRgb(sk.Red, sk.Green, sk.Blue));
    }

    internal static Color ClampForWhiteTextLegibility(Color color)
    {
        double r = color.R / 255d;
        double g = color.G / 255d;
        double b = color.B / 255d;

        var luminance = ComputeRelativeLuminance(color);
        if (luminance > MaxRelativeLuminanceForWhiteText)
        {
            // Scale smoothly in sRGB space (approximate gamma ~2.2) until WCAG contrast >= 4.6:1.
            var factor = Math.Pow(MaxRelativeLuminanceForWhiteText / luminance, 1d / 2.2d);
            r = Math.Clamp(r * factor, 0d, 1d);
            g = Math.Clamp(g * factor, 0d, 1d);
            b = Math.Clamp(b * factor, 0d, 1d);
            // Final exact guard in case of sRGB piecewise toe.
            var adjusted = Color.FromRgb((byte)Math.Round(r * 255d), (byte)Math.Round(g * 255d), (byte)Math.Round(b * 255d));
            while (ComputeRelativeLuminance(adjusted) > MaxRelativeLuminanceForWhiteText && (adjusted.R > 0 || adjusted.G > 0 || adjusted.B > 0))
            {
                r *= 0.94d;
                g *= 0.94d;
                b *= 0.94d;
                adjusted = Color.FromRgb((byte)Math.Round(r * 255d), (byte)Math.Round(g * 255d), (byte)Math.Round(b * 255d));
            }

            color = adjusted;
        }

        // Prevent crushed near-black blobs while remaining well under the luminance cap.
        var maxChannel = Math.Max(color.R, Math.Max(color.G, color.B));
        if (maxChannel < MinChannelFloor)
        {
            var lift = MinChannelFloor - maxChannel;
            color = Color.FromRgb(
                (byte)Math.Min(255, color.R + lift),
                (byte)Math.Min(255, color.G + lift),
                (byte)Math.Min(255, color.B + lift));
        }

        return color;
    }

    internal static double ComputeRelativeLuminance(Color color)
    {
        static double Linearize(byte channel)
        {
            var s = channel / 255d;
            return s <= 0.04045d ? s / 12.92d : Math.Pow((s + 0.055d) / 1.055d, 2.4d);
        }

        return 0.2126d * Linearize(color.R) + 0.7152d * Linearize(color.G) + 0.0722d * Linearize(color.B);
    }

    private static Color CreateHarmoniousVariant(Color baseColor, float hueDelta, float lightScale)
    {
        new SKColor(baseColor.R, baseColor.G, baseColor.B).ToHsl(out var h, out var s, out var l);
        var nextHue = (h + hueDelta + 360f) % 360f;
        var nextLight = Math.Clamp(l * lightScale, 16f, 42f);
        var nextSat = s < 6f ? s : Math.Clamp(s * 0.95f, 20f, 76f);
        var sk = SKColor.FromHsl(nextHue, nextSat, nextLight);
        return ClampForWhiteTextLegibility(Color.FromRgb(sk.Red, sk.Green, sk.Blue));
    }

    private static float MinRgbDistanceSquared(Color candidate, IReadOnlyList<Color> existing)
    {
        var c = new Vector3(candidate.R, candidate.G, candidate.B);
        var min = float.MaxValue;
        for (var i = 0; i < existing.Count; i++)
        {
            var e = new Vector3(existing[i].R, existing[i].G, existing[i].B);
            var d = Vector3.DistanceSquared(c, e);
            if (d < min)
            {
                min = d;
            }
        }

        return min;
    }

    internal void ApplyPalette(Color[] nextPalette)
    {
        if (nextPalette.Length != PaletteColorCount)
        {
            throw new ArgumentException($"Expected {PaletteColorCount} palette colors.", nameof(nextPalette));
        }

        if (PalettesEqual(_currentPalette, nextPalette) && _transitionStartedMs is null)
        {
            return;
        }

        // Capture current blended palette so overlapping transitions never jump.
        var currentProgress = ComputeTransitionProgress(out _);
        var snapshot = BlendPaletteColors(_previousPalette, _currentPalette, currentProgress);

        if (MotionPreferences.AnimationsEnabled)
        {
            _previousPalette = snapshot;
            _currentPalette = [.. nextPalette];
            _transitionStartedMs = NowMilliseconds();
        }
        else
        {
            _previousPalette = [.. nextPalette];
            _currentPalette = [.. nextPalette];
            _transitionStartedMs = null;
        }

        _lastSteadyFrameAt = null;
        ++_frameRevision;
        _frameReady = false;
        UpdateAnimationState();

        // Wake immediately from steady timer sleep so palette crossfade runs smoothly.
        if (_animationRunning
            && _transitionStartedMs is not null
            && _steadyTimer?.IsEnabled == true
            && TopLevel.GetTopLevel(this) is { } topLevel)
        {
            _steadyTimer.Stop();
            ScheduleAnimationFrame(topLevel, ++_animationRevision);
        }

        RequestFrame();
        InvalidateVisual();
    }

    private static bool PalettesEqual(Color[] a, Color[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }

    internal double ComputeTransitionProgress(out bool completed)
    {
        if (!MotionPreferences.AnimationsEnabled || _transitionStartedMs is not { } startedMs)
        {
            completed = true;
            return 1d;
        }

        var raw = Math.Clamp((NowMilliseconds() - startedMs) / PaletteTransitionMilliseconds, 0d, 1d);
        completed = raw >= 1d;
        return raw * raw * (3d - 2d * raw);
    }

    private double NowMilliseconds() => ElapsedMillisecondsOverride?.Invoke() ?? _clock.Elapsed.TotalMilliseconds;

    private double ResolveRenderSeconds() =>
        MotionPreferences.AnimationsEnabled ? NowMilliseconds() / 1000d : _frozenSeconds;

    private static Vector3[] BlendPalette(Color[] from, Color[] to, double t)
    {
        var blended = new Vector3[PaletteColorCount];
        var tf = (float)t;
        for (var i = 0; i < PaletteColorCount; i++)
        {
            var a = from[i];
            var b = to[i];
            blended[i] = new Vector3(
                (a.R + (b.R - a.R) * tf) / 255f,
                (a.G + (b.G - a.G) * tf) / 255f,
                (a.B + (b.B - a.B) * tf) / 255f);
        }

        return blended;
    }

    private static Color[] BlendPaletteColors(Color[] from, Color[] to, double t)
    {
        var blended = new Color[PaletteColorCount];
        for (var i = 0; i < PaletteColorCount; i++)
        {
            var a = from[i];
            var b = to[i];
            blended[i] = Color.FromRgb(
                (byte)Math.Round(a.R + (b.R - a.R) * t),
                (byte)Math.Round(a.G + (b.G - a.G) * t),
                (byte)Math.Round(a.B + (b.B - a.B) * t));
        }

        return blended;
    }

    private void OnGpuBackendObserved(bool useGpu)
    {
        var next = useGpu ? 1 : -1;
        if (Interlocked.CompareExchange(ref _gpuBackendState, next, 0) != 0)
        {
            return;
        }

        if (useGpu)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_attached)
                {
                    return;
                }

                _cachedFrame?.Dispose();
                _cachedFrame = null;
                _frameReady = true;
            }, DispatcherPriority.Background);
        }
    }

    private void MarkFrameDirty()
    {
        ++_frameRevision;
        _frameReady = false;
        if (Volatile.Read(ref _gpuBackendState) == 1)
        {
            InvalidateVisual();
            return;
        }

        RequestFrame();
    }

    private void RequestFrame()
    {
        if (Volatile.Read(ref _gpuBackendState) == 1)
        {
            if (!IsVisibleForRender()
                || Bounds.Width <= 0
                || Bounds.Height <= 0)
            {
                return;
            }

            ComputeTransitionProgress(out var transitionDone);
            if (transitionDone && _transitionStartedMs is not null)
            {
                _transitionStartedMs = null;
                _previousPalette = _currentPalette;
            }

            _frozenSeconds = NowMilliseconds() / 1000d;
            FramesBuilt++;
            LastFrameBuiltOnUiThread = false;
            InvalidateVisual();
            return;
        }

        if (_frameReady && !MotionPreferences.AnimationsEnabled)
        {
            return;
        }

        if (!IsVisibleForRender()
            || Bounds.Width <= 0
            || Bounds.Height <= 0)
        {
            return;
        }

        _frameRequested = true;
        if (_buildingFrame)
        {
            return;
        }

        _frameRequested = false;
        _buildingFrame = true;

        var revision = _frameRevision;
        var bounds = new Rect(Bounds.Size);
        var transition = ComputeTransitionProgress(out var completed);
        var palette = BlendPalette(_previousPalette, _currentPalette, transition);
        var seconds = ResolveRenderSeconds();

        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            TrendingFlowFrame? generated = null;
            var onUiThread = false;
            try
            {
                onUiThread = Dispatcher.UIThread.CheckAccess();
                generated = TrendingFlowCpuField.CreateFrame(bounds, palette, seconds);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                StartupLog.Write("home.trending.backdrop.frame.failed", error);
            }

            var frameToPublish = generated;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    if (frameToPublish is not null && revision == _frameRevision && IsVisibleForRender())
                    {
                        _cachedFrame?.Dispose();
                        _cachedFrame = frameToPublish;
                        frameToPublish = null;
                        _frameReady = true;
                        FramesBuilt++;
                        LastFrameBuiltOnUiThread = onUiThread;
                        if (completed && _transitionStartedMs is not null)
                        {
                            _transitionStartedMs = null;
                            _previousPalette = _currentPalette;
                        }

                        InvalidateVisual();
                    }
                }
                finally
                {
                    frameToPublish?.Dispose();
                    _buildingFrame = false;
                    if (_frameRequested && IsVisibleForRender())
                    {
                        _frameRequested = false;
                        Dispatcher.UIThread.Post(RequestFrame, DispatcherPriority.Background);
                    }
                }
            }, DispatcherPriority.Render);
        }, null);
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => MotionPreferences_Changed(sender, e));
            return;
        }

        if (!MotionPreferences.AnimationsEnabled)
        {
            var wasTransitioning = _transitionStartedMs is not null;
            _frozenSeconds = NowMilliseconds() / 1000d;
            _transitionStartedMs = null;
            _previousPalette = _currentPalette;
            ++_frameRevision;
            _frameRequested = false;
            _frameReady = HasCachedFrame && !wasTransitioning;

            UpdateAnimationState();
            InvalidateVisual();
        }
        else
        {
            ++_frameRevision;
            _frameReady = false;
            UpdateAnimationState();
            RequestFrame();
        }
    }

    private void AncestorVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == OpacityProperty)
        {
            UpdateAnimationState();
        }
    }

    private void HostWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty)
        {
            UpdateAnimationState();
        }
    }

    private bool IsEffectivelyOpaque()
    {
        if (Opacity <= 0.001)
        {
            return false;
        }

        for (var i = 0; i < _visibilityAncestors.Count; i++)
        {
            if (_visibilityAncestors[i].Opacity <= 0.001)
            {
                return false;
            }
        }

        return true;
    }

    private bool IsVisibleForRender() =>
        _attached
        && IsEffectivelyVisible
        && IsEffectivelyOpaque()
        && _hostWindow?.WindowState != WindowState.Minimized;

    private void UpdateAnimationState()
    {
        var visible = IsVisibleForRender();
        if (visible && MotionPreferences.AnimationsEnabled)
        {
            StartAnimation();
        }
        else
        {
            StopAnimation();
        }

        if (!visible)
        {
            ++_frameRevision;
            _frameRequested = false;
        }
        else if (!_frameReady)
        {
            RequestFrame();
        }
    }

    private void StartAnimation()
    {
        if (_animationRunning)
        {
            return;
        }

        if (TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        _clock.Start();
        _animationRunning = true;
        _lastSteadyFrameAt = null;
        ScheduleAnimationFrame(topLevel, ++_animationRevision);
    }

    private void StopAnimation()
    {
        _clock.Stop();
        _steadyTimer?.Stop();
        _animationRunning = false;
        ++_animationRevision;
    }

    private void ScheduleAnimationFrame(TopLevel topLevel, int revision)
    {
        void OnFrame(TimeSpan timestamp)
        {
            if (!_animationRunning || revision != _animationRevision)
            {
                return;
            }

            var inTransition = _transitionStartedMs is not null;
            if (AnimationFrameSchedulerOverride is not null)
            {
                var due = inTransition
                    || _lastSteadyFrameAt is null
                    || timestamp < _lastSteadyFrameAt.Value
                    || (timestamp - _lastSteadyFrameAt.Value) >= SteadyFlowInterval;
                if (due && !_buildingFrame)
                {
                    _lastSteadyFrameAt = timestamp;
                    RequestFrame();
                }

                ScheduleAnimationFrame(topLevel, revision);
                return;
            }

            if (!_buildingFrame)
            {
                _lastSteadyFrameAt = timestamp;
                RequestFrame();
            }

            if (inTransition)
            {
                ScheduleAnimationFrame(topLevel, revision);
            }
            else
            {
                ScheduleNextSteadyTick(topLevel, revision);
            }
        }

        if (AnimationFrameSchedulerOverride is { } schedule)
        {
            schedule(OnFrame);
        }
        else
        {
            topLevel.RequestAnimationFrame(OnFrame);
        }
    }

    private void ScheduleNextSteadyTick(TopLevel topLevel, int revision)
    {
        if (_steadyTimer is null)
        {
            _steadyTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = SteadyFlowInterval };
            _steadyTimer.Tick += OnSteadyTimerTick;
        }

        _steadyTimer.Stop();
        _steadyTopLevel = topLevel;
        _steadyRevision = revision;
        _steadyTimer.Start();
    }

    private void OnSteadyTimerTick(object? sender, EventArgs e)
    {
        _steadyTimer?.Stop();
        var topLevel = _steadyTopLevel;
        var revision = _steadyRevision;
        if (topLevel is null || !_animationRunning || revision != _animationRevision)
        {
            return;
        }

        ScheduleAnimationFrame(topLevel, revision);
    }
}

/// <summary>
/// Ref-counted off-UI-thread CPU fallback frame for <see cref="TrendingFlowBackdrop"/>.
/// </summary>
internal sealed class TrendingFlowFrame(SKImage image) : IDisposable
{
    private int _references = 1;

    internal ICustomDrawOperation CreateOperation(Rect bounds)
    {
        Interlocked.Increment(ref _references);
        return new FrameOperation(bounds, this);
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _references) == 0)
        {
            image.Dispose();
        }
    }

    internal SKImage Image => image;

    private sealed class FrameOperation(Rect bounds, TrendingFlowFrame frame) : ICustomDrawOperation
    {
        private bool _disposed;
        [ThreadStatic] private static SKPaint? s_paint;

        public Rect Bounds { get; } = bounds;
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            frame.Dispose();
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
            {
                return;
            }

            using var lease = feature.Lease();
            var paint = s_paint ??= new SKPaint
            {
                IsDither = true,
                FilterQuality = SKFilterQuality.Low
            };
            paint.Color = SKColors.White.WithAlpha((byte)Math.Round(Math.Clamp(lease.CurrentOpacity, 0, 1) * 255));
            lease.SkCanvas.DrawImage(
                frame.Image,
                new SKRect((float)Bounds.Left, (float)Bounds.Top, (float)Bounds.Right, (float)Bounds.Bottom),
                paint);
        }
    }
}

/// <summary>
/// Off-UI-thread CPU evaluator matching <see cref="TrendingFlowGpuShader"/> for Headless and software Skia.
/// </summary>
internal static class TrendingFlowCpuField
{
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static TrendingFlowFrame CreateFrame(Rect bounds, ReadOnlySpan<Vector3> palette, double seconds)
    {
        const int width = 72;
        var aspect = bounds.Width > 0 ? bounds.Height / bounds.Width : 0.35d;
        var height = Math.Clamp((int)Math.Round(width * aspect), 18, 56);
        var info = new SKImageInfo(width, height, SKColorType.RgbaF16, SKAlphaType.Opaque);
        var values = ArrayPool<Half>.Shared.Rent(width * height * 4);
        try
        {
            var t = (float)seconds;
            var invWidth = 1f / width;
            var invHeight = 1f / height;

            var b0 = new Vector2(0.16f + 0.09f * MathF.Sin(0.23f * t), 0.24f + 0.12f * MathF.Cos(0.19f * t));
            var b1 = new Vector2(0.50f + 0.11f * MathF.Cos(0.21f * t + 1.1f), 0.20f + 0.13f * MathF.Sin(0.26f * t + 0.4f));
            var b2 = new Vector2(0.84f + 0.08f * MathF.Sin(0.27f * t + 2.3f), 0.26f + 0.12f * MathF.Cos(0.22f * t + 1.7f));
            var b3 = new Vector2(0.20f + 0.10f * MathF.Cos(0.25f * t + 3.0f), 0.78f + 0.11f * MathF.Sin(0.20f * t + 2.1f));
            var b4 = new Vector2(0.54f + 0.10f * MathF.Sin(0.22f * t + 4.2f), 0.76f + 0.12f * MathF.Cos(0.24f * t + 3.5f));
            var b5 = new Vector2(0.86f + 0.08f * MathF.Cos(0.29f * t + 5.1f), 0.74f + 0.11f * MathF.Sin(0.23f * t + 4.6f));

            var p0 = palette[0]; var p1 = palette[1]; var p2 = palette[2];
            var p3 = palette[3]; var p4 = palette[4]; var p5 = palette[5];
            var deepShadow = new Vector3(0.055f, 0.050f, 0.072f);
            var lumaWeights = new Vector3(0.2126f, 0.7152f, 0.0722f);
            var halfOne = (Half)1;
            const float invRadiusSq = 1f / 0.175f;

            for (var y = 0; y < height; y++)
            {
                var v = (y + 0.5f) * invHeight;
                var w2 = MathF.Cos(2.9f * v + 0.28f * t - 0.8f);
                var edgeDepth = 0.09f * MathF.Abs(v - 0.5f) * 2f;
                var rowOffset = y * width * 4;

                for (var x = 0; x < width; x++)
                {
                    var u = (x + 0.5f) * invWidth;
                    var w1 = MathF.Sin(3.6f * u - 0.34f * t + 0.5f);
                    var fx = u + 0.085f * MathF.Sin(2.8f * v + 0.31f * t + 1.1f * w1) + 0.042f * w2;
                    var fy = v + 0.110f * MathF.Sin(3.4f * u - 0.25f * t + 1.0f * w2) + 0.048f * w1;
                    var pos = new Vector2(fx, fy);

                    var k0 = MathF.Exp(-Vector2.DistanceSquared(pos, b0) * invRadiusSq);
                    var k1 = MathF.Exp(-Vector2.DistanceSquared(pos, b1) * invRadiusSq);
                    var k2 = MathF.Exp(-Vector2.DistanceSquared(pos, b2) * invRadiusSq);
                    var k3 = MathF.Exp(-Vector2.DistanceSquared(pos, b3) * invRadiusSq);
                    var k4 = MathF.Exp(-Vector2.DistanceSquared(pos, b4) * invRadiusSq);
                    var k5 = MathF.Exp(-Vector2.DistanceSquared(pos, b5) * invRadiusSq);

                    var total = k0 + k1 + k2 + k3 + k4 + k5 + 1e-4f;
                    var color = (p0 * k0 + p1 * k1 + p2 * k2 + p3 * k3 + p4 * k4 + p5 * k5) / total;

                    // Subtle flowing silk sheen slightly brighter behind the right-hand cover collage.
                    var sheen = 0.5f + 0.5f * MathF.Sin(6.4f * fx + 4.8f * fy - 0.33f * t + w1);
                    sheen *= sheen;
                    var rightLift = 0.88f + 0.20f * Ease(u);
                    color = color * rightLift + new Vector3(0.042f * sheen * rightLift);

                    // Subtle left-side legibility vignette behind title & description.
                    var leftMask = 1f - Ease(u / 0.62f);
                    color = Vector3.Lerp(color, deepShadow, 0.34f * leftMask + edgeDepth);

                    // Mild chroma boost keeping white text crisp.
                    var luma = Vector3.Dot(color, lumaWeights);
                    var chroma = color - new Vector3(luma);
                    if (chroma.LengthSquared() >= 0.0003f)
                    {
                        color = new Vector3(luma) + chroma * 1.12f;
                    }

                    color = Vector3.Clamp(color, Vector3.Zero, Vector3.One);

                    var offset = rowOffset + x * 4;
                    values[offset] = (Half)color.X;
                    values[offset + 1] = (Half)color.Y;
                    values[offset + 2] = (Half)color.Z;
                    values[offset + 3] = halfOne;
                }
            }

            var bytes = MemoryMarshal.AsBytes(values.AsSpan(0, width * height * 4));
            return new TrendingFlowFrame(SKImage.FromPixelCopy(info, bytes)
                ?? throw new InvalidOperationException("Could not copy trending flow frame pixels."));
        }
        finally
        {
            ArrayPool<Half>.Shared.Return(values);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Ease(float value)
    {
        var t = Math.Clamp(value, 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}

/// <summary>
/// Skia M88 SkSL GPU shader for <see cref="TrendingFlowBackdrop"/>, executed directly on the GPU
/// when a <see cref="GRContext"/> is available and falling back to <see cref="TrendingFlowCpuField"/> otherwise.
/// </summary>
internal static class TrendingFlowGpuShader
{
    private const string FlowSksl = """
        uniform float2 u_size;
        uniform float u_time;
        uniform float3 u_p0;
        uniform float3 u_p1;
        uniform float3 u_p2;
        uniform float3 u_p3;
        uniform float3 u_p4;
        uniform float3 u_p5;
        uniform float u_opacity;

        float ease(float v) {
            float t = clamp(v, 0.0, 1.0);
            return t * t * (3.0 - 2.0 * t);
        }

        half4 main(float2 p) {
            float u = p.x / max(u_size.x, 1.0);
            float v = p.y / max(u_size.y, 1.0);
            float t = u_time;

            float w1 = sin(3.6 * u - 0.34 * t + 0.5);
            float w2 = cos(2.9 * v + 0.28 * t - 0.8);
            float fx = u + 0.085 * sin(2.8 * v + 0.31 * t + 1.1 * w1) + 0.042 * w2;
            float fy = v + 0.110 * sin(3.4 * u - 0.25 * t + 1.0 * w2) + 0.048 * w1;
            float2 pos = float2(fx, fy);

            float2 b0 = float2(0.16 + 0.09 * sin(0.23 * t),       0.24 + 0.12 * cos(0.19 * t));
            float2 b1 = float2(0.50 + 0.11 * cos(0.21 * t + 1.1), 0.20 + 0.13 * sin(0.26 * t + 0.4));
            float2 b2 = float2(0.84 + 0.08 * sin(0.27 * t + 2.3), 0.26 + 0.12 * cos(0.22 * t + 1.7));
            float2 b3 = float2(0.20 + 0.10 * cos(0.25 * t + 3.0), 0.78 + 0.11 * sin(0.20 * t + 2.1));
            float2 b4 = float2(0.54 + 0.10 * sin(0.22 * t + 4.2), 0.76 + 0.12 * cos(0.24 * t + 3.5));
            float2 b5 = float2(0.86 + 0.08 * cos(0.29 * t + 5.1), 0.74 + 0.11 * sin(0.23 * t + 4.6));

            float invR2 = 1.0 / 0.175;
            float2 d0 = pos - b0; float k0 = exp(-dot(d0, d0) * invR2);
            float2 d1 = pos - b1; float k1 = exp(-dot(d1, d1) * invR2);
            float2 d2 = pos - b2; float k2 = exp(-dot(d2, d2) * invR2);
            float2 d3 = pos - b3; float k3 = exp(-dot(d3, d3) * invR2);
            float2 d4 = pos - b4; float k4 = exp(-dot(d4, d4) * invR2);
            float2 d5 = pos - b5; float k5 = exp(-dot(d5, d5) * invR2);

            float total = k0 + k1 + k2 + k3 + k4 + k5 + 0.0001;
            float3 color = (u_p0 * k0 + u_p1 * k1 + u_p2 * k2 + u_p3 * k3 + u_p4 * k4 + u_p5 * k5) / total;

            float sheen = 0.5 + 0.5 * sin(6.4 * fx + 4.8 * fy - 0.33 * t + w1);
            sheen = sheen * sheen;
            float rightLift = 0.88 + 0.20 * ease(u);
            color = color * rightLift + float3(0.042 * sheen * rightLift);

            float leftMask = 1.0 - ease(u / 0.62);
            float edgeDepth = 0.09 * abs(v - 0.5) * 2.0;
            float3 deepShadow = float3(0.055, 0.050, 0.072);
            color = mix(color, deepShadow, 0.34 * leftMask + edgeDepth);

            float3 lumaWeights = float3(0.2126, 0.7152, 0.0722);
            float luma = dot(color, lumaWeights);
            float3 chroma = color - float3(luma);
            if (dot(chroma, chroma) >= 0.0003) {
                color = float3(luma) + chroma * 1.12;
            }

            color = clamp(color, 0.0, 1.0) * u_opacity;
            return half4(half3(color), half(u_opacity));
        }
        """;

    private static readonly Lazy<SKRuntimeEffect?> FlowEffectLazy = new(Compile);
    [ThreadStatic] private static SKRuntimeEffectUniforms? s_uniforms;
    [ThreadStatic] private static SKRuntimeEffectChildren? s_children;
    [ThreadStatic] private static SKPaint? s_paint;
    [ThreadStatic] private static float[]? s_vec2;
    [ThreadStatic] private static float[]? s_vec3;

    internal static SKRuntimeEffect? Effect => FlowEffectLazy.Value;
    internal static bool IsSupported => Effect is not null;

    private static SKRuntimeEffect? Compile()
    {
        try
        {
            var effect = SKRuntimeEffect.Create(FlowSksl, out var errors);
            if (effect is null && !string.IsNullOrWhiteSpace(errors))
            {
                StartupLog.Write($"home.trending.gpu.shader.failed: {errors}");
            }

            return effect;
        }
        catch (Exception error)
        {
            StartupLog.Write("home.trending.gpu.shader.exception", error);
            return null;
        }
    }

    internal static ICustomDrawOperation CreateOperation(
        Rect bounds,
        Vector3[] palette,
        double seconds,
        TrendingFlowFrame? fallbackFrame,
        Action<bool>? onBackendObserved)
    {
        return new GpuFlowOperation(
            bounds,
            palette,
            seconds,
            fallbackFrame?.CreateOperation(bounds),
            onBackendObserved);
    }

    internal static SKShader? TryCreateShader(
        Rect bounds,
        Color[] palette,
        double seconds,
        float opacity = 1f)
    {
        var effect = Effect;
        if (effect is null || palette.Length != TrendingFlowBackdrop.PaletteColorCount)
        {
            return null;
        }

        var vecPalette = new Vector3[TrendingFlowBackdrop.PaletteColorCount];
        for (var i = 0; i < vecPalette.Length; i++)
        {
            vecPalette[i] = new Vector3(palette[i].R / 255f, palette[i].G / 255f, palette[i].B / 255f);
        }

        return CreateBoundShader(effect, bounds, vecPalette, seconds, opacity);
    }

    private static SKShader? CreateBoundShader(
        SKRuntimeEffect effect,
        Rect bounds,
        Vector3[] palette,
        double seconds,
        float opacity)
    {
        var uniforms = s_uniforms ??= new SKRuntimeEffectUniforms(effect);
        var children = s_children ??= new SKRuntimeEffectChildren(effect);
        var v2 = s_vec2 ??= new float[2];
        var v3 = s_vec3 ??= new float[3];

        v2[0] = (float)bounds.Width;
        v2[1] = (float)bounds.Height;
        uniforms["u_size"] = v2;
        uniforms["u_time"] = (float)seconds;
        uniforms["u_opacity"] = opacity;

        SetVec3(uniforms, v3, "u_p0", palette[0]);
        SetVec3(uniforms, v3, "u_p1", palette[1]);
        SetVec3(uniforms, v3, "u_p2", palette[2]);
        SetVec3(uniforms, v3, "u_p3", palette[3]);
        SetVec3(uniforms, v3, "u_p4", palette[4]);
        SetVec3(uniforms, v3, "u_p5", palette[5]);

        return effect.ToShader(isOpaque: opacity >= 0.999f, uniforms, children);
    }

    private static bool DrawWithEffect(
        SKCanvas canvas,
        SKRuntimeEffect effect,
        Rect bounds,
        Vector3[] palette,
        double seconds,
        float opacity)
    {
        using var shader = CreateBoundShader(effect, bounds, palette, seconds, opacity);
        if (shader is null)
        {
            return false;
        }

        var paint = s_paint ??= new SKPaint
        {
            IsDither = true,
            FilterQuality = SKFilterQuality.Low
        };
        paint.Shader = shader;
        try
        {
            canvas.DrawRect(
                new SKRect((float)bounds.Left, (float)bounds.Top, (float)bounds.Right, (float)bounds.Bottom),
                paint);
        }
        finally
        {
            paint.Shader = null;
        }

        return true;
    }

    private static void SetVec3(SKRuntimeEffectUniforms uniforms, float[] buffer, string name, Vector3 color)
    {
        buffer[0] = color.X;
        buffer[1] = color.Y;
        buffer[2] = color.Z;
        uniforms[name] = buffer;
    }

    private sealed class GpuFlowOperation(
        Rect bounds,
        Vector3[] palette,
        double seconds,
        ICustomDrawOperation? fallbackOperation,
        Action<bool>? onBackendObserved) : ICustomDrawOperation
    {
        private bool _disposed;

        public Rect Bounds { get; } = bounds;
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            fallbackOperation?.Dispose();
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
            {
                onBackendObserved?.Invoke(false);
                fallbackOperation?.Render(context);
                return;
            }

            var drawnOnGpu = false;
            using (var lease = feature.Lease())
            {
                if (lease.GrContext is not null && Effect is { } effect)
                {
                    var opacity = (float)Math.Clamp(lease.CurrentOpacity, 0, 1);
                    drawnOnGpu = DrawWithEffect(lease.SkCanvas, effect, Bounds, palette, seconds, opacity);
                }
            }

            if (drawnOnGpu)
            {
                onBackendObserved?.Invoke(true);
                return;
            }

            onBackendObserved?.Invoke(false);
            fallbackOperation?.Render(context);
        }
    }
}
