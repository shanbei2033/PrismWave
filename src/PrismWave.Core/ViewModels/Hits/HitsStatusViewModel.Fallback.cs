using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;

namespace PrismWave_WinUI.ViewModels.Hits;

public sealed partial class HitsStatusViewModel
{
    private const double ChinaFallbackDurationToleranceSeconds = 12.0;
    private const double EstimatedPlaceholderDurationSeconds = 210.0;
    private const double EstimatedPlaceholderMinDurationSeconds = 75.0;
    private const double EstimatedPlaceholderMaxDurationSeconds = 600.0;
    private const double UnknownDurationSortPenalty = 1000.0;
    private const int MaxCompatibleCandidates = 4;
    private const int MinStage3AlbumLength = 3;
    private const int MaxConcurrentCoverLookups = 4;
    private const int PriorityUpcomingCoverCount = 6;
    private static readonly TimeSpan CoverMissCooldown = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DirectBeforeBackupGrace = TimeSpan.FromMilliseconds(650);
    private static readonly TimeSpan PerCandidateResolveTimeout = TimeSpan.FromSeconds(6.5);
    private static readonly TimeSpan PrismRadioResolveTimeout = TimeSpan.FromSeconds(16);
    private static readonly OnlinePlaybackExclusions NoExclusions = new();
    private static readonly string[] ChinaFallbackProviders =
        ["netease", "qq", "kuwo", "kugou", "migu"];

    // Harmless studio reissue/remaster/release suffixes that should NOT reject genuine matches
    // when appearing inside brackets or after a dash separator.
    private const string HarmlessEditionCorePattern =
        @"(?:\d{4}\s+)?remaster(?:ed)?(?:\s+\d{4})?(?:\s+(?:version|ver\.?|edition))?"
        + @"|deluxe(?:\s+(?:edition|version|ver\.?))?"
        + @"|(?:\d+(?:st|nd|rd|th)\s+)?anniversary(?:\s+(?:edition|version|ver\.?))?"
        + @"|bonus(?:\s+(?:track|edition|version|ver\.?))?"
        + @"|(?:album|single|standard|original|digital|international|explicit|clean)\s+(?:version|ver\.?|edition)"
        + @"|radio\s+edit"
        + @"|explicit"
        + @"|clean"
        + @"|重制版|修復版|修复版|专辑版|專輯版|单曲版|單曲版|豪华版|豪華版|纪念版|紀念版|典藏版|洁净版|潔淨版|母带版|母帶版|原版";

    private static readonly Regex MultiWhitespaceRegex = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ParentheticalSegmentRegex = new(
        @"\s*[\(（\[【][^\)）\]】]*[\)）\]】]\s*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex HarmlessBracketEditionRegex = new(
        @"\s*[\(（\[【]\s*(?:" + HarmlessEditionCorePattern + @")(?:\s*[-/·,]\s*(?:" + HarmlessEditionCorePattern + @"))*\s*[\)）\]】]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex HarmlessDashEditionRegex = new(
        @"\s+[-—–/]\s+(?:" + HarmlessEditionCorePattern + @")(?:\s+[-—–/]\s+(?:" + HarmlessEditionCorePattern + @"))*\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex FeaturingBracketRegex = new(
        @"\s*[\(（\[【]\s*(?:(?:feat|ft|narr)\.(?:\s*[^\)）\]】]*)?|(?:feat|ft|featuring|with|narr|narration|narrated\s+by)\s+[^\)）\]】]*)[\)）\]】]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex FeaturingTailRegex = new(
        @"\s*(?:[-—–/]\s*)?\b(?:(?:feat|ft|narr)\.(?:\s*.+)?|(?:feat|ft|featuring|narr)\s+.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AlbumReleaseBracketSuffixRegex = new(
        @"\s*[\(（\[【]\s*(?:single|ep|mini[\s-]?album|ost|original\s+soundtrack|单曲|單曲)\s*[\)）\]】]\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AlbumReleaseDashSuffixRegex = new(
        @"\s+[-—–/]\s+(?:single|ep|mini[\s-]?album)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex PrimaryArtistSplitRegex = new(
        @"\s+(?:feat\.?|ft\.?|featuring|with|x|and)\s+|[、,，;；/\\&＆~～×+]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ArtistBracketRegex = new(
        @"[\(（\[【]([^\)）\]】]+)[\)）\]】]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> GenericAlbumNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "single",
        "ep",
        "album",
        "unknown",
        "unknown album",
        "untitled",
        "n/a",
        "none",
        "various artists",
        "compilation",
        "未知",
        "未知专辑",
        "未知專輯",
        "单曲",
        "單曲",
        "专辑",
        "專輯"
    };

    private static readonly string[] DisallowedHitsEditionTags =
    [
        "live", "现场", "演唱会", "音乐节", "concert",
        "remix", "dj", "dj版", "mashup", "bootleg", "rework",
        "sped up", "slowed", "nightcore", "1.2x", "0.8x", "加快", "慢速",
        "伴奏", "instrumental", "inst", "karaoke", "off vocal", "less vocal", "backing track", "纯音乐",
        "piano", "piano version", "piano ver", "钢琴", "钢琴版",
        "cover", "翻唱", "acoustic", "unplugged", "demo",
        "extended", "tv size", "tv-size", "tv ver", "short ver", "movie ver",
        "片段", "串烧", "铃声", "纯享"
    ];

    private static readonly string[] DisallowedHitsMetaEditionTags =
    [
        "live", "现场", "演唱会", "音乐节", "concert",
        "remix", "dj", "dj版", "mashup", "bootleg", "rework",
        "sped up", "slowed", "nightcore", "1.2x", "0.8x", "加快", "慢速",
        "伴奏", "instrumental", "inst", "karaoke", "off vocal", "less vocal", "backing track", "纯音乐",
        "piano", "piano version", "piano ver", "钢琴", "钢琴版",
        "cover", "翻唱", "acoustic", "unplugged", "demo",
        "tv size", "tv-size", "tv ver", "short ver", "movie ver",
        "片段", "串烧", "铃声", "纯享"
    ];

    private bool HasActiveFallback()
    {
        lock (_ctsGate)
        {
            return _fallback is not null;
        }
    }

    private bool IsOwnedFallback(CancellationTokenSource cts)
    {
        lock (_ctsGate)
        {
            return ReferenceEquals(_fallback, cts);
        }
    }

    private bool HasActiveUpcomingCoversBatch()
    {
        lock (_ctsGate)
        {
            return _upcomingCovers is not null;
        }
    }

    private void StartPrismRadioResolution(HitsScheduleItemModel item)
    {
        CancelFallback();
        var cts = new CancellationTokenSource(PrismRadioResolveTimeout);
        var token = cts.Token;
        lock (_ctsGate)
        {
            _fallback = cts;
            _resolvingTrackId = item.Track.Id;
        }

        _isResolvingPrismTrack = true;
        NotifyPresentationStateChanged();
        StartupLog.Write($"hits.prism.resolve.start: id={item.Track.Id}, title=\"{item.Track.Title}\"");
        _ = ResolvePrismRadioAsync(item, cts, token);
    }

    private void StartChinaBypass(HitsScheduleItemModel item)
    {
        CancelFallback();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = cts.Token;
        lock (_ctsGate)
        {
            _fallback = cts;
            _resolvingTrackId = item.Track.Id;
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
            _resolvingTrackId = item.Track.Id;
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
            _resolvingTrackId = null;
        }

        if (_isResolvingPrismTrack)
        {
            _isResolvingPrismTrack = false;
            NotifyPresentationStateChanged();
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
                _resolvingTrackId = null;
            }
        }

