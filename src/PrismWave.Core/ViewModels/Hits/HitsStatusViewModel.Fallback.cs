using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;

namespace PrismWave_WinUI.ViewModels.Hits;

public sealed partial class HitsStatusViewModel
{
    private const double ChinaFallbackDurationToleranceSeconds = 10.0;
    private static readonly string[] ChinaFallbackProviders =
        ["netease", "qq", "kuwo", "migu", "kugou"];

    private bool HasActiveFallback()
    {
        lock (_ctsGate)
        {
            return _fallback is not null;
        }
    }

    private void StartChinaBypass(HitsScheduleItemModel item)
    {
        CancelFallback();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = cts.Token;
        lock (_ctsGate)
        {
            _fallback = cts;
        }

        _ = ResolveChinaBypassAsync(item, cts, token);
    }

    private void StartFallback(HitsScheduleItemModel item)
    {
        CancellationTokenSource cts;
        CancellationToken token;
        lock (_ctsGate)
        {
            if (_fallback is not null)
            {
                return;
            }

            cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            token = cts.Token;
            _fallback = cts;
        }

        _ = TryFallbackAsync(item, cts, token);
    }

    private void CancelFallback()
    {
        CancellationTokenSource? source;
        lock (_ctsGate)
        {
            source = _fallback;
            _fallback = null;
        }

        if (source is null)
        {
            return;
        }

        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            source.Dispose();
        }
    }

    private void ReleaseOwnedFallback(CancellationTokenSource cts)
    {
        bool owned;
        lock (_ctsGate)
        {
            owned = ReferenceEquals(_fallback, cts);
            if (owned)
            {
                _fallback = null;
            }
        }

        if (owned)
        {
            cts.Dispose();
        }
    }

    private void CancelNextTrackPrewarm()
    {
        CancellationTokenSource? source;
        lock (_ctsGate)
        {
            _prewarmedNextTrackId = null;
            source = _nextTrackPrewarm;
            _nextTrackPrewarm = null;
        }

        if (source is null)
        {
            return;
        }

        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            source.Dispose();
        }
    }

    private void ScheduleNextTrackPrewarmIfNeeded()
    {
        if (_audioCache is null || !IsSessionActive || IsPaused || NextTrack is null)
        {
            return;
        }

        var nextItem = NextTrack;
        lock (_ctsGate)
        {
            if (string.Equals(_prewarmedNextTrackId, nextItem.Track.Id, StringComparison.Ordinal))
            {
                return;
            }
        }

        CancelNextTrackPrewarm();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = cts.Token;
        lock (_ctsGate)
        {
            _prewarmedNextTrackId = nextItem.Track.Id;
            _nextTrackPrewarm = cts;
        }

        _ = PrewarmNextTrackAsync(nextItem, cts, token);
    }

    private async Task PrewarmNextTrackAsync(
        HitsScheduleItemModel nextItem,
        CancellationTokenSource cts,
        CancellationToken token)
    {
        var succeeded = false;
        try
        {
            if (_audioCache is null || token.IsCancellationRequested || !IsSessionActive || IsPaused)
            {
                return;
            }

            var canonicalTrack = CreateCanonicalCacheTrack(nextItem);
            if (_audioCache.TryGetCachedTrack(canonicalTrack) is not null)
            {
                succeeded = true;
                return;
            }

            OnlinePlaybackResolution? resolution = null;
            if (!IsAudiusTrack(nextItem.Track)
                && IsHttpPlaybackUrl(nextItem.Track.PlaybackUrl))
            {
                resolution = new OnlinePlaybackResolution(
                    nextItem.Track.PlaybackUrl!,
                    nextItem.Track.Provider,
                    ProviderTrackId: null,
                    PlaybackHeaders: nextItem.Track.PlaybackHeaders,
                    CoverUrl: nextItem.Track.CoverPath,
                    DurationSeconds: nextItem.Track.DurationSeconds);
            }
            else if (_providers is not null)
            {
                resolution = await ResolveChinaSuiteAsync(nextItem.Track, token);
                if (resolution is null
                    && !_audiusCooldown.IsDegraded(AudiusHost)
                    && IsHttpPlaybackUrl(nextItem.Track.PlaybackUrl))
                {
                    resolution = new OnlinePlaybackResolution(
                        nextItem.Track.PlaybackUrl!,
                        nextItem.Track.Provider,
                        ProviderTrackId: null,
                        PlaybackHeaders: nextItem.Track.PlaybackHeaders,
                        CoverUrl: nextItem.Track.CoverPath,
                        DurationSeconds: nextItem.Track.DurationSeconds);
                }
            }
            else if (IsHttpPlaybackUrl(nextItem.Track.PlaybackUrl))
            {
                resolution = new OnlinePlaybackResolution(
                    nextItem.Track.PlaybackUrl!,
                    nextItem.Track.Provider,
                    ProviderTrackId: null,
                    PlaybackHeaders: nextItem.Track.PlaybackHeaders,
                    CoverUrl: nextItem.Track.CoverPath,
                    DurationSeconds: nextItem.Track.DurationSeconds);
            }

            if (resolution is null || token.IsCancellationRequested || !IsSessionActive || IsPaused)
            {
                return;
            }

            // Store under the active user quality preference key so SyncPlayback.TryGetCachedTrack
            // always hits on slot rollover even when a China fallback delivers High/Standard MP3.
            var cacheResolution = resolution with { Quality = OnlineQualityPreference.Lossless };
            await _audioCache.CacheAsync(canonicalTrack, cacheResolution, token);
            succeeded = _audioCache.TryGetCachedTrack(canonicalTrack) is not null;
            if (succeeded)
            {
                StartupLog.Write($"hits.prewarm.ready: id={nextItem.Track.Id}, provider={resolution.Provider}");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            StartupLog.Write($"hits.prewarm.failed: id={nextItem.Track.Id}, {ex.GetType().Name}");
        }
        finally
        {
            bool owned;
            lock (_ctsGate)
            {
                owned = ReferenceEquals(_nextTrackPrewarm, cts);
                if (owned)
                {
                    _nextTrackPrewarm = null;
                    if (!succeeded
                        && !token.IsCancellationRequested
                        && string.Equals(_prewarmedNextTrackId, nextItem.Track.Id, StringComparison.Ordinal))
                    {
                        _prewarmedNextTrackId = null;
                    }
                }
            }

            if (owned)
            {
                cts.Dispose();
            }
        }
    }

    private async Task ResolveChinaBypassAsync(
        HitsScheduleItemModel item,
        CancellationTokenSource cts,
        CancellationToken token)
    {
        try
        {
            var result = await ResolveChinaSuiteAsync(item.Track, token);
            if (token.IsCancellationRequested || !IsSessionActive || IsPaused || CurrentTrack != item)
            {
                return;
            }

            var nowUtc = _timeProvider.GetUtcNow();
            if (result is not null)
            {
                var resolvedTrack = ApplyHitsResolution(item.Track, result);
                if (!TryComputeLiveOffsetSeconds(item, nowUtc, resolvedTrack.DurationSeconds, out var liveOffset))
                {
                    return;
                }

                CancelFallback();
                SetPendingSeek(item.Track.Id, liveOffset);
                _playbackSession.PlayLive(resolvedTrack, liveOffset);
                return;
            }

            // If no China match exists at all, fall back to the direct Audius stream so playback still has a chance.
            if (!TryComputeLiveOffsetSeconds(item, nowUtc, item.Track.DurationSeconds, out var directOffset))
            {
                return;
            }

            CancelFallback();
            SetPendingSeek(item.Track.Id, directOffset);
            _playbackSession.PlayLive(item.Track, directOffset);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            StartupLog.Write($"hits.bypass.failed: {ex.GetType().Name}");
        }
        finally
        {
            ReleaseOwnedFallback(cts);
        }
    }

    private async Task TryFallbackAsync(
        HitsScheduleItemModel item,
        CancellationTokenSource cts,
        CancellationToken token)
    {
        try
        {
            if (!HasSessionError)
            {
                await Task.Delay(900, token);
                if (!token.IsCancellationRequested && (_playbackSession.IsLoading || HasSessionError))
                {
                    _audiusCooldown.RecordTransportFailure(AudiusHost);
                }
            }
            else
            {
                _audiusCooldown.RecordTransportFailure(AudiusHost);
            }

            // Keep the original stream opening while domestic providers look for
            // a matching recording. A search miss must never stop that stream.
            var result = await ResolveChinaSuiteAsync(item.Track, token);
            if (token.IsCancellationRequested || !IsSessionActive || IsPaused ||
                CurrentTrack != item ||
                (!_playbackSession.IsLoading && !HasSessionError))
            {
                return;
            }

            if (result is null)
            {
                return;
            }

            var resolvedTrack = ApplyHitsResolution(item.Track, result);
            if (!TryComputeLiveOffsetSeconds(item, _timeProvider.GetUtcNow(), resolvedTrack.DurationSeconds, out var offset))
            {
                return;
            }

            CancelFallback();
            SetPendingSeek(item.Track.Id, offset);
            _playbackSession.PlayLive(resolvedTrack, offset);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            StartupLog.Write($"hits.fallback.failed: {ex.GetType().Name}");
        }
        finally
        {
            ReleaseOwnedFallback(cts);
        }
    }

    private async Task<OnlinePlaybackResolution?> ResolveChinaSuiteAsync(TrackModel track, CancellationToken token)
    {
        if (_providers is null)
        {
            return null;
        }

        var available = _providers.SearchProviders;
        var providers = available.Count > 0
            ? ChinaFallbackProviders
                .Where(provider => available.Contains(provider, StringComparer.OrdinalIgnoreCase))
                .ToArray()
            : ChinaFallbackProviders;
        if (providers.Length == 0)
        {
            return null;
        }

        using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = providers
            .Select(provider => MatchAsync(provider, track, raceCts.Token))
            .ToList();
        try
        {
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending);
                pending.Remove(completed);
                var result = await completed;
                if (result is not null)
                {
                    raceCts.Cancel();
                    _ = ObserveRemainingTasksAsync(pending);
                    return result;
                }
            }

            return null;
        }
        finally
        {
            raceCts.Cancel();
            if (pending.Count > 0)
            {
                _ = ObserveRemainingTasksAsync(pending);
            }
        }
    }

    private async Task<OnlinePlaybackResolution?> MatchAsync(string provider, TrackModel track, CancellationToken token)
    {
        try
        {
            var matches = await _providers!.SearchProviderAsync($"{track.Title} {track.Artist}", provider, token);
            var match = matches
                .Where(candidate => IsCompatibleChinaCandidate(track, candidate))
                .OrderBy(candidate => track.DurationSeconds > 0 && candidate.DurationSeconds > 0
                    ? Math.Abs(candidate.DurationSeconds - track.DurationSeconds)
                    : ChinaFallbackDurationToleranceSeconds)
                .FirstOrDefault();
            if (match is null) return null;

            var resolved = await _providers.ResolveAsync(
                provider,
                match.ProviderTrackId,
                match.CoverUrl,
                match.DurationSeconds,
                token);
            if (resolved is null)
            {
                return null;
            }

            if (track.DurationSeconds > 0
                && resolved.DurationSeconds > 0
                && Math.Abs(resolved.DurationSeconds - track.DurationSeconds) > ChinaFallbackDurationToleranceSeconds)
            {
                return null;
            }

            return resolved;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            StartupLog.Write($"hits.match.failed: {provider}, {ex.GetType().Name}");
            return null;
        }
    }

    private static bool IsCompatibleChinaCandidate(TrackModel requested, OnlineProviderTrackModel candidate)
    {
        var requestedTitle = LyricsTextMatcher.NormalizeKey(requested.Title);
        var candidateTitle = LyricsTextMatcher.NormalizeKey(candidate.Title);
        if (requestedTitle.Length == 0
            || candidateTitle.Length == 0
            || !string.Equals(requestedTitle, candidateTitle, StringComparison.Ordinal))
        {
            return false;
        }

        if (!AreArtistsStrictlyMatched(requested.Artist, candidate.Artist))
        {
            return false;
        }

        if (!OnlineProviderService.MatchesMix(requested.Title, requested.Album, candidate.Title, candidate.Album)
            || LyricsTextMatcher.HasMismatchedEditionTag(requested.Title, requested.Album, candidate.Title)
            || LyricsTextMatcher.HasMismatchedEditionTag(candidate.Title, candidate.Album, requested.Title))
        {
            return false;
        }

        if (requested.DurationSeconds > 0
            && candidate.DurationSeconds > 0
            && Math.Abs(candidate.DurationSeconds - requested.DurationSeconds) > ChinaFallbackDurationToleranceSeconds)
        {
            return false;
        }

        return true;
    }

    private static bool AreArtistsStrictlyMatched(string requestedArtist, string candidateArtist)
    {
        var reqNorm = LyricsTextMatcher.NormalizeFull(requestedArtist);
        var candNorm = LyricsTextMatcher.NormalizeFull(candidateArtist);
        if (reqNorm.Length == 0 || candNorm.Length == 0)
        {
            return false;
        }

        if (string.Equals(reqNorm, candNorm, StringComparison.Ordinal))
        {
            return true;
        }

        var reqTokens = ExtractArtistTokens(requestedArtist);
        var candTokens = ExtractArtistTokens(candidateArtist);
        foreach (var token in reqTokens)
        {
            if (token.Length >= 2 && candTokens.Contains(token))
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<string> ExtractArtistTokens(string rawArtist)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in System.Text.RegularExpressions.Regex.Split(
                     rawArtist,
                     @"\s+(?:feat\.?|ft\.?|featuring|with|x|and)\s+|[、,，;；/\\&＆~～×+]",
                     System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
        {
            var trimmed = part.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var full = LyricsTextMatcher.NormalizeFull(trimmed);
            if (full.Length > 0)
            {
                tokens.Add(full);
            }

            var core = LyricsTextMatcher.NormalizeKey(trimmed);
            if (core.Length > 0)
            {
                tokens.Add(core);
            }

            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                         trimmed,
                         @"[\(（\[【]([^\)）\]】]+)[\)）\]】]"))
            {
                var inner = LyricsTextMatcher.NormalizeFull(match.Groups[1].Value);
                if (inner.Length > 0)
                {
                    tokens.Add(inner);
                }
            }
        }

        return tokens;
    }

    internal static TrackModel CreateCanonicalCacheTrack(HitsScheduleItemModel item) =>
        item.Track with
        {
            Path = $"hits:{item.Track.Id}",
            OnlineProviderTrackId = null
        };

    internal static TrackModel ApplyHitsResolution(TrackModel original, OnlinePlaybackResolution resolution)
    {
        var applied = OnlinePlaybackTrack.ApplyResolution(original, resolution);
        var normalizedProvider = OnlineProviderService.NormalizeProvider(resolution.Provider);
        var suppressProviderId = normalizedProvider is "audius" or "editorial" or "hits" or "direct" or "online"
            || (resolution.ProviderTrackId?.StartsWith("hits:", StringComparison.OrdinalIgnoreCase) ?? false);
        return suppressProviderId ? applied with { OnlineProviderTrackId = null } : applied;
    }

    internal static bool TryComputeLiveOffsetSeconds(
        HitsScheduleItemModel item,
        DateTimeOffset nowUtc,
        double resolvedDurationSeconds,
        out double offsetSeconds)
    {
        offsetSeconds = 0;
        if (nowUtc >= item.EndAt)
        {
            return false;
        }

        var rawOffset = Math.Max(0, (nowUtc - item.StartAt).TotalSeconds);
        var effectiveDuration = resolvedDurationSeconds > 0
            ? resolvedDurationSeconds
            : item.Track.DurationSeconds;
        offsetSeconds = ClampLiveOffset(rawOffset, effectiveDuration);
        return true;
    }

    private bool TryComputeSyncLiveOffset(
        HitsScheduleItemModel item,
        double resolvedDurationSeconds,
        out double offsetSeconds)
    {
        offsetSeconds = 0;
        var nowUtc = _timeProvider.GetUtcNow();
        var effectiveDuration = resolvedDurationSeconds > 0
            ? resolvedDurationSeconds
            : item.Track.DurationSeconds;

        // Support simulated historical snapshot clocks in deterministic tests while
        // enforcing real UTC slot expiry on live broadcasts.
        if (_snapshotUtcTime != default && Math.Abs((nowUtc - _snapshotUtcTime).TotalSeconds) > 30)
        {
            if (_snapshotUtcTime >= item.EndAt)
            {
                return false;
            }

            offsetSeconds = ClampLiveOffset(PlaybackOffsetSeconds, effectiveDuration);
            return true;
        }

        if (nowUtc >= item.EndAt)
        {
            return false;
        }

        var rawOffset = Math.Abs(PlaybackOffsetSeconds - Math.Max(0, (nowUtc - item.StartAt).TotalSeconds)) <= 1.0
            ? PlaybackOffsetSeconds
            : Math.Max(0, (nowUtc - item.StartAt).TotalSeconds);
        offsetSeconds = ClampLiveOffset(rawOffset, effectiveDuration);
        return true;
    }

    private static double ClampLiveOffset(double rawOffsetSeconds, double durationSeconds)
    {
        var nonNegative = Math.Max(0, rawOffsetSeconds);
        return durationSeconds > 2.0
            ? Math.Min(nonNegative, Math.Max(0, durationSeconds - 2.0))
            : nonNegative;
    }

    private static bool IsAudiusTrack(TrackModel? track) =>
        track is not null
        && (track.Provider.Equals("audius", StringComparison.OrdinalIgnoreCase)
            || (track.PlaybackUrl?.Contains(AudiusHost, StringComparison.OrdinalIgnoreCase) ?? false));

    private static bool IsHttpPlaybackUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static async Task ObserveRemainingTasksAsync(IReadOnlyCollection<Task> tasks)
    {
        try
        {
            await Task.WhenAll(tasks);
        }
        catch
        {
        }
    }
}
