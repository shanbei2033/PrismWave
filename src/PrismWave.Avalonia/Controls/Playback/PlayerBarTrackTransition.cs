using System.Buffers;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PrismWave_WinUI.Models;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Playback;

/// <summary>Directional classification for BottomPlayerBar track-change motion.</summary>
internal enum TrackTransitionDirection
{
    Previous = -1,
    Direct = 0,
    Next = 1
}

/// <summary>Evaluated visual pose for all outgoing and incoming BottomPlayerBar track layers.</summary>
internal readonly record struct TrackTransitionPose(
    double OutgoingCoverScale,
    double OutgoingCoverOpacity,
    bool OutgoingCoverVisible,
    double IncomingCoverTranslateX,
    double IncomingCoverScale,
    double IncomingCoverOpacity,
    double OutgoingTextTranslateX,
    double OutgoingTextOpacity,
    bool OutgoingTextVisible,
    double IncomingTitleTranslateX,
    double IncomingTitleOpacity,
    double IncomingSubtitleTranslateX,
    double IncomingSubtitleOpacity,
    bool IsCompleted);

/// <summary>Evaluated state for the floating glass ambient tint crossfade.</summary>
internal readonly record struct AmbientTintState(Color Color, double Strength, bool IsCompleted);

/// <summary>
/// Pure transition math, direction resolution, and off-UI-thread dominant cover color
/// extraction for <see cref="BottomPlayerBar"/>.
/// </summary>
internal static class PlayerBarTrackTransition
{
    internal const double OutgoingCoverDurationMs = 220d;
    internal const double IncomingCoverDurationMs = 260d;
    internal const double OutgoingTextDurationMs = 180d;
    internal const double IncomingTextDurationMs = 240d;
    internal const double SubtitleStaggerMs = 30d;
    internal const double TotalDurationMs = 270d;
    internal const double SlideDistancePx = 8d;
    internal const double OutgoingCoverEndScale = 0.92d;
    internal const double IncomingCoverStartScale = 0.94d;
    internal const double TintCrossfadeDurationMs = 400d;
    internal const double MaxAmbientTintAlpha = 0.09d;
    internal const double MaxFrameDeltaMs = 1000d / 30d;

    internal static readonly TimeSpan LoadingDebounceDuration = TimeSpan.FromMilliseconds(120);
    internal static readonly TimeSpan TrackSwitchDebounceWindow = TimeSpan.FromMilliseconds(350);
    internal static readonly TimeSpan DirectionHintWindow = TimeSpan.FromMilliseconds(600);

    private static readonly SplineEasing TextSplineEasing = new(0.22, 1, 0.36, 1);
    private const int MaxCachedTintEntries = 256;
    private static readonly ConcurrentDictionary<string, Color> TintColorCache = new(StringComparer.Ordinal);

    internal static double EaseCover(double t)
    {
        var clamped = Math.Clamp(t, 0d, 1d);
        var inverse = 1d - clamped;
        return 1d - inverse * inverse * inverse;
    }

    internal static double EaseText(double t) => TextSplineEasing.Ease(Math.Clamp(t, 0d, 1d));