        if (owned)
        {
            if (_isResolvingPrismTrack)
            {
                _isResolvingPrismTrack = false;
                NotifyPresentationStateChanged();
            }

            cts.Dispose();
        }
    }

    private void CancelNextTrackPrewarm()
    {
        CancellationTokenSource? source;
        lock (_ctsGate)
        {
            _prewarmedSignature = null;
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

    private void CancelUpcomingCovers()
    {
        CancellationTokenSource? source;
        lock (_ctsGate)
        {
            source = _upcomingCovers;
            _upcomingCovers = null;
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
        if ((_audioCache is null && _coverService is null) || !IsSessionActive || IsPaused)
        {
            return;
        }

        var targets = GetPrewarmTargets();
        if (targets.Count == 0)
        {
            return;
        }

        var signature = string.Join('|', targets.Select(target => target.Track.Id));
        lock (_ctsGate)
        {
            if (string.Equals(_prewarmedSignature, signature, StringComparison.Ordinal))
            {
                return;
            }
        }

        CancelNextTrackPrewarm();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = cts.Token;
        lock (_ctsGate)
        {
            _prewarmedSignature = signature;
            _nextTrackPrewarm = cts;
        }

        _ = PrewarmUpcomingTracksAsync(targets, signature, cts, token);
    }

    private List<HitsScheduleItemModel> GetPrewarmTargets()
    {
        var targets = new List<HitsScheduleItemModel>(MaxPrewarmTrackCount);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (_publishedTracks is { Count: > 0 })
        {
            var upcoming = ProjectUpcomingScheduleItems(
                _publishedTracks,
                CurrentTrack,
                GetEffectiveUtcNow(),
                MaxPrewarmTrackCount + _failedSlotTrackIds.Count);
            foreach (var item in upcoming)
            {
                if (_failedSlotTrackIds.Contains(item.Track.Id) || !seen.Add(item.Track.Id))
                {
                    continue;
                }

                targets.Add(item);
                if (targets.Count >= MaxPrewarmTrackCount)
                {
                    return targets;
                }
            }
        }

        if (targets.Count == 0
            && NextTrack is not null
            && !_failedSlotTrackIds.Contains(NextTrack.Track.Id)
            && seen.Add(NextTrack.Track.Id))
        {
            targets.Add(NextTrack);
        }

        return targets;
    }

    private async Task PrewarmUpcomingTracksAsync(
        IReadOnlyList<HitsScheduleItemModel> targets,
        string signature,
        CancellationTokenSource cts,
        CancellationToken token)
    {
        var allSucceeded = true;
        try
        {
            foreach (var target in targets)
            {
                if (token.IsCancellationRequested || !IsSessionActive || IsPaused)
                {
                    allSucceeded = false;
                    return;
                }

                // Pre-fetch HD cover without letting a cover miss block audio pre-caching.
                if (_coverService is not null)
                {
                    _ = await EnsureTrackCoverAsync(target.Track, token);
                }

                if (_audioCache is null)
                {
                    continue;
                }

                var canonicalTrack = CreateCanonicalCacheTrack(target);
                if (_audioCache.TryGetCachedTrack(canonicalTrack) is not null)
                {
                    continue;
                }

                OnlinePlaybackResolution? resolution = null;
                if (IsPrismRadioTrack(target.Track))
                {
                    resolution = await ResolvePrismStreamAsync(target.Track, token);
                }
                else if (!IsAudiusTrack(target.Track) && IsHttpPlaybackUrl(target.Track.PlaybackUrl))
                {
                    resolution = new OnlinePlaybackResolution(
                        target.Track.PlaybackUrl!,
                        target.Track.Provider,
                        ProviderTrackId: null,
                        PlaybackHeaders: target.Track.PlaybackHeaders,
                        CoverUrl: target.Track.CoverPath,
                        DurationSeconds: target.Track.DurationSeconds);
                }
                else if (_providers is not null)
                {
                    resolution = await ResolveChinaSuiteAsync(target.Track, token);
                    if (resolution is null
                        && !_audiusCooldown.IsDegraded(AudiusHost)
                        && IsHttpPlaybackUrl(target.Track.PlaybackUrl))
                    {
                        resolution = new OnlinePlaybackResolution(
                            target.Track.PlaybackUrl!,
                            target.Track.Provider,
                            ProviderTrackId: null,
                            PlaybackHeaders: target.Track.PlaybackHeaders,
                            CoverUrl: target.Track.CoverPath,
                            DurationSeconds: target.Track.DurationSeconds);
                    }
                }
                else if (IsHttpPlaybackUrl(target.Track.PlaybackUrl))
                {
                    resolution = new OnlinePlaybackResolution(
                        target.Track.PlaybackUrl!,
                        target.Track.Provider,
                        ProviderTrackId: null,
                        PlaybackHeaders: target.Track.PlaybackHeaders,
                        CoverUrl: target.Track.CoverPath,
                        DurationSeconds: target.Track.DurationSeconds);
                }

                if (resolution is null || token.IsCancellationRequested || !IsSessionActive || IsPaused)
                {
                    allSucceeded = false;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(resolution.CoverUrl))
                {
                    StoreFallbackCoverIfAbsent(target.Track, resolution.CoverUrl!);
                }

                // Store under the active user quality preference key so SyncPlayback.TryGetCachedTrack
                // always hits on slot rollover even when a China fallback delivers High/Standard MP3.
                var cacheResolution = resolution with { Quality = OnlineQualityPreference.Lossless };
                await _audioCache.CacheAsync(canonicalTrack, cacheResolution, token);
                var cached = _audioCache.TryGetCachedTrack(canonicalTrack) is not null;
                if (cached)
                {
                    StartupLog.Write($"hits.prewarm.ready: id={target.Track.Id}, provider={resolution.Provider}");
                }
                else
                {
                    allSucceeded = false;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            allSucceeded = false;
        }
        catch (Exception ex)
        {
            allSucceeded = false;
            StartupLog.Write($"hits.prewarm.failed: {ex.GetType().Name}");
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
                    if (!allSucceeded
                        && !token.IsCancellationRequested
                        && string.Equals(_prewarmedSignature, signature, StringComparison.Ordinal))
                    {
                        _prewarmedSignature = null;
                    }
                }
            }

            if (owned)
            {
                cts.Dispose();
            }
        }
    }

    private async Task ResolvePrismRadioAsync(
        HitsScheduleItemModel item,
        CancellationTokenSource cts,
        CancellationToken token)
    {
        try
        {
            var result = await ResolvePrismStreamAsync(item.Track, token);
            if (!IsOwnedFallback(cts) || !IsSessionActive || IsPaused || CurrentTrack != item)
            {
                return;
            }

            if (result is null)
            {
                ReleaseOwnedFallback(cts);
                HandlePrismTrackFailure(item);
                return;
            }

            if (!string.IsNullOrWhiteSpace(result.CoverUrl))
            {
                StoreFallbackCoverIfAbsent(item.Track, result.CoverUrl!);
            }

            var resolvedTrack = ApplyHitsResolution(item.Track, result);
            var knownCover = ResolveKnownCoverPath(item.Track);
            if (!string.IsNullOrWhiteSpace(knownCover))
            {
                resolvedTrack = resolvedTrack with { CoverPath = knownCover };
            }

            var nowUtc = GetEffectiveUtcNow();
            if (!TryComputeLiveOffsetSeconds(item, nowUtc, resolvedTrack.DurationSeconds, out var liveOffset))
            {
                ReleaseOwnedFallback(cts);
                return;
            }

            ReleaseOwnedFallback(cts);
            StartupLog.Write($"hits.prism.resolve.ready: id={item.Track.Id}, provider={result.Provider}, offset={liveOffset:0.0}s");
            _lastDispatchedTrackId = item.Track.Id;
            SetPendingSeek(item.Track.Id, liveOffset);
            _playbackSession.PlayLive(resolvedTrack, liveOffset);
            HandleSynchronousPrismLoadErrorIfAny(item);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (IsOwnedFallback(cts) && IsSessionActive && !IsPaused && CurrentTrack == item)
            {
                // Timeout budget expired (not an explicit user cancellation): mark slot unavailable without skipping ahead.
                ReleaseOwnedFallback(cts);
                HandlePrismTrackFailure(item);
            }
        }
        catch (Exception ex)
        {
            if (IsOwnedFallback(cts) && IsSessionActive && !IsPaused && CurrentTrack == item)
            {
                StartupLog.Write($"hits.prism.resolve.failed: id={item.Track.Id}, {ex.GetType().Name}");
                ReleaseOwnedFallback(cts);
                HandlePrismTrackFailure(item);
            }
        }
        finally
        {
            ReleaseOwnedFallback(cts);
        }
    }

    private void HandleSynchronousPrismLoadErrorIfAny(HitsScheduleItemModel item)
    {
        if (IsSessionActive
            && !IsPaused
            && !_playbackSession.IsLoading
            && !string.IsNullOrWhiteSpace(_playbackSession.Error)
            && string.Equals(_playbackSession.CurrentTrack?.Id, item.Track.Id, StringComparison.Ordinal))
        {
            var failedTrack = _playbackSession.CurrentTrack!;
            ReportFailedPlaybackSource(failedTrack);

            if (IsFilePlaybackUrl(failedTrack.PlaybackUrl)
                && _providers is not null
                && !string.Equals(_retriedNetworkAfterCacheFailureTrackId, item.Track.Id, StringComparison.Ordinal))
            {
                _retriedNetworkAfterCacheFailureTrackId = item.Track.Id;
                StartPrismRadioResolution(item);
                return;
            }

            HandlePrismTrackFailure(item);
        }
    }

    private void HandlePrismTrackFailure(HitsScheduleItemModel failedItem)
    {
        if (!IsSessionActive || IsPaused)
        {
            return;
        }

        if (CurrentTrack is null
            || !string.Equals(CurrentTrack.Track.Id, failedItem.Track.Id, StringComparison.Ordinal))
        {
            return;
        }

        // Strict live broadcast slot: NEVER skip ahead to later schedule slots.
        // Stay on the real live slot, stop playback cleanly, surface localized error with manual Retry,
        // and let live elapsed/progress continue ticking until natural slot rollover.
        var alreadyMarked = string.Equals(_failedCurrentSlotTrackId, failedItem.Track.Id, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(_radioSessionError);
        _failedCurrentSlotTrackId = failedItem.Track.Id;
        _failedSlotTrackIds.Add(failedItem.Track.Id);
        _lastDispatchedTrackId = failedItem.Track.Id;
        if (alreadyMarked)
        {
            return;
        }

        CancelFallback();
        ClearPendingSeek();
        _playbackSession.Stop();
        SetRadioSessionError(FormatNoPlayableSourceMessage(ResolveLanguage()));
        RefreshAudioQuality();
        NotifyPresentationStateChanged();
        StartupLog.Write($"hits.prism.slotFailed: id={failedItem.Track.Id}, title=\"{failedItem.Track.Title}\"");
    }

    private static int FindScheduleIndex(
        IReadOnlyList<HitsScheduleItemModel> tracks,
        HitsScheduleItemModel target)
    {
        for (var i = 0; i < tracks.Count; i++)
        {
            if (string.Equals(tracks[i].Track.Id, target.Track.Id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static List<HitsScheduleItemModel> ProjectUpcomingScheduleItems(
        IReadOnlyList<HitsScheduleItemModel> schedule,
        HitsScheduleItemModel? activeItem,
        DateTimeOffset referenceUtc,
        int limit)
    {
        var result = new List<HitsScheduleItemModel>(Math.Min(limit, schedule.Count));
        if (schedule.Count == 0 || limit <= 0)
        {
            return result;
        }

        if (activeItem is not null)
        {
            var activeIndex = FindScheduleIndex(schedule, activeItem);
            if (activeIndex >= 0)
            {
                for (var i = activeIndex + 1; i < schedule.Count && result.Count < limit; i++)
                {
                    var candidate = schedule[i];
                    if (candidate.EndAt > referenceUtc)
                    {
                        result.Add(candidate);
                    }
                }

                return result;
            }
        }

        foreach (var item in schedule)
        {
            if (result.Count >= limit)
            {
                break;
            }

            if (activeItem is not null
                && (string.Equals(item.Track.Id, activeItem.Track.Id, StringComparison.Ordinal)
                    || item.StartAt <= activeItem.StartAt))
            {
                continue;
            }

            if (item.EndAt > referenceUtc)
            {
                result.Add(item);
            }
        }

        return result;
    }

    private void ResetSlotFailureState()
    {
        _failedCurrentSlotTrackId = null;
        _lastDispatchedTrackId = null;
        _retriedNetworkAfterCacheFailureTrackId = null;
        _failedSlotTrackIds.Clear();
    }

    private bool ShouldSuppressTransientPlaybackError() =>
        _isResolvingPrismTrack;

    private void SetRadioSessionError(string message)
    {
        if (string.Equals(_radioSessionError, message, StringComparison.Ordinal))
        {
            return;
        }

        _radioSessionError = message;
        RefreshAudioQuality();
        OnPropertyChanged(nameof(SessionError));
        OnPropertyChanged(nameof(HasSessionError));
    }

    private void ClearRadioSessionError()
    {
        if (_radioSessionError is null)
        {
            return;
        }

        _radioSessionError = null;
        RefreshAudioQuality();
        OnPropertyChanged(nameof(SessionError));
        OnPropertyChanged(nameof(HasSessionError));
    }

    private async Task<OnlinePlaybackResolution?> ResolvePrismStreamAsync(TrackModel track, CancellationToken token)
    {
        if (_providers is null)
        {
            return null;
        }

        // Primary path: race strictly the China domestic suite (netease/qq/kuwo/kugou/migu)
        // plus enabled BackupSources (LX / JSON sources) per matched provider track ID; never query Audius.
        var domestic = await ResolveChinaSuiteAsync(track, token);
        if (domestic is not null && !IsAudiusResolution(domestic))
        {
            return domestic;
        }

        // Fallback for IOnlineProviderService implementations (e.g., custom resolvers or test stubs)
        // that expose SearchAndResolveAsync directly without SearchProviderAsync results.
        // Skip on real OnlineProviderService because its SearchAndResolveAsync includes the Audius adapter.
        if (_providers is OnlineProviderService)
        {
            return null;
        }

        try
        {
            var resolved = await _providers.SearchAndResolveAsync(track, preferredProvider: "netease", token);
            if (resolved is null || IsAudiusResolution(resolved))
            {
                return null;
            }

            return resolved;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (Exception ex)
        {
            StartupLog.Write($"hits.prism.searchAndResolve.failed: {ex.GetType().Name}");
            return null;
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
                if (result is not null && !IsAudiusResolution(result))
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
            var primaryQuery = NormalizeSearchText($"{track.Title} {track.Artist}");
            var matches = await _providers!.SearchProviderAsync(primaryQuery, provider, token);
            var compatible = SelectCompatibleMatches(track, matches);

            string? simplifiedQuery = null;
            IReadOnlyList<OnlineProviderTrackModel>? retryMatches = null;
            if (compatible.Length == 0 && !token.IsCancellationRequested)
            {
                simplifiedQuery = BuildSimplifiedSearchQuery(track);
                if (!string.IsNullOrWhiteSpace(simplifiedQuery)
                    && !string.Equals(simplifiedQuery, primaryQuery, StringComparison.OrdinalIgnoreCase))
                {
                    retryMatches = await _providers.SearchProviderAsync(simplifiedQuery, provider, token);
                    compatible = SelectCompatibleMatches(track, retryMatches);
                }
            }

            if (compatible.Length == 0
                && !token.IsCancellationRequested
                && TryBuildAlbumSearchQuery(track, out var albumQuery))
            {
                IReadOnlyList<OnlineProviderTrackModel> stage3Matches;
                if (string.Equals(albumQuery, primaryQuery, StringComparison.OrdinalIgnoreCase))
                {
                    stage3Matches = matches;
                }
                else if (retryMatches is not null
                         && string.Equals(albumQuery, simplifiedQuery, StringComparison.OrdinalIgnoreCase))
                {
                    stage3Matches = retryMatches;
                }
                else
                {
                    stage3Matches = await _providers.SearchProviderAsync(albumQuery, provider, token);
                }

                compatible = SelectStage3AlbumMatches(track, stage3Matches);
            }

            if (compatible.Length == 0)
            {
                return null;
            }

            var onlineService = _providers as OnlineProviderService;
            var backupSources = onlineService?.BackupSources;
            var hasBackupForProvider = backupSources is not null
                && backupSources.Groups.Any(g =>
                    g.Enabled
                    && g.Sources.Any(s => string.Equals(s.Provider, provider, StringComparison.OrdinalIgnoreCase)));
            var isAuthenticated = onlineService?.IsAuthenticatedProvider(provider) == true;

            for (int i = 0; i < compatible.Length; i++)
            {
                if (token.IsCancellationRequested)
                {
                    return null;
                }

                var hasRemainingCandidates = i + 1 < compatible.Length;
                var resolved = await ResolveCandidateWithBackupAsync(
                    provider,
                    track,
                    compatible[i],
                    hasBackupForProvider ? backupSources : null,
                    isAuthenticated,
                    hasRemainingCandidates ? PerCandidateResolveTimeout : null,
                    token);
                if (resolved is not null)
                {
                    return resolved;
                }
            }

            return null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            StartupLog.Write($"hits.match.failed: {provider}, {ex.GetType().Name}");
            return null;
        }
    }

    private async Task<OnlinePlaybackResolution?> ResolveCandidateWithBackupAsync(
        string provider,
        TrackModel requestedTrack,
        OnlineProviderTrackModel match,
        MusicSources? backupSources,
        bool isAuthenticated,
        TimeSpan? perCandidateTimeout,
        CancellationToken token)
    {
        using var candidateCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (perCandidateTimeout is { } timeout && timeout > TimeSpan.Zero)
        {
            candidateCts.CancelAfter(timeout);
        }

        var ct = candidateCts.Token;
        Task<OnlinePlaybackResolution?>? directTask = null;
        Task<OnlinePlaybackResolution?>? backupTask = null;
        try
        {
            directTask = _providers!.ResolveAsync(
                provider,
                match.ProviderTrackId,
                match.CoverUrl,
                match.DurationSeconds,
                ct);

            if (backupSources is null)
            {
                var directOnly = await AwaitResolutionSafelyAsync(directTask, ct, token);
                return IsAcceptableResolution(requestedTrack, directOnly) ? directOnly : null;
            }

            var backupTrack = requestedTrack with
            {
                Title = string.IsNullOrWhiteSpace(match.Title) ? requestedTrack.Title : match.Title,
                Artist = string.IsNullOrWhiteSpace(match.Artist) ? requestedTrack.Artist : match.Artist,
                Album = string.IsNullOrWhiteSpace(match.Album) ? requestedTrack.Album : match.Album,
                DurationSeconds = match.DurationSeconds > 0 ? match.DurationSeconds : requestedTrack.DurationSeconds,
                CoverPath = requestedTrack.CoverPath ?? match.CoverUrl
            };

            if (isAuthenticated)
            {
                var directVip = await AwaitResolutionSafelyAsync(directTask, ct, token);
                if (IsAcceptableResolution(requestedTrack, directVip))
                {
                    return directVip;
                }

                if (ct.IsCancellationRequested)
                {
                    if (token.IsCancellationRequested)
                    {
                        token.ThrowIfCancellationRequested();
                    }

                    return null;
                }

                backupTask = backupSources.ResolveAsync(backupTrack, provider, match.ProviderTrackId, NoExclusions, ct);
                var backupVip = await AwaitResolutionSafelyAsync(backupTask, ct, token);
                return IsAcceptableResolution(requestedTrack, backupVip) ? backupVip : null;
            }

            // Anonymous domestic resolve: give direct provider a short grace window, then race enabled
            // LX / JSON BackupSources concurrently so VIP 30s-trial rejections or rate limits fall over immediately.
            if (!directTask.IsCompleted)
            {
                await Task.WhenAny(directTask, Task.Delay(DirectBeforeBackupGrace, ct));
                if (ct.IsCancellationRequested)
                {
                    if (token.IsCancellationRequested)
                    {
                        token.ThrowIfCancellationRequested();
                    }

                    return null;
                }
            }

            if (directTask.IsCompleted)
            {
                var directReady = await AwaitResolutionSafelyAsync(directTask, ct, token);
                if (IsAcceptableResolution(requestedTrack, directReady))
                {
                    return directReady;
                }

                if (ct.IsCancellationRequested)
                {
                    if (token.IsCancellationRequested)
                    {
                        token.ThrowIfCancellationRequested();
                    }

                    return null;
                }

                backupTask = backupSources.ResolveAsync(backupTrack, provider, match.ProviderTrackId, NoExclusions, ct);
                var backupReady = await AwaitResolutionSafelyAsync(backupTask, ct, token);
                return IsAcceptableResolution(requestedTrack, backupReady) ? backupReady : null;
            }

            backupTask = backupSources.ResolveAsync(backupTrack, provider, match.ProviderTrackId, NoExclusions, ct);
            var firstCompleted = await Task.WhenAny(directTask, backupTask).WaitAsync(ct);
            var firstResult = await AwaitResolutionSafelyAsync(firstCompleted, ct, token);
            if (IsAcceptableResolution(requestedTrack, firstResult))
            {
                candidateCts.Cancel();
                return firstResult;
            }

            if (ct.IsCancellationRequested)
            {
                if (token.IsCancellationRequested)
                {
                    token.ThrowIfCancellationRequested();
                }

                return null;
            }

            var remainingTask = ReferenceEquals(firstCompleted, directTask) ? backupTask : directTask;
            var secondResult = await AwaitResolutionSafelyAsync(remainingTask, ct, token);
            return IsAcceptableResolution(requestedTrack, secondResult) ? secondResult : null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            candidateCts.Cancel();
            if (directTask is not null && !directTask.IsCompleted)
            {
                _ = ObserveRemainingTasksAsync([directTask]);
            }

            if (backupTask is not null && !backupTask.IsCompleted)
            {
                _ = ObserveRemainingTasksAsync([backupTask]);
            }
        }
    }

    private static async Task<OnlinePlaybackResolution?> AwaitResolutionSafelyAsync(
        Task<OnlinePlaybackResolution?> task,
        CancellationToken candidateToken,
        CancellationToken outerToken)
    {
        try
        {
            return await task.WaitAsync(candidateToken);
        }
        catch (OperationCanceledException) when (outerToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static OnlineProviderTrackModel[] SelectCompatibleMatches(
        TrackModel requested,
        IReadOnlyList<OnlineProviderTrackModel> matches)
    {
        return matches
            .Where(candidate => IsCompatibleChinaCandidate(requested, candidate))
            .OrderBy(candidate => requested.DurationSeconds > 0 && candidate.DurationSeconds > 0
                ? Math.Abs(candidate.DurationSeconds - requested.DurationSeconds)
                : UnknownDurationSortPenalty)
            .Take(MaxCompatibleCandidates)
            .ToArray();
    }

    private static OnlineProviderTrackModel[] SelectStage3AlbumMatches(
        TrackModel requested,
        IReadOnlyList<OnlineProviderTrackModel> matches)
    {
        var cleanReqTitle = StripFeaturingClauses(StripHarmlessEditionSuffixes(NormalizeSearchText(requested.Title)));
        return matches
            .Where(candidate => IsCompatibleStage3AlbumCandidate(requested, candidate))
            .OrderBy(candidate => IsCompatibleChinaCandidate(requested, candidate) ? 0 : 1)
            .ThenByDescending(candidate => ComputeBestTitleSimilarity(cleanReqTitle, candidate))
            .ThenBy(candidate => requested.DurationSeconds > 0 && candidate.DurationSeconds > 0
                ? Math.Abs(candidate.DurationSeconds - requested.DurationSeconds)
                : UnknownDurationSortPenalty)
            .Take(MaxCompatibleCandidates)
            .ToArray();
    }

    private static bool IsAcceptableResolution(TrackModel requested, OnlinePlaybackResolution? resolved)
    {
        if (resolved is null || IsAudiusResolution(resolved))
        {
            return false;
        }

        return IsCompatibleDuration(requested, resolved.DurationSeconds);
    }

    private static string BuildSimplifiedSearchQuery(TrackModel track)
    {
        var normalizedTitle = StripFeaturingClauses(StripHarmlessEditionSuffixes(NormalizeSearchText(track.Title)));
        var cleanTitle = StripParentheticalsForQuery(normalizedTitle);
        if (string.IsNullOrWhiteSpace(cleanTitle))
        {
            cleanTitle = normalizedTitle;
        }

        var primaryArtist = ExtractPrimaryArtist(track.Artist);
        return $"{cleanTitle} {primaryArtist}".Trim();
    }

    private static bool TryBuildAlbumSearchQuery(TrackModel track, out string albumQuery)
    {
        albumQuery = string.Empty;
        if (!TryGetCleanSearchableAlbum(track.Album, out var cleanAlbum))
        {
            return false;
        }

        var primaryArtist = ExtractPrimaryArtist(track.Artist);
        if (string.IsNullOrWhiteSpace(primaryArtist))
        {
            return false;
        }

        albumQuery = $"{cleanAlbum} {primaryArtist}".Trim();
        return albumQuery.Length > 0;
    }

    private static string ExtractPrimaryArtist(string? rawArtist)
    {
        var normalizedArtist = NormalizeSearchText(rawArtist);
        if (normalizedArtist.Length == 0)
        {
            return string.Empty;
        }

        var artistParts = PrimaryArtistSplitRegex.Split(normalizedArtist);
        return artistParts.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p))?.Trim() ?? string.Empty;
    }

    private static string StripParentheticalsForQuery(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var stripped = ParentheticalSegmentRegex.Replace(text, " ");
        return MultiWhitespaceRegex.Replace(stripped, " ").Trim();
    }

    // -------------------------------------------------------------------------
    // Automatic 1200x1200 HD Cover Backfill (Parallel + Retryable)
    // -------------------------------------------------------------------------

    private string? ResolveKnownCoverPath(TrackModel track)
    {
        var explicitCover = _coverService?.ResolveCoverPath(track) ?? track.CoverPath;
        if (!string.IsNullOrWhiteSpace(explicitCover))
        {
            return explicitCover;
        }

        lock (_coverGate)
        {
            if (_resolvedCoverByTrackId.TryGetValue(track.Id, out var byId) && !string.IsNullOrWhiteSpace(byId))
            {
                return byId;
            }

            var songKey = BuildSongCoverKey(track);
            if (songKey.Length > 0
                && _resolvedCoverBySongKey.TryGetValue(songKey, out var bySong)
                && !string.IsNullOrWhiteSpace(bySong))
            {
                return bySong;
            }
        }

        return null;
    }

    private bool CanAttemptCoverLookup(TrackModel track)
    {
        if (_coverService is null
            || _settingsService?.Current.OnlineModeEnabled == false
            || !string.IsNullOrWhiteSpace(ResolveKnownCoverPath(track)))
        {
            return false;
        }

        var nowUtc = _timeProvider.GetUtcNow();
        lock (_coverGate)
        {
            if (_inFlightCoverTrackIds.Contains(track.Id))
            {
                return false;
            }

            if (_coverMissCooldownUntilUtc.TryGetValue(track.Id, out var retryAt) && nowUtc < retryAt)
            {
                return false;
            }

            return true;
        }
    }

    private void ClearCoverMissCooldowns()
    {
        lock (_coverGate)
        {
            _coverMissCooldownUntilUtc.Clear();
        }
    }

    private void EnsureCurrentTrackCover(TrackModel track)
    {
        if (!CanAttemptCoverLookup(track))
        {
            return;
        }

        _ = EnsureTrackCoverAsync(track, CancellationToken.None);
    }

    private void ScheduleUpcomingCoversIfNeeded()
    {
        if (_coverService is null || _settingsService?.Current.OnlineModeEnabled == false)
        {
            return;
        }

        var priorityTracks = new List<TrackModel>(PriorityUpcomingCoverCount + 1);
        var deferredTracks = new List<TrackModel>(MaxUpcomingTracks);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        if (CurrentTrack is { } current
            && CanAttemptCoverLookup(current.Track)
            && seenIds.Add(current.Track.Id))
        {
            priorityTracks.Add(current.Track);
        }

        for (var i = 0; i < UpcomingTracks.Count; i++)
        {
            var upcoming = UpcomingTracks[i];
            if (!string.IsNullOrWhiteSpace(upcoming.CoverPath)
                || !CanAttemptCoverLookup(upcoming.Track)
                || !seenIds.Add(upcoming.TrackId))
            {
                continue;
            }

            if (i < PriorityUpcomingCoverCount)
            {
                priorityTracks.Add(upcoming.Track);
            }
            else
            {
                deferredTracks.Add(upcoming.Track);
            }
        }

        if (priorityTracks.Count == 0 && deferredTracks.Count == 0)
        {
            return;
        }

        CancelUpcomingCovers();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = cts.Token;
        lock (_ctsGate)
        {
            _upcomingCovers = cts;
        }

        _ = ResolveUpcomingCoversBatchAsync(priorityTracks, deferredTracks, cts, token);
    }

    private async Task ResolveUpcomingCoversBatchAsync(
        IReadOnlyList<TrackModel> priorityTracks,
        IReadOnlyList<TrackModel> deferredTracks,
        CancellationTokenSource cts,
        CancellationToken token)
    {
        using var semaphore = new SemaphoreSlim(MaxConcurrentCoverLookups, MaxConcurrentCoverLookups);
        try
        {
            if (priorityTracks.Count > 0 && !token.IsCancellationRequested)
            {
                await RunCoverWaveAsync(priorityTracks, semaphore, token);
            }

            if (deferredTracks.Count > 0 && !token.IsCancellationRequested)
            {
                await RunCoverWaveAsync(deferredTracks, semaphore, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            bool owned;
            lock (_ctsGate)
            {
                owned = ReferenceEquals(_upcomingCovers, cts);
                if (owned)
                {
                    _upcomingCovers = null;
                }
            }

            if (owned)
            {
                cts.Dispose();
            }
        }
    }

    private async Task RunCoverWaveAsync(
        IReadOnlyList<TrackModel> tracks,
        SemaphoreSlim semaphore,
        CancellationToken token)
    {
        var tasks = new List<Task>(tracks.Count);
        foreach (var track in tracks)
        {
            if (token.IsCancellationRequested)
            {
                break;
            }

            tasks.Add(ResolveSingleWithConcurrencyAsync(track, semaphore, token));
        }

        if (tasks.Count > 0)
        {
            await Task.WhenAll(tasks);
        }
    }

    private async Task ResolveSingleWithConcurrencyAsync(
        TrackModel track,
        SemaphoreSlim semaphore,
        CancellationToken token)
    {
        var acquired = false;
        try
        {
            await semaphore.WaitAsync(token);
            acquired = true;
            if (token.IsCancellationRequested)
            {
                return;
            }

            await EnsureTrackCoverAsync(track, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (acquired)
            {
                semaphore.Release();
            }
        }
    }

    private async Task<string?> EnsureTrackCoverAsync(TrackModel track, CancellationToken token)
    {
        if (_coverService is null || _settingsService?.Current.OnlineModeEnabled == false)
        {
            return ResolveKnownCoverPath(track);
        }

        var explicitCover = _coverService.ResolveCoverPath(track) ?? track.CoverPath;
        if (!string.IsNullOrWhiteSpace(explicitCover))
        {
            InvokeOnUiContext(() => ApplyResolvedCoverToViewModels(track, explicitCover));
            return explicitCover;
        }

        var nowUtc = _timeProvider.GetUtcNow();
        lock (_coverGate)
        {
            if (_resolvedCoverByTrackId.TryGetValue(track.Id, out var cachedById)
                && !string.IsNullOrWhiteSpace(cachedById))
            {
                return cachedById;
            }

            if (_inFlightCoverTrackIds.Contains(track.Id))
            {
                return null;
            }

            if (_coverMissCooldownUntilUtc.TryGetValue(track.Id, out var retryAt) && nowUtc < retryAt)
            {
                return null;
            }

            _inFlightCoverTrackIds.Add(track.Id);
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            var resolved = await _coverService.TryResolveAutomaticCoverUrlAsync(track, timeoutCts.Token);
            if (string.IsNullOrWhiteSpace(resolved))
            {
                RecordCoverMissCooldown(track.Id);
                return ResolveKnownCoverPath(track);
            }

            var hdUrl = ArtworkUrlNormalizer.UpgradeToHd(resolved);
            StoreResolvedCoverUrl(track, hdUrl);
            InvokeOnUiContext(() => ApplyResolvedCoverToViewModels(track, hdUrl));
            return hdUrl;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Explicit cancellation (channel switch / stop): leave retryable immediately when revisited.
            return null;
        }
        catch (Exception ex)
        {
            RecordCoverMissCooldown(track.Id);
            StartupLog.Write($"hits.cover.auto.failed: id={track.Id}, {ex.GetType().Name}");
            return ResolveKnownCoverPath(track);
        }
        finally
        {
            lock (_coverGate)
            {
                _inFlightCoverTrackIds.Remove(track.Id);
            }
        }
    }

    private void RecordCoverMissCooldown(string trackId)
    {
        var retryAt = _timeProvider.GetUtcNow() + CoverMissCooldown;
        lock (_coverGate)
        {
            _coverMissCooldownUntilUtc[trackId] = retryAt;
        }
    }

    private void StoreFallbackCoverIfAbsent(TrackModel track, string rawCoverUrl)
    {
        if (string.IsNullOrWhiteSpace(rawCoverUrl))
        {
            return;
        }

        var hdUrl = ArtworkUrlNormalizer.UpgradeToHd(rawCoverUrl);
        var stored = false;
        lock (_coverGate)
        {
            if (!_resolvedCoverByTrackId.ContainsKey(track.Id))
            {
                _resolvedCoverByTrackId[track.Id] = hdUrl;
                stored = true;
            }

            var songKey = BuildSongCoverKey(track);
            if (songKey.Length > 0 && !_resolvedCoverBySongKey.ContainsKey(songKey))
            {
                _resolvedCoverBySongKey[songKey] = hdUrl;
            }
        }

        if (stored)
        {
            InvokeOnUiContext(() => ApplyResolvedCoverToViewModels(track, hdUrl));
        }
    }

    private void StoreResolvedCoverUrl(TrackModel track, string hdUrl)
    {
        lock (_coverGate)
        {
            _resolvedCoverByTrackId[track.Id] = hdUrl;
            _coverMissCooldownUntilUtc.Remove(track.Id);
            var songKey = BuildSongCoverKey(track);
            if (songKey.Length > 0)
            {
                _resolvedCoverBySongKey[songKey] = hdUrl;
            }
        }
    }

    private void ApplyResolvedCoverToViewModels(TrackModel track, string hdUrl)
    {
        var songKey = BuildSongCoverKey(track);
        if (CurrentTrack is not null
            && (string.Equals(CurrentTrack.Track.Id, track.Id, StringComparison.Ordinal)
                || (songKey.Length > 0 && string.Equals(BuildSongCoverKey(CurrentTrack.Track), songKey, StringComparison.OrdinalIgnoreCase))))
        {
            OnPropertyChanged(nameof(CurrentCoverPath));
        }

        foreach (var item in UpcomingTracks)
        {
            if (string.Equals(item.TrackId, track.Id, StringComparison.Ordinal)
                || (songKey.Length > 0 && string.Equals(BuildSongCoverKey(item.Track), songKey, StringComparison.OrdinalIgnoreCase)))
            {
                item.CoverPath = hdUrl;
            }
        }
    }

    private static string BuildSongCoverKey(TrackModel track)
    {
        var title = track.Title?.Trim();
        var artist = track.Artist?.Trim();
        return string.IsNullOrEmpty(title) ? string.Empty : $"{title}\u001f{artist}";
    }

    // -------------------------------------------------------------------------
    // Candidate Matching, Timing & Localization Helpers
    // -------------------------------------------------------------------------

    internal static string NormalizeSearchText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var normalized = text
            .Replace('\u2018', '\'')
            .Replace('\u2019', '\'')
            .Replace('\u2032', '\'')
            .Replace('\u02BC', '\'')
            .Replace('\u201C', '"')
            .Replace('\u201D', '"')
            .Replace('\u2033', '"');
        return MultiWhitespaceRegex.Replace(normalized, " ").Trim();
    }

    internal static string StripHarmlessEditionSuffixes(string? text)
    {
        var normalized = NormalizeSearchText(text);
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        var cleaned = HarmlessBracketEditionRegex.Replace(normalized, string.Empty);
        cleaned = HarmlessDashEditionRegex.Replace(cleaned, string.Empty);
        return MultiWhitespaceRegex.Replace(cleaned, " ").Trim();
    }

    internal static string StripFeaturingClauses(string? text)
    {
        var normalized = NormalizeSearchText(text);
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        var cleaned = FeaturingBracketRegex.Replace(normalized, " ");
        cleaned = FeaturingTailRegex.Replace(cleaned, string.Empty);
        return MultiWhitespaceRegex.Replace(cleaned, " ").Trim();
    }

    internal static bool IsEstimatedPlaceholderDuration(TrackModel requested) =>
        Math.Abs(requested.DurationSeconds - EstimatedPlaceholderDurationSeconds) <= 0.5
        && ((requested.Id?.StartsWith("live-", StringComparison.OrdinalIgnoreCase) ?? false)
            || (requested.Id?.Contains(":live-", StringComparison.OrdinalIgnoreCase) ?? false)
            || (requested.Path?.Contains("/live-", StringComparison.OrdinalIgnoreCase) ?? false));

    private static bool IsCompatibleDuration(TrackModel requested, double candidateDurationSeconds)
    {
        if (requested.DurationSeconds <= 0 || candidateDurationSeconds <= 0)
        {
            return true;
        }

        if (IsEstimatedPlaceholderDuration(requested))
        {
            return candidateDurationSeconds >= EstimatedPlaceholderMinDurationSeconds
                && candidateDurationSeconds <= EstimatedPlaceholderMaxDurationSeconds;
        }

        return Math.Abs(candidateDurationSeconds - requested.DurationSeconds) <= ChinaFallbackDurationToleranceSeconds;
    }

    internal static bool IsCompatibleChinaCandidate(TrackModel requested, OnlineProviderTrackModel candidate)
    {
        var cleanReqTitle = StripFeaturingClauses(StripHarmlessEditionSuffixes(requested.Title));
        var cleanCandTitle = StripFeaturingClauses(StripHarmlessEditionSuffixes(candidate.Title));
        var cleanReqAlbum = StripHarmlessEditionSuffixes(requested.Album);
        var cleanCandAlbum = StripHarmlessEditionSuffixes(candidate.Album);
        var cleanReqArtist = NormalizeSearchText(requested.Artist);
        var cleanCandArtist = NormalizeSearchText(candidate.Artist);

        var requestedTitleKey = LyricsTextMatcher.NormalizeKey(cleanReqTitle);
        if (requestedTitleKey.Length == 0
            || !MatchesTitleOrAliases(requestedTitleKey, cleanCandTitle, candidate.TitleAliases, out var matchedAlias))
        {
            return false;
        }

        if (!AreArtistsStrictlyMatched(cleanReqArtist, cleanCandArtist, candidate.ArtistAliases))
        {
            return false;
        }

        if (!OnlineProviderService.MatchesMix(cleanReqTitle, cleanReqAlbum, cleanCandTitle, cleanCandAlbum)
            || HasDisallowedHitsEditionMismatch(cleanReqTitle, cleanReqAlbum, cleanReqArtist, cleanCandTitle, DisallowedHitsEditionTags)
            || (matchedAlias is not null
                && HasDisallowedHitsEditionMismatch(cleanReqTitle, cleanReqAlbum, cleanReqArtist, matchedAlias, DisallowedHitsEditionTags))
            || HasDisallowedHitsEditionMismatch(cleanReqTitle, cleanReqAlbum, cleanReqArtist, cleanCandAlbum, DisallowedHitsMetaEditionTags)
            || HasDisallowedHitsEditionMismatch(cleanReqTitle, cleanReqAlbum, cleanReqArtist, cleanCandArtist, DisallowedHitsMetaEditionTags)
            || HasDisallowedHitsEditionMismatch(cleanCandTitle, cleanCandAlbum, cleanCandArtist, cleanReqTitle, DisallowedHitsEditionTags))
        {
            return false;
        }

        return IsCompatibleDuration(requested, candidate.DurationSeconds);
    }

    internal static bool IsCompatibleStage3AlbumCandidate(TrackModel requested, OnlineProviderTrackModel candidate)
    {
        if (!TryGetCleanSearchableAlbum(requested.Album, out var cleanReqAlbum))
        {
            return false;
        }

        var requestedAlbumKey = LyricsTextMatcher.NormalizeKey(cleanReqAlbum);
        if (requestedAlbumKey.Length == 0)
        {
            return false;
        }

        var cleanReqTitle = StripFeaturingClauses(StripHarmlessEditionSuffixes(requested.Title));
        var cleanCandTitle = StripFeaturingClauses(StripHarmlessEditionSuffixes(candidate.Title));
        var cleanCandAlbum = CleanAlbumForMatching(candidate.Album);
        var cleanReqArtist = NormalizeSearchText(requested.Artist);
        var cleanCandArtist = NormalizeSearchText(candidate.Artist);

        if (!AreArtistsStrictlyMatched(cleanReqArtist, cleanCandArtist, candidate.ArtistAliases))
        {
            return false;
        }

        if (!MatchesAlbumOrAliases(requestedAlbumKey, cleanCandAlbum, candidate.AlbumAliases))
        {
            return false;
        }

        if (!OnlineProviderService.MatchesMix(cleanReqTitle, cleanReqAlbum, cleanCandTitle, cleanCandAlbum)
            || HasDisallowedHitsEditionMismatch(cleanReqTitle, cleanReqAlbum, cleanReqArtist, cleanCandTitle, DisallowedHitsEditionTags)
            || HasDisallowedHitsEditionMismatch(cleanReqTitle, cleanReqAlbum, cleanReqArtist, cleanCandAlbum, DisallowedHitsMetaEditionTags)
            || HasDisallowedHitsEditionMismatch(cleanReqTitle, cleanReqAlbum, cleanReqArtist, cleanCandArtist, DisallowedHitsMetaEditionTags)
            || HasDisallowedHitsEditionMismatch(cleanCandTitle, cleanCandAlbum, cleanCandArtist, cleanReqTitle, DisallowedHitsEditionTags))
        {
            return false;
        }

        return IsCompatibleDuration(requested, candidate.DurationSeconds);
    }

    private static bool TryGetCleanSearchableAlbum(string? rawAlbum, out string cleanAlbum)
    {
        cleanAlbum = CleanAlbumForMatching(rawAlbum);
        if (cleanAlbum.Length < MinStage3AlbumLength || GenericAlbumNames.Contains(cleanAlbum))
        {
            cleanAlbum = string.Empty;
            return false;
        }

        return true;
    }

    private static string CleanAlbumForMatching(string? rawAlbum)
    {
        var cleaned = StripHarmlessEditionSuffixes(rawAlbum);
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        cleaned = AlbumReleaseBracketSuffixRegex.Replace(cleaned, string.Empty);
        cleaned = AlbumReleaseDashSuffixRegex.Replace(cleaned, string.Empty);
        return MultiWhitespaceRegex.Replace(cleaned, " ").Trim();
    }

    private static bool MatchesTitleOrAliases(
        string requestedTitleKey,
        string cleanCandTitle,
        IReadOnlyList<string>? candidateTitleAliases,
        out string? matchedAlias)
    {
        matchedAlias = null;
        var candidateKey = LyricsTextMatcher.NormalizeKey(cleanCandTitle);
        if (candidateKey.Length > 0 && string.Equals(requestedTitleKey, candidateKey, StringComparison.Ordinal))
        {
            return true;
        }

        if (candidateTitleAliases is not null)
        {
            for (int i = 0; i < candidateTitleAliases.Count; i++)
            {
                var alias = candidateTitleAliases[i];
                if (string.IsNullOrWhiteSpace(alias))
                {
                    continue;
                }

                var cleanAlias = StripFeaturingClauses(StripHarmlessEditionSuffixes(alias));
                var aliasKey = LyricsTextMatcher.NormalizeKey(cleanAlias);
                if (aliasKey.Length > 0 && string.Equals(requestedTitleKey, aliasKey, StringComparison.Ordinal))
                {
                    matchedAlias = cleanAlias;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesAlbumOrAliases(
        string requestedAlbumKey,
        string cleanCandAlbum,
        IReadOnlyList<string>? candidateAlbumAliases)
    {
        var candAlbumKey = LyricsTextMatcher.NormalizeKey(cleanCandAlbum);
        if (candAlbumKey.Length > 0 && string.Equals(requestedAlbumKey, candAlbumKey, StringComparison.Ordinal))
        {
            return true;
        }

        if (candidateAlbumAliases is not null)
        {
            for (int i = 0; i < candidateAlbumAliases.Count; i++)
            {
                var alias = candidateAlbumAliases[i];
                if (string.IsNullOrWhiteSpace(alias))
                {
                    continue;
                }

                var cleanAlias = CleanAlbumForMatching(alias);
                var aliasKey = LyricsTextMatcher.NormalizeKey(cleanAlias);
                if (aliasKey.Length > 0 && string.Equals(requestedAlbumKey, aliasKey, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static double ComputeBestTitleSimilarity(string cleanReqTitle, OnlineProviderTrackModel candidate)
    {
        if (string.IsNullOrWhiteSpace(cleanReqTitle))
        {
            return 0.0;
        }

        var cleanCandTitle = StripFeaturingClauses(StripHarmlessEditionSuffixes(candidate.Title));
        var best = LyricsTextMatcher.TextSimilarity(cleanReqTitle, cleanCandTitle);
        if (candidate.TitleAliases is not null)
        {
            for (int i = 0; i < candidate.TitleAliases.Count; i++)
            {
                var alias = candidate.TitleAliases[i];
                if (string.IsNullOrWhiteSpace(alias))
                {
                    continue;
                }

                var cleanAlias = StripFeaturingClauses(StripHarmlessEditionSuffixes(alias));
                var similarity = LyricsTextMatcher.TextSimilarity(cleanReqTitle, cleanAlias);
                if (similarity > best)
                {
                    best = similarity;
                }
            }
        }

        return best;
    }

    private static bool HasDisallowedHitsEditionMismatch(
        string? referenceTitle,
        string? referenceAlbum,
        string? referenceArtist,
        string? candidateMeta,
        string[] tags)
    {
        if (string.IsNullOrWhiteSpace(candidateMeta))
        {
            return false;
        }

        var referenceCombined = $"{referenceTitle} {referenceAlbum} {referenceArtist}";
        foreach (var tag in tags)
        {
            if (LyricsTextMatcher.ContainsEditionKeyword(candidateMeta, tag)
                && !LyricsTextMatcher.ContainsEditionKeyword(referenceCombined, tag))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AreArtistsStrictlyMatched(
        string requestedArtist,
        string candidateArtist,
        IReadOnlyList<string>? candidateArtistAliases = null)
    {
        if (AreSingleArtistStringsMatched(requestedArtist, candidateArtist))
        {
            return true;
        }

        if (candidateArtistAliases is not null)
        {
            for (int i = 0; i < candidateArtistAliases.Count; i++)
            {
                var alias = candidateArtistAliases[i];
                if (!string.IsNullOrWhiteSpace(alias)
                    && AreSingleArtistStringsMatched(requestedArtist, NormalizeSearchText(alias)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool AreSingleArtistStringsMatched(string requestedArtist, string candidateArtist)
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
        foreach (var part in PrimaryArtistSplitRegex.Split(rawArtist))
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
                AddMixedScriptSubTokens(full, tokens);
            }

            var core = LyricsTextMatcher.NormalizeKey(trimmed);
            if (core.Length > 0)
            {
                tokens.Add(core);
                AddMixedScriptSubTokens(core, tokens);
            }

            foreach (Match match in ArtistBracketRegex.Matches(trimmed))
            {
                var inner = LyricsTextMatcher.NormalizeFull(match.Groups[1].Value);
                if (inner.Length > 0)
                {
                    tokens.Add(inner);
                    AddMixedScriptSubTokens(inner, tokens);
                }
            }
        }

        return tokens;
    }

    private static void AddMixedScriptSubTokens(string normalizedAlnum, HashSet<string> tokens)
    {
        var hasCjk = false;
        var hasAsciiLetter = false;
        for (int i = 0; i < normalizedAlnum.Length; i++)
        {
            var ch = normalizedAlnum[i];
            if (IsCjkOrHangulOrKana(ch))
            {
                hasCjk = true;
            }
            else if (ch is >= 'a' and <= 'z')
            {
                hasAsciiLetter = true;
            }

            if (hasCjk && hasAsciiLetter)
            {
                break;
            }
        }

        if (!hasCjk || !hasAsciiLetter)
        {
            return;
        }

        var cjkOnly = new StringBuilder(normalizedAlnum.Length);
        var latinOnly = new StringBuilder(normalizedAlnum.Length);
        for (int i = 0; i < normalizedAlnum.Length; i++)
        {
            var ch = normalizedAlnum[i];
            if (IsCjkOrHangulOrKana(ch))
            {
                cjkOnly.Append(ch);
            }
            else if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            {
                latinOnly.Append(ch);
            }
        }

        if (cjkOnly.Length >= 2)
        {
            tokens.Add(cjkOnly.ToString());
        }

        if (latinOnly.Length >= 2)
        {
            tokens.Add(latinOnly.ToString());
        }
    }

    private static bool IsCjkOrHangulOrKana(char ch) =>
        ch is (>= '\u3040' and <= '\u30FF')
            or (>= '\u3400' and <= '\u4DBF')
            or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uF900' and <= '\uFAFF')
            or (>= '\uAC00' and <= '\uD7AF');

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
        var suppressProviderId = normalizedProvider is "audius" or "editorial" or "hits" or "direct" or "online" or "prism-fm"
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

    private DateTimeOffset GetEffectiveUtcNow()
    {
        var nowUtc = _timeProvider.GetUtcNow();
        if (_snapshotUtcTime != default && Math.Abs((nowUtc - _snapshotUtcTime).TotalSeconds) > 30)
        {
            return _snapshotUtcTime;
        }

        return nowUtc;
    }

    private static double ClampLiveOffset(double rawOffsetSeconds, double durationSeconds)
    {
        var nonNegative = Math.Max(0, rawOffsetSeconds);
        return durationSeconds > 2.0
            ? Math.Min(nonNegative, Math.Max(0, durationSeconds - 2.0))
            : nonNegative;
    }

    internal static bool IsPrismRadioTrack(TrackModel? track) =>
        track is not null
        && (string.Equals(track.Provider, PrismRadioCatalogEngine.ProviderId, StringComparison.OrdinalIgnoreCase)
            || (track.Path?.StartsWith("online://radio/", StringComparison.OrdinalIgnoreCase) ?? false));

    private static bool IsAudiusTrack(TrackModel? track) =>
        track is not null
        && (track.Provider.Equals("audius", StringComparison.OrdinalIgnoreCase)
            || (track.PlaybackUrl?.Contains(AudiusHost, StringComparison.OrdinalIgnoreCase) ?? false));

    private static bool IsAudiusResolution(OnlinePlaybackResolution resolution) =>
        string.Equals(resolution.Provider, "audius", StringComparison.OrdinalIgnoreCase)
        || (resolution.PlaybackUrl?.Contains(AudiusHost, StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool IsHttpPlaybackUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool IsFilePlaybackUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.StartsWith("file://", StringComparison.OrdinalIgnoreCase);

    private static bool IsDaypartKey(string? value) =>
        value is "morning" or "afternoon" or "evening" or "latenight";

    private static string FormatDaypartLabel(string? daypartKey, string? language)
    {
        if (string.IsNullOrWhiteSpace(daypartKey))
        {
            return string.Empty;
        }

        var isEnglish = IsEnglishLanguage(language);
        var isTraditional = IsTraditionalChineseLanguage(language);
        return daypartKey.Trim().ToLowerInvariant() switch
        {
            "morning" => isEnglish ? "Morning" : isTraditional ? "清晨時光" : "清晨时光",
            "afternoon" => isEnglish ? "Afternoon" : isTraditional ? "午後時光" : "午后时光",
            "evening" => isEnglish ? "Evening" : "日落傍晚",
            "latenight" => isEnglish ? "Late Night" : "深夜微醺",
            _ => string.Empty
        };
    }

    private static string FormatTodayDateLabel(
        string? editionDate,
        DateTimeOffset referenceUtc,
        string? language)
    {
        DateOnly date;
        if (!string.IsNullOrWhiteSpace(editionDate)
            && DateOnly.TryParseExact(editionDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            date = parsed;
        }
        else
        {
            var beijing = referenceUtc.ToOffset(PrismRadioCatalogEngine.BeijingOffset);
            date = DateOnly.FromDateTime(beijing.DateTime);
        }

        return IsEnglishLanguage(language)
            ? date.ToString("MMM d", CultureInfo.InvariantCulture)
            : $"{date.Month} 月 {date.Day} 日";
    }

    private static string FormatNoPlayableSourceMessage(string? language)
    {
        if (IsEnglishLanguage(language))
        {
            return "No playable source available for this track";
        }

        return IsTraditionalChineseLanguage(language)
            ? "目前曲目暫無可用音源"
            : "当前曲目暂无可用音源";
    }

    private static bool IsEnglishLanguage(string? language) =>
        !string.IsNullOrWhiteSpace(language)
        && language.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);

    private static bool IsTraditionalChineseLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return false;
        }

        var normalized = language.Trim();
        return normalized.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatTime(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
        {
            return "00:00";
        }

        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes:00}:{time.Seconds:00}";
    }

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
