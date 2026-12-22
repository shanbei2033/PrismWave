using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

/// <summary>
/// Public Apple Music / iTunes catalog identity with multi-storefront ranked track IDs,
/// HD artwork, and cross-storefront Simplified Chinese localization.
/// </summary>
public sealed record ItunesTrackIdentity(
    IReadOnlyList<string> AppleMusicIds,
    string? Title,
    string? Artist,
    string? Album,
    string? HdCoverUrl,
    double DurationSeconds,
    string? Storefront,
    string? LocalizedTitle,
    string? LocalizedArtist,
    string? LocalizedAlbum);

/// <summary>
/// Keyless public iTunes Search &amp; Lookup catalog service supplying ranked Apple Music track IDs,
/// 1200x1200 HD covers, and Simplified Chinese cross-storefront localization to CoverService and TTML lyrics.
/// </summary>
public sealed partial class ItunesCatalogService(
    HttpClient httpClient,
    Func<bool>? canQuery = null,
    HostCooldownGuard? cooldown = null)
{
    private const string ItunesHost = "itunes.apple.com";
    private const int MaxCacheEntries = 128;
    private const int MaxAppleMusicIds = 6;
    private const int MaxSearchPayloadBytes = 512 * 1024;
    private const int MaxLookupPayloadBytes = 256 * 1024;
    private const double MinCandidateScore = 58.0;
    private const double ThirdProbeThreshold = 82.0;

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromMilliseconds(2400);
    private static readonly TimeSpan WallTimeout = TimeSpan.FromMilliseconds(4000);
    private static readonly TimeSpan PositiveCacheTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(3);

    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly Func<bool>? _canQuery = canQuery;
    private readonly HostCooldownGuard _cooldown = cooldown ?? new HostCooldownGuard();

    private readonly object _cacheSync = new();
    private readonly Dictionary<string, LinkedListNode<CacheRecord>> _cacheMap = new(StringComparer.Ordinal);
    private readonly LinkedList<CacheRecord> _cacheLru = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<ItunesTrackIdentity?>>> _inFlight = new(StringComparer.Ordinal);

    private sealed record CacheRecord(string Key, ItunesTrackIdentity? Value, DateTimeOffset ExpiresAt);

    private sealed record HttpReply(HttpStatusCode? StatusCode, string Body, bool IsTransportError, TimeSpan? RetryAfter);

    private sealed class HealthAccumulator
    {
        private readonly object _sync = new();
        private bool _sawHttp200;
        private bool _allTransportFailed = true;
        private TimeSpan? _retryAfter;

        public void Record(bool http200, bool transportError, TimeSpan? retryAfter)
        {
            lock (_sync)
            {
                if (http200)
                {
                    _sawHttp200 = true;
                }

                if (!transportError)
                {
                    _allTransportFailed = false;
                }

                if (retryAfter is { } ra && (_retryAfter is null || ra > _retryAfter))
                {
                    _retryAfter = ra;
                }
            }
        }

        public void ApplyToCooldown(HostCooldownGuard cooldown, string host, bool isProbe)
        {
            bool sawHttp200;
            bool allTransportFailed;
            TimeSpan? retryAfter;
            lock (_sync)
            {
                sawHttp200 = _sawHttp200;
                allTransportFailed = _allTransportFailed;
                retryAfter = _retryAfter;
            }

            if (sawHttp200)
            {
                cooldown.RecordSuccess(host);
            }
            else if (allTransportFailed)
            {
                cooldown.RecordTransportFailure(host, retryAfter);
            }
            else if (isProbe)
            {
                cooldown.ReleaseProbe(host);
            }
        }
    }

    private sealed record StorefrontSearchOutcome(
        bool Http200,
        bool TransportError,
        TimeSpan? RetryAfter,
        Dictionary<string, double> ScoredIds,
        double BestScore,
        string? BestTitle,
        string? BestArtist,
        string? BestAlbum,
        string? BestStorefront,
        double BestDurationSeconds,
        string? BestHdCoverUrl)
    {
        public static StorefrontSearchOutcome Empty(bool http200 = false, bool transportError = false, TimeSpan? retryAfter = null) =>
            new(http200, transportError, retryAfter, new Dictionary<string, double>(StringComparer.Ordinal), 0.0, null, null, null, null, 0.0, null);
    }

    private static readonly HashSet<string> PlaceholderMetadataValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "unknown artist",
        "unknown album",
        "未知艺术家",
        "未知藝術家",
        "未知专辑",
        "未知專輯",
        "群星"
    };

    internal static bool IsPlaceholderMetadata(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed.Length == 0 || PlaceholderMetadataValues.Contains(trimmed);
    }

    internal static string CleanMetadata(string? value)
    {
        if (IsPlaceholderMetadata(value))
        {
            return string.Empty;
        }

        return value!.Trim();
    }

    public void ClearCache()
    {
        lock (_cacheSync)
        {
            _cacheMap.Clear();
            _cacheLru.Clear();
        }
    }

    public void ResetCooldown() => _cooldown.Clear();

    public Task<ItunesTrackIdentity?> LookupIdentityAsync(
        TrackModel track,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(track);
        return LookupIdentityAsync(
            track.Title,
            track.Artist,
            track.Album,
            track.DurationSeconds > 0 ? track.DurationSeconds : null,
            cancellationToken);
    }

    public async Task<IReadOnlyList<string>> FindAppleMusicIdsAsync(
        string title,
        string? artist = null,
        string? album = null,
        double? durationSeconds = null,
        CancellationToken cancellationToken = default)
    {
        var identity = await LookupIdentityAsync(title, artist, album, durationSeconds, cancellationToken)
            .ConfigureAwait(false);
        return identity?.AppleMusicIds ?? Array.Empty<string>();
    }

    public async Task<ItunesTrackIdentity?> LookupIdentityAsync(
        string title,
        string? artist = null,
        string? album = null,
        double? durationSeconds = null,
        CancellationToken cancellationToken = default)
    {
        if (!CanQueryOnline())
        {
            return null;
        }

        var trimmedTitle = title?.Trim() ?? string.Empty;
        var normTitle = LyricsTextMatcher.NormalizeFull(trimmedTitle);
        if (normTitle.Length == 0)
        {
            return null;
        }

        var trimmedArtist = CleanMetadata(artist);
        var trimmedAlbum = CleanMetadata(album);
        var normArtist = LyricsTextMatcher.NormalizeFull(trimmedArtist);
        var duration = durationSeconds is > 0 && double.IsFinite(durationSeconds.Value) ? durationSeconds.Value : 0.0;
        var durBucket = duration > 0 ? (int)(duration / 2.0) : 0;
        var cacheKey = $"{normTitle}|{normArtist}|{durBucket}";

        if (TryGetCached(cacheKey, out var cached))
        {
            return cached;
        }

        if (_cooldown.IsDegraded(ItunesHost))
        {
            return null;
        }

        // Single-flight coalescer: run shared lookup under detached token (bounded by internal 4s timeouts)
        // so one caller's cancellation never aborts concurrent waiters.
        var created = new Lazy<Task<ItunesTrackIdentity?>>(
            () => RunCoalescedLookupAsync(cacheKey, trimmedTitle, trimmedArtist, trimmedAlbum, duration),
            LazyThreadSafetyMode.ExecutionAndPublication);

        var active = _inFlight.GetOrAdd(cacheKey, created);
        return await active.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves a romanized/English artist name (e.g. "Zheng Runze") to its official Simplified Chinese
    /// Apple Music artist name (e.g. "郑润泽") via US artist search + parallel CN/HK lookup.
    /// </summary>
    public async Task<string?> ResolveChineseArtistNameAsync(
        string artist,
        CancellationToken cancellationToken = default)
    {
        if (!CanQueryOnline())
        {
            return null;
        }

        var cleanArtist = CleanMetadata(artist);
        if (cleanArtist.Length == 0)
        {
            return null;
        }

        if (ChineseScriptNormalizer.ContainsCjk(cleanArtist))
        {
            return ChineseScriptNormalizer.ToSimplified(cleanArtist);
        }

        if (!_cooldown.TryAcquireRequest(ItunesHost, out var isProbe))
        {
            return null;
        }

        var health = new HealthAccumulator();
        var settled = false;

        try
        {
            var result = await ResolveChineseArtistNameCoreAsync(
                cleanArtist,
                health,
                cancellationToken).ConfigureAwait(false);

            health.ApplyToCooldown(_cooldown, ItunesHost, isProbe);
            settled = true;
            return result;
        }
        finally
        {
            if (isProbe && !settled)
            {
                _cooldown.ReleaseProbe(ItunesHost);
            }
        }
    }

    private async Task<ItunesTrackIdentity?> RunCoalescedLookupAsync(
        string cacheKey,
        string title,
        string artist,
        string album,
        double durationSeconds)
    {
        try
        {
            return await FetchIdentityUncachedAsync(cacheKey, title, artist, album, durationSeconds)
                .ConfigureAwait(false);
        }
        finally
        {
            _inFlight.TryRemove(cacheKey, out _);
        }
    }

    private async Task<ItunesTrackIdentity?> FetchIdentityUncachedAsync(
        string cacheKey,
        string title,
        string artist,
        string album,
        double durationSeconds)
    {
        if (TryGetCached(cacheKey, out var cached))
        {
            return cached;
        }

        if (!_cooldown.TryAcquireRequest(ItunesHost, out var isProbe))
        {
            return null;
        }

        var isCjk = ChineseScriptNormalizer.ContainsCjk(title) || ChineseScriptNormalizer.ContainsCjk(artist);
        // Never query degraded country=cn alone: race HK+TW for CJK or US+HK for Latin, then optional 3rd probe.
        (string Country, string Lang)[] storefronts = isCjk
            ? [("hk", "zh_cn"), ("tw", "zh_cn"), ("us", "en_us")]
            : [("us", "en_us"), ("hk", "zh_cn"), ("tw", "zh_cn")];

        var mergedScores = new Dictionary<string, double>(StringComparer.Ordinal);
        var bestScore = 0.0;
        StorefrontSearchOutcome? bestOutcome = null;
        var anyHttp200 = false;
        var allTransportFailed = true;
        TimeSpan? retryAfter = null;

        void Merge(StorefrontSearchOutcome outcome)
        {
            if (outcome.Http200) anyHttp200 = true;
            if (!outcome.TransportError) allTransportFailed = false;
            if (outcome.RetryAfter is { } ra && (retryAfter is null || ra > retryAfter))
            {
                retryAfter = ra;
            }

            foreach (var (id, score) in outcome.ScoredIds)
            {
                if (!mergedScores.TryGetValue(id, out var existing) || score > existing)
                {
                    mergedScores[id] = score;
                }
            }

            if (outcome.BestScore > bestScore)
            {
                bestScore = outcome.BestScore;
                bestOutcome = outcome;
            }
        }

        var settled = false;
        try
        {
            // Race primary 2 storefronts concurrently.
            var primaryTasks = new[]
            {
                SearchStorefrontAsync(storefronts[0].Country, storefronts[0].Lang, title, artist, album, durationSeconds, CancellationToken.None),
                SearchStorefrontAsync(storefronts[1].Country, storefronts[1].Lang, title, artist, album, durationSeconds, CancellationToken.None)
            };
            var primaryOutcomes = await Task.WhenAll(primaryTasks).ConfigureAwait(false);
            foreach (var outcome in primaryOutcomes)
            {
                Merge(outcome);
            }

            // Optional 3rd probe when at least one storefront succeeded (or didn't fail transport) and bestScore < 82.
            if (!allTransportFailed && bestScore < ThirdProbeThreshold && storefronts.Length > 2)
            {
                var third = await SearchStorefrontAsync(
                    storefronts[2].Country,
                    storefronts[2].Lang,
                    title,
                    artist,
                    album,
                    durationSeconds,
                    CancellationToken.None).ConfigureAwait(false);
                Merge(third);
            }

            // Partial-error rule: NEVER trip cooldown if ANY storefront returned HTTP 200.
            if (anyHttp200)
            {
                _cooldown.RecordSuccess(ItunesHost);
                settled = true;
            }
            else if (allTransportFailed)
            {
                _cooldown.RecordTransportFailure(ItunesHost, retryAfter);
                settled = true;
                return null;
            }
            else
            {
                if (isProbe)
                {
                    _cooldown.ReleaseProbe(ItunesHost);
                }

                settled = true;
                return null;
            }

            string? localizedTitle = null;
            string? localizedArtist = null;
            string? localizedAlbum = null;

            // Romanized/English artist fallback when initial search returned empty (e.g. "Zheng Runze" -> "郑润泽").
            if (mergedScores.Count == 0
                && !string.IsNullOrWhiteSpace(artist)
                && !ChineseScriptNormalizer.ContainsCjk(artist))
            {
                var cnArtist = await ResolveChineseArtistNameCoreAsync(artist, null, CancellationToken.None)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(cnArtist))
                {
                    var simplifiedTitle = ChineseScriptNormalizer.ToSimplified(title);
                    var retryOutcome = await SearchStorefrontAsync(
                        "hk",
                        "zh_cn",
                        simplifiedTitle,
                        cnArtist,
                        album,
                        durationSeconds,
                        CancellationToken.None).ConfigureAwait(false);
                    Merge(retryOutcome);

                    if (bestOutcome is not null)
                    {
                        localizedTitle = ChineseScriptNormalizer.ToSimplified(bestOutcome.BestTitle);
                        localizedArtist = ChineseScriptNormalizer.ToSimplified(bestOutcome.BestArtist);
                        localizedAlbum = string.IsNullOrWhiteSpace(bestOutcome.BestAlbum)
                            ? null
                            : ChineseScriptNormalizer.ToSimplified(bestOutcome.BestAlbum);
                    }
                    else
                    {
                        localizedTitle = simplifiedTitle;
                        localizedArtist = cnArtist;
                        localizedAlbum = string.IsNullOrWhiteSpace(album)
                            ? null
                            : ChineseScriptNormalizer.ToSimplified(album);
                    }
                }
            }

            var orderedIds = mergedScores
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key)
                .Take(MaxAppleMusicIds)
                .ToArray();

            if (orderedIds.Length == 0 && localizedArtist is null)
            {
                // Negatively cache ONLY when at least one storefront returned HTTP 200 with zero matches.
                PutCache(cacheKey, null, NegativeCacheTtl);
                return null;
            }

            // Cross-storefront Simplified Chinese localization when best match lacks CJK characters.
            var needsLocalization = orderedIds.Length > 0
                && localizedTitle is null
                && (!ChineseScriptNormalizer.ContainsCjk(bestOutcome?.BestTitle)
                    || ((isCjk || !string.IsNullOrWhiteSpace(artist))
                        && !string.IsNullOrWhiteSpace(bestOutcome?.BestArtist)
                        && !ChineseScriptNormalizer.ContainsCjk(bestOutcome?.BestArtist)));

            if (needsLocalization)
            {
                var localized = await LocalizeTrackIdsToChineseAsync(
                    orderedIds,
                    LyricsTextMatcher.ExtractVersionTags(title),
                    durationSeconds * 1000.0,
                    CancellationToken.None).ConfigureAwait(false);
                if (localized is { } loc)
                {
                    localizedTitle = loc.Title;
                    localizedArtist = loc.Artist;
                    localizedAlbum = loc.Album;
                }
            }

            var identity = new ItunesTrackIdentity(
                AppleMusicIds: orderedIds,
                Title: bestOutcome?.BestTitle ?? title,
                Artist: bestOutcome?.BestArtist ?? (artist.Length > 0 ? artist : null),
                Album: bestOutcome?.BestAlbum ?? (album.Length > 0 ? album : null),
                HdCoverUrl: bestOutcome?.BestHdCoverUrl,
                DurationSeconds: bestOutcome is { BestDurationSeconds: > 0 } ? bestOutcome.BestDurationSeconds : durationSeconds,
                Storefront: bestOutcome?.BestStorefront,
                LocalizedTitle: localizedTitle,
                LocalizedArtist: localizedArtist,
                LocalizedAlbum: localizedAlbum);

            PutCache(cacheKey, identity, PositiveCacheTtl);
            return identity;
        }
        finally
        {
            if (isProbe && !settled)
            {
                _cooldown.ReleaseProbe(ItunesHost);
            }
        }
    }

    private async Task<StorefrontSearchOutcome> SearchStorefrontAsync(
        string country,
        string lang,
        string title,
        string artist,
        string album,
        double durationSeconds,
        CancellationToken cancellationToken)
    {
        var core = LyricsTextMatcher.CoreTitle(title);
        if (string.IsNullOrWhiteSpace(core))
        {
            core = title.Trim();
        }

        var primaryArtist = ExtractPrimaryArtist(artist);
        var term = string.IsNullOrWhiteSpace(primaryArtist)
            ? core
            : $"{core} {primaryArtist}".Trim();
        if (term.Length > 120)
        {
            term = term[..120].Trim();
        }

        if (term.Length == 0)
        {
            return StorefrontSearchOutcome.Empty();
        }

        var url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(term)}&media=music&entity=song&limit=12&country={country}&lang={lang}";
        var reply = await SendGetTextAsync(url, MaxSearchPayloadBytes, cancellationToken).ConfigureAwait(false);
        if (reply.IsTransportError)
        {
            return StorefrontSearchOutcome.Empty(transportError: true, retryAfter: reply.RetryAfter);
        }

        if (reply.StatusCode == HttpStatusCode.TooManyRequests || (reply.StatusCode is { } sc && (int)sc >= 500))
        {
            return StorefrontSearchOutcome.Empty(transportError: true, retryAfter: reply.RetryAfter);
        }

        if (reply.StatusCode != HttpStatusCode.OK)
        {
            return StorefrontSearchOutcome.Empty(http200: false, transportError: false);
        }

        if (string.IsNullOrWhiteSpace(reply.Body))
        {
            return StorefrontSearchOutcome.Empty(http200: true);
        }

        return ScoreSearchPayload(reply.Body, title, artist, album, durationSeconds, country);
    }

    private async Task<(string Title, string Artist, string? Album)?> LocalizeTrackIdsToChineseAsync(
        IReadOnlyList<string> orderedIds,
        IReadOnlySet<string> expectedVersions,
        double expectedDurationMs,
        CancellationToken cancellationToken)
    {
        var idParam = string.Join(',', orderedIds.Take(MaxAppleMusicIds));
        if (idParam.Length == 0)
        {
            return null;
        }

        var cnTask = FetchLocalizedRegionAsync(idParam, "cn", orderedIds, expectedVersions, expectedDurationMs, cancellationToken);
        var hkTask = FetchLocalizedRegionAsync(idParam, "hk", orderedIds, expectedVersions, expectedDurationMs, cancellationToken);
        var results = await Task.WhenAll(cnTask, hkTask).ConfigureAwait(false);
        return results[0] ?? results[1];
    }

    private async Task<(string Title, string Artist, string? Album)?> FetchLocalizedRegionAsync(
        string idParam,
        string country,
        IReadOnlyList<string> orderedIds,
        IReadOnlySet<string> expectedVersions,
        double expectedDurationMs,
        CancellationToken cancellationToken)
    {
        var url = $"https://itunes.apple.com/lookup?id={idParam}&country={country}&lang=zh_cn";
        var reply = await SendGetTextAsync(url, MaxLookupPayloadBytes, cancellationToken).ConfigureAwait(false);
        if (reply.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(reply.Body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(reply.Body.TrimStart('\uFEFF'));
            if (!doc.RootElement.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var byId = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var inspected = 0;
            foreach (var row in rows.EnumerateArray())
            {
                if (++inspected > 12 || row.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var kind = ReadString(row, "kind");
                if (!string.IsNullOrEmpty(kind) && !kind.Equals("song", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var tid = ReadNumericId(row, "trackId");
                if (tid is not null && !byId.ContainsKey(tid))
                {
                    byId[tid] = row;
                }
            }

            foreach (var id in orderedIds)
            {
                if (!byId.TryGetValue(id, out var candidate))
                {
                    continue;
                }

                var candMs = ReadDouble(candidate, "trackTimeMillis");
                if (expectedDurationMs > 10_000.0 && candMs > 10_000.0 && Math.Abs(expectedDurationMs - candMs) > 12_000.0)
                {
                    continue;
                }

                var candName = ReadString(candidate, "trackName") ?? string.Empty;
                if (!LyricsTextMatcher.ExtractVersionTags(candName).SetEquals(expectedVersions))
                {
                    continue;
                }

                var lt = ChineseScriptNormalizer.ToSimplified(candName).Trim();
                var la = ChineseScriptNormalizer.ToSimplified(ReadString(candidate, "artistName")).Trim();
                var lAlb = ChineseScriptNormalizer.ToSimplified(ReadString(candidate, "collectionName")).Trim();
                if (ChineseScriptNormalizer.ContainsCjk(lt) || ChineseScriptNormalizer.ContainsCjk(la))
                {
                    return (lt, la, lAlb.Length > 0 ? lAlb : null);
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<string?> ResolveChineseArtistNameCoreAsync(
        string artist,
        HealthAccumulator? health,
        CancellationToken cancellationToken)
    {
        var searchUrl = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(artist)}&media=music&entity=musicArtist&limit=5&country=us&lang=en_us";
        var reply = await SendGetTextAsync(searchUrl, MaxLookupPayloadBytes, cancellationToken).ConfigureAwait(false);
        var isServerOrRateError = reply.StatusCode == HttpStatusCode.TooManyRequests
            || (reply.StatusCode is { } status && (int)status >= 500);
        health?.Record(
            reply.StatusCode == HttpStatusCode.OK,
            reply.IsTransportError || isServerOrRateError,
            reply.RetryAfter);

        if (reply.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(reply.Body))
        {
            return null;
        }

        var artistIds = new List<string>(3);
        try
        {
            using var doc = JsonDocument.Parse(reply.Body.TrimStart('\uFEFF'));
            if (doc.RootElement.TryGetProperty("results", out var rows) && rows.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in rows.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var aid = ReadNumericId(row, "artistId");
                    var name = ReadString(row, "artistName");
                    if (aid is null || string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    if (LyricsTextMatcher.AreArtistsCompatible(artist, name) && !artistIds.Contains(aid, StringComparer.Ordinal))
                    {
                        artistIds.Add(aid);
                        if (artistIds.Count == 3)
                        {
                            break;
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        if (artistIds.Count == 0)
        {
            return null;
        }

        var idParam = string.Join(',', artistIds);
        var cnTask = LookupChineseArtistInStorefrontAsync(idParam, "cn", health, cancellationToken);
        var hkTask = LookupChineseArtistInStorefrontAsync(idParam, "hk", health, cancellationToken);
        var results = await Task.WhenAll(cnTask, hkTask).ConfigureAwait(false);
        return results[0] ?? results[1];
    }

    private async Task<string?> LookupChineseArtistInStorefrontAsync(
        string idParam,
        string country,
        HealthAccumulator? health,
        CancellationToken cancellationToken)
    {
        var url = $"https://itunes.apple.com/lookup?id={idParam}&country={country}&lang=zh_cn";
        var reply = await SendGetTextAsync(url, MaxLookupPayloadBytes, cancellationToken).ConfigureAwait(false);
        var isServerOrRateError = reply.StatusCode == HttpStatusCode.TooManyRequests
            || (reply.StatusCode is { } status && (int)status >= 500);
        health?.Record(
            reply.StatusCode == HttpStatusCode.OK,
            reply.IsTransportError || isServerOrRateError,
            reply.RetryAfter);

        if (reply.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(reply.Body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(reply.Body.TrimStart('\uFEFF'));
            if (!doc.RootElement.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var name = ReadString(row, "artistName");
                if (!string.IsNullOrWhiteSpace(name) && ChineseScriptNormalizer.ContainsCjk(name))
                {
                    return ChineseScriptNormalizer.ToSimplified(name.Trim());
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static StorefrontSearchOutcome ScoreSearchPayload(
        string body,
        string queryTitle,
        string queryArtist,
        string queryAlbum,
        double expectedDurationSeconds,
        string storefront)
    {
        try
        {
            using var doc = JsonDocument.Parse(body.TrimStart('\uFEFF'));
            if (!doc.RootElement.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array)
            {
                return StorefrontSearchOutcome.Empty(http200: true);
            }

            var inputVersions = LyricsTextMatcher.ExtractVersionTags(queryTitle);
            var expectedMs = expectedDurationSeconds * 1000.0;
            var searchCore = LyricsTextMatcher.CoreTitle(queryTitle);
            if (string.IsNullOrWhiteSpace(searchCore))
            {
                searchCore = queryTitle;
            }

            var queryRequestsCoverNoise = LyricsTextMatcher.IsCoverOrTributeNoise(queryTitle, queryAlbum);
            var scored = new Dictionary<string, double>(StringComparer.Ordinal);
            var bestScore = 0.0;
            string? bestTitle = null;
            string? bestArtist = null;
            string? bestAlbum = null;
            var bestDurationSec = 0.0;
            string? bestHdCoverUrl = null;

            var idx = 0;
            foreach (var row in rows.EnumerateArray())
            {
                if (idx >= 20)
                {
                    break;
                }

                var currentIndex = idx++;
                if (row.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var kind = ReadString(row, "kind");
                if (!string.IsNullOrEmpty(kind) && !kind.Equals("song", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var trackId = ReadNumericId(row, "trackId");
                var trackName = ReadString(row, "trackName");
                if (trackId is null || string.IsNullOrWhiteSpace(trackName))
                {
                    continue;
                }

                var artistName = ReadString(row, "artistName") ?? string.Empty;
                var collectionName = ReadString(row, "collectionName") ?? string.Empty;
                var trackTimeMs = ReadDouble(row, "trackTimeMillis");

                if (!LyricsTextMatcher.ExtractVersionTags(trackName).SetEquals(inputVersions))
                {
                    continue;
                }

                if (expectedMs > 10_000.0 && trackTimeMs > 10_000.0 && Math.Abs(expectedMs - trackTimeMs) > 12_000.0)
                {
                    continue;
                }

                if (!queryRequestsCoverNoise && LyricsTextMatcher.IsCoverOrTributeNoise(trackName, collectionName, artistName))
                {
                    continue;
                }

                var candCore = LyricsTextMatcher.CoreTitle(trackName);
                if (string.IsNullOrWhiteSpace(candCore))
                {
                    candCore = trackName;
                }

                var titleSim = Math.Max(
                    LyricsTextMatcher.TextSimilarity(queryTitle, trackName),
                    LyricsTextMatcher.TextSimilarity(searchCore, candCore));
                if (titleSim < 0.65)
                {
                    continue;
                }

                double artistSim;
                if (string.IsNullOrWhiteSpace(queryArtist))
                {
                    artistSim = 0.70;
                }
                else
                {
                    var sim = LyricsTextMatcher.TextSimilarity(queryArtist, artistName);
                    var compat = LyricsTextMatcher.AreArtistsCompatible(queryArtist, artistName);
                    if (sim < 0.45 && !compat)
                    {
                        continue;
                    }

                    artistSim = compat ? Math.Max(sim, 0.78) : sim;
                }

                var albumSim = !string.IsNullOrWhiteSpace(queryAlbum) && !string.IsNullOrWhiteSpace(collectionName)
                    ? LyricsTextMatcher.TextSimilarity(queryAlbum, collectionName)
                    : 0.0;
                var durationBonus = ComputeDurationBonus(expectedMs, trackTimeMs);
                var score = titleSim * 50.0 + artistSim * 25.0 + albumSim * 15.0 + durationBonus + Math.Max(0, 8 - currentIndex);

                if (score < MinCandidateScore)
                {
                    continue;
                }

                if (!scored.TryGetValue(trackId, out var prevScore) || score > prevScore)
                {
                    scored[trackId] = score;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestTitle = trackName;
                    bestArtist = artistName;
                    bestAlbum = collectionName;
                    bestDurationSec = trackTimeMs > 0 ? trackTimeMs / 1000.0 : expectedDurationSeconds;

                    var rawArtwork = ReadString(row, "artworkUrl100");
                    if (string.IsNullOrWhiteSpace(rawArtwork))
                    {
                        rawArtwork = ReadString(row, "artworkUrl60");
                    }

                    bestHdCoverUrl = string.IsNullOrWhiteSpace(rawArtwork)
                        ? null
                        : ArtworkUrlNormalizer.UpgradeToHd(rawArtwork);
                }
            }

            return new StorefrontSearchOutcome(
                Http200: true,
                TransportError: false,
                RetryAfter: null,
                ScoredIds: scored,
                BestScore: bestScore,
                BestTitle: bestTitle,
                BestArtist: bestArtist,
                BestAlbum: bestAlbum,
                BestStorefront: storefront,
                BestDurationSeconds: bestDurationSec,
                BestHdCoverUrl: bestHdCoverUrl);
        }
        catch (JsonException)
        {
            return StorefrontSearchOutcome.Empty(http200: true);
        }
    }

    private async Task<HttpReply> SendGetTextAsync(string url, int maxBytes, CancellationToken cancellationToken)
    {
        using var wallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wallCts.CancelAfter(WallTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.UserAgent.ParseAdd("PrismWave/1.0 (+https://github.com/shanbei2033/PrismWave)");

            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(wallCts.Token);
            headerCts.CancelAfter(ReadTimeout);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                headerCts.Token).ConfigureAwait(false);

            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return new HttpReply(response.StatusCode, string.Empty, false, retryAfter);
            }

            if (response.Content.Headers.ContentLength is > 0 && response.Content.Headers.ContentLength > maxBytes)
            {
                return new HttpReply(response.StatusCode, string.Empty, false, retryAfter);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(wallCts.Token).ConfigureAwait(false);
            var body = await ReadUtf8BoundedAsync(stream, maxBytes, wallCts.Token).ConfigureAwait(false);
            return new HttpReply(HttpStatusCode.OK, body, false, retryAfter);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new HttpReply(null, string.Empty, true, null);
        }
        catch (HttpRequestException)
        {
            return new HttpReply(null, string.Empty, true, null);
        }
        catch (IOException)
        {
            return new HttpReply(null, string.Empty, true, null);
        }
    }

    private static async Task<string> ReadUtf8BoundedAsync(Stream stream, int maxBytes, CancellationToken wallToken)
    {
        using var ms = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(16384);
        try
        {
            while (true)
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(wallToken);
                readCts.CancelAfter(ReadTimeout);
                var read = await stream.ReadAsync(buffer.AsMemory(0, 16384), readCts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                if (ms.Length + read > maxBytes)
                {
                    throw new IOException("iTunes response exceeded maximum allowed payload size.");
                }

                ms.Write(buffer, 0, read);
            }

            return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static TimeSpan? ParseRetryAfter(RetryConditionHeaderValue? header)
    {
        if (header is null)
        {
            return null;
        }

        if (header.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return delta;
        }

        if (header.Date is { } date)
        {
            var remaining = date - DateTimeOffset.UtcNow;
            if (remaining > TimeSpan.Zero)
            {
                return remaining;
            }
        }

        return null;
    }

    private bool CanQueryOnline() => _canQuery is null || _canQuery();

    private bool TryGetCached(string key, out ItunesTrackIdentity? value)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_cacheSync)
        {
            if (_cacheMap.TryGetValue(key, out var node))
            {
                if (now < node.Value.ExpiresAt)
                {
                    _cacheLru.Remove(node);
                    _cacheLru.AddFirst(node);
                    value = node.Value.Value;
                    return true;
                }

                _cacheLru.Remove(node);
                _cacheMap.Remove(key);
            }
        }

        value = null;
        return false;
    }

    private void PutCache(string key, ItunesTrackIdentity? value, TimeSpan ttl)
    {
        var record = new CacheRecord(key, value, DateTimeOffset.UtcNow + ttl);
        lock (_cacheSync)
        {
            if (_cacheMap.TryGetValue(key, out var existing))
            {
                _cacheLru.Remove(existing);
                _cacheMap.Remove(key);
            }

            var node = _cacheLru.AddFirst(record);
            _cacheMap[key] = node;

            while (_cacheMap.Count > MaxCacheEntries && _cacheLru.Last is { } oldest)
            {
                _cacheLru.RemoveLast();
                _cacheMap.Remove(oldest.Value.Key);
            }
        }
    }

    private static double ComputeDurationBonus(double expectedMs, double candidateMs)
    {
        if (expectedMs <= 0.0 || candidateMs <= 0.0)
        {
            return 0.0;
        }

        var delta = Math.Abs(expectedMs - candidateMs);
        return delta switch
        {
            <= 3_000.0 => 14.0,
            <= 8_000.0 => 8.0,
            <= 15_000.0 => 3.0,
            <= 30_000.0 => -8.0,
            _ => -30.0
        };
    }

    private static string? ExtractPrimaryArtist(string? artist)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return null;
        }

        var parts = PrimaryArtistSplitRegex().Split(artist.Trim());
        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return artist.Trim();
    }

    private static string? ReadString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static string? ReadNumericId(JsonElement element, string property)
    {
        var raw = ReadString(element, property);
        if (string.IsNullOrEmpty(raw) || raw.Length > 20 || raw[0] == '0')
        {
            return null;
        }

        foreach (var ch in raw)
        {
            if (ch is < '0' or > '9')
            {
                return null;
            }
        }

        return raw;
    }

    private static double ReadDouble(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
        {
            return 0.0;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) && number > 0)
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
            && parsed > 0)
        {
            return parsed;
        }

        return 0.0;
    }

    [GeneratedRegex(@"(?:\s*(?:[,，、;；&＆~～×]|\b(?:feat\.?|ft\.?|featuring|with|and)\b)\s*|\s+/\s+|\s+[xX]\s+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrimaryArtistSplitRegex();
}