    /// <summary>
    /// Determines whether two track snapshots represent the same logical song (e.g., an online
    /// track updating its resolved stream/cache path or album metadata mid-playback).
    /// </summary>
    internal static bool IsSameLogicalTrack(TrackModel? previous, TrackModel? current)
    {
        if (ReferenceEquals(previous, current)) return true;
        if (previous is null || current is null) return false;
        if (!string.IsNullOrWhiteSpace(previous.Id)
            && string.Equals(previous.Id, current.Id, StringComparison.Ordinal))
        {
            if (string.Equals(previous.Path, current.Path, StringComparison.OrdinalIgnoreCase)
                || previous.IsRemote
                || current.IsRemote
                || (string.Equals(previous.Title, current.Title, StringComparison.Ordinal)
                    && string.Equals(previous.Artist, current.Artist, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Computes an allocation-free 64-bit FNV-1a signature over queue track identities so
    /// switching queues (direct pick from another list) is never mistaken for an in-queue skip.
    /// </summary>
    internal static ulong ComputeQueueSignature(IReadOnlyList<TrackModel>? queue)
    {
        if (queue is null || queue.Count == 0) return 0UL;
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offsetBasis;
        hash ^= (ulong)queue.Count;
        hash *= prime;
        for (var i = 0; i < queue.Count; i++)
        {
            var track = queue[i];
            hash = HashString(hash, track.Id, prime);
            hash ^= 0x1Fu;
            hash *= prime;
            hash = HashString(hash, track.Path, prime);
            hash ^= 0x1Eu;
            hash *= prime;
        }

        return hash == 0UL ? 1UL : hash;
    }

    private static ulong HashString(ulong hash, string? value, ulong prime)
    {
        if (string.IsNullOrEmpty(value)) return hash;
        for (var i = 0; i < value.Length; i++)
        {
            hash ^= value[i];
            hash *= prime;
        }

        return hash;
    }

    /// <summary>
    /// Resolves whether a track change should animate as Next (+1), Previous (-1), or Direct (0).
    /// </summary>
    internal static TrackTransitionDirection ResolveDirection(
        TrackTransitionDirection? explicitHint,
        int previousQueueIndex,
        int currentQueueIndex,
        int previousQueueCount,
        int currentQueueCount,
        ulong previousQueueSignature,
        ulong currentQueueSignature,
        bool hadPreviousTrack)
    {
        if (!hadPreviousTrack) return TrackTransitionDirection.Direct;
        if (explicitHint is { } hint && hint != TrackTransitionDirection.Direct) return hint;

        var sameQueue = previousQueueSignature != 0UL
            && previousQueueSignature == currentQueueSignature
            && previousQueueCount == currentQueueCount
            && currentQueueCount >= 2;
        if (!sameQueue || previousQueueIndex < 0 || currentQueueIndex < 0 || previousQueueIndex == currentQueueIndex)
        {
            return TrackTransitionDirection.Direct;
        }

        if (previousQueueIndex == currentQueueCount - 1 && currentQueueIndex == 0)
        {
            return TrackTransitionDirection.Next;
        }

        if (previousQueueIndex == 0 && currentQueueIndex == currentQueueCount - 1 && currentQueueCount > 2)
        {
            return TrackTransitionDirection.Previous;
        }

        return currentQueueIndex > previousQueueIndex
            ? TrackTransitionDirection.Next
            : TrackTransitionDirection.Previous;
    }

    /// <summary>Evaluates all layer transforms and opacities at <paramref name="elapsedMs"/>.</summary>
    internal static TrackTransitionPose EvaluatePose(
        double elapsedMs,
        TrackTransitionDirection direction,
        bool hasOutgoingCover,
        bool hasOutgoingText)
    {
        var t = Math.Max(0d, elapsedMs);
        var dir = (int)direction;

        var outCoverProgress = Math.Clamp(t / OutgoingCoverDurationMs, 0d, 1d);
        var outCoverEase = EaseCover(outCoverProgress);
        var outCoverScale = 1d + (OutgoingCoverEndScale - 1d) * outCoverEase;
        // Ease-in fade keeps the outgoing cover opaque while the incoming cover establishes,
        // preventing any brief dip where the music-note placeholder bleeds through.
        var outCoverOpacity = 1d - outCoverProgress * outCoverProgress;
        var outCoverVisible = hasOutgoingCover && outCoverProgress < 1d && outCoverOpacity > 0.001d;

        var inCoverProgress = Math.Clamp(t / IncomingCoverDurationMs, 0d, 1d);
        var inCoverEase = EaseCover(inCoverProgress);
        var inCoverTranslateX = dir * SlideDistancePx * (1d - inCoverEase);
        var inCoverScale = IncomingCoverStartScale + (1d - IncomingCoverStartScale) * inCoverEase;
        var inCoverOpacity = inCoverEase;

        var outTextProgress = Math.Clamp(t / OutgoingTextDurationMs, 0d, 1d);
        var outTextEase = EaseText(outTextProgress);
        var outTextTranslateX = -dir * SlideDistancePx * outTextEase;
        var outTextOpacity = 1d - outTextEase;
        var outTextVisible = hasOutgoingText && outTextProgress < 1d && outTextOpacity > 0.001d;

        var inTitleProgress = Math.Clamp(t / IncomingTextDurationMs, 0d, 1d);
        var inTitleEase = EaseText(inTitleProgress);
        var inTitleTranslateX = dir * SlideDistancePx * (1d - inTitleEase);
        var inTitleOpacity = inTitleEase;

        var inSubtitleProgress = Math.Clamp((t - SubtitleStaggerMs) / IncomingTextDurationMs, 0d, 1d);
        var inSubtitleEase = EaseText(inSubtitleProgress);
        var inSubtitleTranslateX = dir * SlideDistancePx * (1d - inSubtitleEase);
        var inSubtitleOpacity = inSubtitleEase;

        return new TrackTransitionPose(
            OutgoingCoverScale: outCoverScale,
            OutgoingCoverOpacity: outCoverVisible ? outCoverOpacity : 0d,
            OutgoingCoverVisible: outCoverVisible,
            IncomingCoverTranslateX: inCoverTranslateX,
            IncomingCoverScale: inCoverScale,
            IncomingCoverOpacity: inCoverOpacity,
            OutgoingTextTranslateX: outTextTranslateX,
            OutgoingTextOpacity: outTextVisible ? outTextOpacity : 0d,
            OutgoingTextVisible: outTextVisible,
            IncomingTitleTranslateX: inTitleTranslateX,
            IncomingTitleOpacity: inTitleOpacity,
            IncomingSubtitleTranslateX: inSubtitleTranslateX,
            IncomingSubtitleOpacity: inSubtitleOpacity,
            IsCompleted: t >= TotalDurationMs);
    }

    /// <summary>Evaluates the 400ms smooth ambient tint crossfade.</summary>
    internal static AmbientTintState EvaluateTintCrossfade(
        Color fromColor,
        double fromStrength,
        Color targetColor,
        double targetStrength,
        double elapsedMs)
    {
        var progress = Math.Clamp(Math.Max(0d, elapsedMs) / TintCrossfadeDurationMs, 0d, 1d);
        var eased = progress * progress * (3d - 2d * progress);
        var r = (byte)Math.Clamp((int)Math.Round(fromColor.R + (targetColor.R - fromColor.R) * eased), 0, 255);
        var g = (byte)Math.Clamp((int)Math.Round(fromColor.G + (targetColor.G - fromColor.G) * eased), 0, 255);
        var b = (byte)Math.Clamp((int)Math.Round(fromColor.B + (targetColor.B - fromColor.B) * eased), 0, 255);
        var strength = Math.Clamp(fromStrength + (targetStrength - fromStrength) * eased, 0d, 1d);
        return new AmbientTintState(Color.FromRgb(r, g, b), strength, progress >= 1d);
    }

    internal static bool TryGetCachedTintColor(string source, out Color color) =>
        TintColorCache.TryGetValue(source, out color);

    internal static void CacheTintColor(string source, Color color)
    {
        if (TintColorCache.Count >= MaxCachedTintEntries)
        {
            TintColorCache.Clear();
        }

        TintColorCache[source] = color;
    }

    internal static void ClearTintCacheForTests() => TintColorCache.Clear();

    /// <summary>
    /// Extracts a restrained dominant accent color from an already-decoded <see cref="Bitmap"/>.
    /// Designed to run exclusively off the UI thread with zero native Skia surface allocations.
    /// </summary>
    internal static Color? ExtractAmbientTintColor(Bitmap source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        PixelSize size;
        PixelFormat? format;
        try
        {
            size = source.PixelSize;
            format = source.Format;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }

        if (size.Width <= 0 || size.Height <= 0) return null;
        var isRgbaOrder = format == PixelFormats.Rgba8888 || format == PixelFormats.Rgb32;
        var rowBytes = checked(size.Width * 4);
        var byteCount = checked(rowBytes * size.Height);
        var buffer = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                source.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), byteCount, rowBytes);
            }
            finally
            {
                handle.Free();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return ExtractAmbientTintColor(buffer.AsSpan(0, byteCount), size.Width, size.Height, rowBytes, isRgbaOrder);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Pure 32-bit pixel dominant swatch extraction using a stack-allocated 8x8x8 color histogram
    /// and HSL tone-mapping suitable for dark frosted glass overlays.
    /// </summary>
    internal static Color? ExtractAmbientTintColor(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int rowBytes,
        bool isRgbaOrder = false)
    {
        if (width <= 0 || height <= 0 || rowBytes < width * 4 || pixels.Length < height * rowBytes)
        {
            return null;
        }

        const int bins = 8 * 8 * 8;
        Span<Vector3> sums = stackalloc Vector3[bins];
        Span<int> counts = stackalloc int[bins];
        sums.Clear();
        counts.Clear();

        var stepX = Math.Max(1, width / 24);
        var stepY = Math.Max(1, height / 24);
        var totalSamples = 0;

        for (var y = 0; y < height; y += stepY)
        {
            var rowOffset = y * rowBytes;
            for (var x = 0; x < width; x += stepX)
            {
                var offset = rowOffset + x * 4;
                var a = pixels[offset + 3];
                if (a < 32) continue;

                var c0 = pixels[offset];
                var g = pixels[offset + 1];
                var c2 = pixels[offset + 2];
                var r = isRgbaOrder ? c0 : c2;
                var b = isRgbaOrder ? c2 : c0;
                if (a < 255)
                {
                    var invAlpha = 255f / a;
                    r = (byte)Math.Clamp((int)(r * invAlpha), 0, 255);
                    g = (byte)Math.Clamp((int)(g * invAlpha), 0, 255);
                    b = (byte)Math.Clamp((int)(b * invAlpha), 0, 255);
                }

                var bin = (r >> 5) * 64 + (g >> 5) * 8 + (b >> 5);
                sums[bin] += new Vector3(r, g, b);
                counts[bin]++;
                totalSamples++;
            }
        }

        if (totalSamples == 0) return null;

        var bestScore = -1f;
        var bestRgb = new Vector3(96f, 102f, 114f);
        for (var bin = 0; bin < bins; bin++)
        {
            var count = counts[bin];
            if (count == 0) continue;

            var avg = sums[bin] / count;
            var maxChannel = MathF.Max(avg.X, MathF.Max(avg.Y, avg.Z));
            var minChannel = MathF.Min(avg.X, MathF.Min(avg.Y, avg.Z));
            var chroma = maxChannel - minChannel;
            // Favor rich album accents over dark letterboxing while respecting overall dominance.
            var luminance = (maxChannel + minChannel) * 0.5f;
            var midToneBoost = luminance is >= 24f and <= 235f ? 1.15f : 0.72f;
            var score = MathF.Sqrt(count) * (1f + chroma / 85f) * midToneBoost;
            if (score <= bestScore) continue;

            bestScore = score;
            bestRgb = avg;
        }

        var raw = new SKColor(
            (byte)Math.Clamp((int)MathF.Round(bestRgb.X), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(bestRgb.Y), 0, 255),
            (byte)Math.Clamp((int)MathF.Round(bestRgb.Z), 0, 255));
        raw.ToHsl(out var hue, out var saturation, out var lightness);

        SKColor tuned;
        if (saturation < 8f || lightness is < 4f or > 96f)
        {
            tuned = SKColor.FromHsl(hue, 0f, Math.Clamp(lightness, 46f, 68f));
        }
        else
        {
            var targetSaturation = Math.Clamp(saturation * 1.15f, 28f, 76f);
            var targetLightness = Math.Clamp(lightness, 44f, 64f);
            tuned = SKColor.FromHsl(hue, targetSaturation, targetLightness);
        }

        return Color.FromRgb(tuned.Red, tuned.Green, tuned.Blue);
    }
}
