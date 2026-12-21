using System.Collections.Frozen;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

/// <summary>
/// Tier-1 public word-synced community TTML client covering:
/// 1. AMLL Static jsDelivr (`amll-dev/amll-ttml-db@main`: `ncm-lyrics`, `qq-lyrics`, `am-lyrics`)
/// 2. LunaBeat TTML Hub (`2755337087.github.io/ttml-hub`)
/// 3. Zennmn `am-lyrics` (`fastly.jsdelivr.net`, `cdn.jsdelivr.net`, `raw.githubusercontent.com`)
/// Enforces strict HTTPS host allowlists, redirect validation, <= 8 MB index / <= 384 KB TTML caps,
/// 7-day atomic disk caching with stale fallback, decoupled background index loading,
/// and 180s per-host cooldown (never tripped on HTTP 404 or caller cancellation).
/// </summary>
public sealed class CommunityTtmlLyricsClient
{
    public const int MaxIndexBytes = 8 * 1024 * 1024;
    public const int MaxTtmlBytes = 384 * 1024;
    private const int MaxManifestBytes = 512 * 1024;
    private const int MaxRedirects = 2;

    private const string LunaBeatHost = "2755337087.github.io";
    private const string LunaBeatBase = "https://2755337087.github.io/ttml-hub";
    private const string LunaBeatApiV1 = "https://2755337087.github.io/ttml-hub/api/v1";
    private const string LunaBeatCacheFileName = "lunabeat-songs.json";
    private const string ZennmnCacheFileName = "zennmn-index.json";

    private static readonly TimeSpan IndexMaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan IndexReadTimeout = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan IndexWallTimeout = TimeSpan.FromSeconds(14);
    private static readonly TimeSpan TtmlReadTimeout = TimeSpan.FromSeconds(3.5);
    private static readonly TimeSpan TtmlWallTimeout = TimeSpan.FromSeconds(6);

    private static readonly FrozenSet<string> AllowedHosts = new[]
    {
        "2755337087.github.io",
        "fastly.jsdelivr.net",
        "cdn.jsdelivr.net",
        "raw.githubusercontent.com"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly (string Host, string BaseUrl)[] AmllStaticMirrors =
    [
        ("fastly.jsdelivr.net", "https://fastly.jsdelivr.net/gh/amll-dev/amll-ttml-db@main"),
        ("cdn.jsdelivr.net", "https://cdn.jsdelivr.net/gh/amll-dev/amll-ttml-db@main")
    ];

    private static readonly (string Host, string BaseUrl)[] ZennmnMirrors =
    [
        ("fastly.jsdelivr.net", "https://fastly.jsdelivr.net/gh/Zennmn/am-lyrics@main"),
        ("cdn.jsdelivr.net", "https://cdn.jsdelivr.net/gh/Zennmn/am-lyrics@main"),
        ("raw.githubusercontent.com", "https://raw.githubusercontent.com/Zennmn/am-lyrics/main")
    ];

    private readonly HttpClient _httpClient;
    private readonly Func<bool> _canQuery;
    private readonly ItunesCatalogService _itunes;
    private readonly HostCooldownGuard _cooldown;
    private readonly string _cacheDirectory;
    private readonly TimeProvider _timeProvider;

    private readonly object _lunaBeatGate = new();
    private (DateTimeOffset LoadedAt, string BaseUrl, TtmlHubIndex Index)? _lunaBeatMemory;
    private Task<(string BaseUrl, TtmlHubIndex Index)?>? _lunaBeatInFlight;

    private readonly object _zennmnGate = new();
    private (DateTimeOffset LoadedAt, TtmlHubIndex Index)? _zennmnMemory;
    private Task<TtmlHubIndex?>? _zennmnInFlight;

    public CommunityTtmlLyricsClient(
        HttpClient httpClient,
        Func<bool>? canQuery = null,
        ItunesCatalogService? itunesCatalog = null,
        HostCooldownGuard? cooldown = null,
        string? cacheDirectory = null,
        TimeProvider? timeProvider = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _canQuery = canQuery ?? (() => true);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _cooldown = cooldown ?? new HostCooldownGuard(timeProvider: _timeProvider);
        _itunes = itunesCatalog ?? new ItunesCatalogService(httpClient, _canQuery, _cooldown);
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PrismWave",
                "ttml_index_cache")
            : cacheDirectory;
    }

    internal HostCooldownGuard CooldownGuard => _cooldown;

    /// <summary>
    /// Prewarms both LunaBeat and Zennmn community TTML indexes in the background when online mode is enabled.
    /// </summary>
    public async Task PrewarmIndexesAsync(CancellationToken cancellationToken = default)
    {
        if (!_canQuery())
        {
            return;
        }

        try
        {
            await Task.WhenAll(
                SafePrewarmAsync(() => LoadLunaBeatIndexAsync(cancellationToken)),
                SafePrewarmAsync(() => LoadZennmnIndexAsync(cancellationToken))).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Clears in-memory indexes and host cooldown states.
    /// </summary>
    public void ClearMemoryCache()
    {
        lock (_lunaBeatGate)
        {
            _lunaBeatMemory = null;
        }

        lock (_zennmnGate)
        {
            _zennmnMemory = null;
        }

        _cooldown.Clear();
    }

    /// <summary>
    /// Queries AMLL Static jsDelivr (`amll-dev/amll-ttml-db@main`) covering 0ms China ID fast paths
    /// (`ncm-lyrics/{id}.ttml`, `qq-lyrics/{mid}.ttml`) and Apple Music IDs (`am-lyrics/{id}.ttml`).
    /// Never retries `Steve-xmh` or sibling CDN mirrors on HTTP 404.
    /// </summary>
    public async Task<LyricsDocumentModel?> FindAmllStaticAsync(
        TrackModel track,
        string? ncmId = null,
        string? qqMid = null,
        IReadOnlyList<string>? directAppleMusicIds = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_canQuery())
        {
            return null;
        }

        var directPaths = new List<string>(5);
        if (ValidNumericId(ncmId))
        {
            directPaths.Add($"ncm-lyrics/{ncmId}.ttml");
        }

        var effectiveMid = qqMid ?? AmllLyricsClient.ExtractQqMid(track);
        if (ValidQqMid(effectiveMid))
        {
            directPaths.Add($"qq-lyrics/{effectiveMid}.ttml");
        }

        var triedAppleIds = new HashSet<string>(StringComparer.Ordinal);
        if (directAppleMusicIds is not null)
        {
            foreach (var appleId in directAppleMusicIds.Where(ValidNumericId).Distinct(StringComparer.Ordinal).Take(3))
            {
                triedAppleIds.Add(appleId);
                directPaths.Add($"am-lyrics/{appleId}.ttml");
            }
        }

        foreach (var relPath in directPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var doc = await FetchAmllStaticRelativePathAsync(relPath, track, cancellationToken).ConfigureAwait(false);
            if (doc is not null)
            {
                return doc;
            }
        }

        var title = AmllLyricsClient.Title(track);
        if (title.Length == 0)
        {
            return null;
        }

        var identity = await TryLookupItunesAsync(track, title, cancellationToken).ConfigureAwait(false);
        if (identity?.AppleMusicIds is not { Count: > 0 } lookedUpIds)
        {
            return null;
        }

        foreach (var appleId in lookedUpIds.Where(id => ValidNumericId(id) && triedAppleIds.Add(id)).Take(3))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var doc = await FetchAmllStaticRelativePathAsync($"am-lyrics/{appleId}.ttml", track, cancellationToken).ConfigureAwait(false);
            if (doc is not null)
            {
                return doc;
            }
        }

        return null;
    }

    /// <summary>
    /// Queries LunaBeat TTML Hub (`2755337087.github.io/ttml-hub`) using nested `sourceIds.appleMusicId[]`
    /// and O(1) normalized title buckets with 7-day + stale disk fallback.
    /// </summary>
    public async Task<LyricsDocumentModel?> FindLunaBeatAsync(
        TrackModel track,
        IReadOnlyList<string>? directAppleMusicIds = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_canQuery())
        {
            return null;
        }

        var title = AmllLyricsClient.Title(track);
        if (title.Length == 0)
        {
            return null;
        }

        var loaded = await LoadLunaBeatIndexAsync(cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return null;
        }

        var (baseUrl, index) = loaded.Value;
        var identity = await TryLookupItunesAsync(track, title, cancellationToken).ConfigureAwait(false);
        var appleIds = MergeAppleIds(directAppleMusicIds, identity?.AppleMusicIds);
        var match = index.FindMatch(track, title, appleIds, identity);
        if (match is null)
        {
            return null;
        }

        string ttmlUrl;
        if (match.Path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!IsAllowedHttpsUrl(match.Path))
            {
                return null;
            }

            ttmlUrl = match.Path;
        }
        else
        {
            var encoded = EncodeRelativePathSegments(match.Path);
            if (encoded is null)
            {
                return null;
            }

            ttmlUrl = $"{baseUrl.TrimEnd('/')}/{encoded}";
        }

        var reply = await FetchAllowedTextAsync(
            ttmlUrl,
            MaxTtmlBytes,
            TtmlReadTimeout,
            TtmlWallTimeout,
            cancellationToken).ConfigureAwait(false);

        if (reply.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(reply.Body))
        {
            return null;
        }

        return ParseTtmlWithDurationGuard(reply.Body, track, "LunaBeat");
    }

    /// <summary>
    /// Queries Zennmn `am-lyrics` across all 3 mirrors (`fastly.jsdelivr.net`, `cdn.jsdelivr.net`,
    /// `raw.githubusercontent.com`) with parallel mirror racing for index load and 7-day + stale disk fallback.
    /// </summary>
    public async Task<LyricsDocumentModel?> FindZennmnAsync(
        TrackModel track,
        IReadOnlyList<string>? directAppleMusicIds = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_canQuery())
        {
            return null;
        }

        var title = AmllLyricsClient.Title(track);
        if (title.Length == 0)
        {
            return null;
        }

        var index = await LoadZennmnIndexAsync(cancellationToken).ConfigureAwait(false);
        if (index is null)
        {
            return null;
        }

        var identity = await TryLookupItunesAsync(track, title, cancellationToken).ConfigureAwait(false);
        var appleIds = MergeAppleIds(directAppleMusicIds, identity?.AppleMusicIds);
        var match = index.FindMatch(track, title, appleIds, identity);
        if (match is null)
        {
            return null;
        }

        var encodedPath = EncodeRelativePathSegments(match.Path);
        if (encodedPath is null)
        {
            return null;
        }

        foreach (var (_, baseUrl) in ZennmnMirrors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var url = $"{baseUrl}/{encodedPath}";
            var reply = await FetchAllowedTextAsync(
                url,
                MaxTtmlBytes,
                TtmlReadTimeout,
                TtmlWallTimeout,
                cancellationToken).ConfigureAwait(false);

            if (reply.StatusCode == HttpStatusCode.OK && !string.IsNullOrWhiteSpace(reply.Body))
            {
                return ParseTtmlWithDurationGuard(reply.Body, track, "Zennmn");
            }

            if (reply.StatusCode == HttpStatusCode.NotFound)
            {
                // Missing file in the same repo will also 404 on sibling mirrors; never trip cooldown.
                return null;
            }
        }

        return null;
    }

    private async Task<LyricsDocumentModel?> FetchAmllStaticRelativePathAsync(
        string relPath,
        TrackModel track,
        CancellationToken cancellationToken)
    {
        foreach (var (_, baseUrl) in AmllStaticMirrors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reply = await FetchAllowedTextAsync(
                $"{baseUrl}/{relPath}",
                MaxTtmlBytes,
                TtmlReadTimeout,
                TtmlWallTimeout,
                cancellationToken).ConfigureAwait(false);

            if (reply.StatusCode == HttpStatusCode.OK && !string.IsNullOrWhiteSpace(reply.Body))
            {
                return ParseTtmlWithDurationGuard(reply.Body, track, "AMLL");
            }

            if (reply.StatusCode == HttpStatusCode.NotFound)
            {
                // Missing TTML on amll-dev/amll-ttml-db@main: do NOT retry Steve-xmh or sibling jsDelivr mirror.
                return null;
            }
        }

        return null;
    }

    private Task<(string BaseUrl, TtmlHubIndex Index)?> LoadLunaBeatIndexAsync(CancellationToken callerToken)
    {
        var now = _timeProvider.GetUtcNow();
        Task<(string BaseUrl, TtmlHubIndex Index)?> task;

        lock (_lunaBeatGate)
        {
            if (_lunaBeatMemory is { } cached && now - cached.LoadedAt < IndexMaxAge)
            {
                return Task.FromResult<(string BaseUrl, TtmlHubIndex Index)?>((cached.BaseUrl, cached.Index));
            }

            task = _lunaBeatInFlight ??= RunDecoupledLunaBeatIndexLoadAsync();
        }

        return task.WaitAsync(callerToken);
    }

    private async Task<(string BaseUrl, TtmlHubIndex Index)?> RunDecoupledLunaBeatIndexLoadAsync()
    {
        try
        {
            return await FetchOrLoadLunaBeatIndexAsync().ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
        finally
        {
            lock (_lunaBeatGate)
            {
                _lunaBeatInFlight = null;
            }
        }
    }

    private async Task<(string BaseUrl, TtmlHubIndex Index)?> FetchOrLoadLunaBeatIndexAsync()
    {
        var freshDisk = await ReadDiskIndexCacheAsync(LunaBeatCacheFileName, allowExpired: false).ConfigureAwait(false);
        if (freshDisk is not null)
        {
            var parsed = ParseHubIndex(freshDisk);
            if (parsed.Entries.Count > 0)
            {
                SetLunaBeatMemory(LunaBeatBase, parsed);
                return (LunaBeatBase, parsed);
            }
        }

        async Task<(string BaseUrl, TtmlHubIndex Index)?> FallbackStaleAsync()
        {
            var stale = await ReadDiskIndexCacheAsync(LunaBeatCacheFileName, allowExpired: true).ConfigureAwait(false);
            if (stale is null) return null;
            var parsed = ParseHubIndex(stale);
            if (parsed.Entries.Count == 0) return null;
            SetLunaBeatMemory(LunaBeatBase, parsed);
            return (LunaBeatBase, parsed);
        }

        if (_cooldown.IsDegraded(LunaBeatHost))
        {
            return await FallbackStaleAsync().ConfigureAwait(false);
        }

        var indexUrl = $"{LunaBeatApiV1}/songs.json";
        var contentBase = LunaBeatBase;

        var manifestReply = await FetchAllowedTextAsync(
            $"{LunaBeatApiV1}/manifest.json",
            MaxManifestBytes,
            IndexReadTimeout,
            IndexWallTimeout,
            CancellationToken.None).ConfigureAwait(false);

        if (manifestReply.TransportFailed)
        {
            return await FallbackStaleAsync().ConfigureAwait(false);
        }

        if (manifestReply.StatusCode == HttpStatusCode.OK && !string.IsNullOrWhiteSpace(manifestReply.Body))
        {
            if (!TryParseLunaBeatManifest(manifestReply.Body, ref contentBase, ref indexUrl))
            {
                return await FallbackStaleAsync().ConfigureAwait(false);
            }
        }

        var indexReply = await FetchAllowedTextAsync(
            indexUrl,
            MaxIndexBytes,
            IndexReadTimeout,
            IndexWallTimeout,
            CancellationToken.None).ConfigureAwait(false);

        if (indexReply.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(indexReply.Body))
        {
            return await FallbackStaleAsync().ConfigureAwait(false);
        }

        var hubIndex = ParseHubIndex(indexReply.Body);
        if (hubIndex.Entries.Count == 0)
        {
            return await FallbackStaleAsync().ConfigureAwait(false);
        }

        await WriteDiskIndexCacheAsync(LunaBeatCacheFileName, indexReply.Body).ConfigureAwait(false);
        SetLunaBeatMemory(contentBase, hubIndex);
        return (contentBase, hubIndex);
    }

    internal static bool TryParseLunaBeatManifest(string rawBody, ref string contentBase, ref string indexUrl)
    {
        try
        {
            var trimmed = rawBody.TrimStart('\uFEFF').Trim();
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var root = doc.RootElement;
            if (root.TryGetProperty("syncedLyrics", out _) || root.TryGetProperty("plainLyrics", out _))
            {
                return false;
            }

            var baseOverride = ReadJsonString(root, "baseUrl") ?? ReadJsonString(root, "base");
            if (!string.IsNullOrWhiteSpace(baseOverride)
                && Uri.TryCreate(baseOverride, UriKind.Absolute, out var parsedBase)
                && parsedBase.Scheme == Uri.UriSchemeHttps
                && string.Equals(parsedBase.Host, LunaBeatHost, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrEmpty(parsedBase.UserInfo)
                && parsedBase.IsDefaultPort)
            {
                contentBase = baseOverride.TrimEnd('/');
            }

            // Read manifest["index"] FIRST, falling back to songsUrl / songsIndex / indexPath / songs.
            var songsPath = ReadJsonString(root, "index")
                ?? ReadJsonString(root, "songsUrl")
                ?? ReadJsonString(root, "songsIndex")
                ?? ReadJsonString(root, "indexPath")
                ?? ReadJsonString(root, "songs");

            if (!string.IsNullOrWhiteSpace(songsPath))
            {
                if (songsPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (IsAllowedHttpsUrl(songsPath))
                    {
                        indexUrl = songsPath;
                    }
                }
                else
                {
                    var cleanRel = songsPath.TrimStart('/');
                    var encoded = EncodeRelativePathSegments(cleanRel);
                    if (encoded is not null)
                    {
                        // Relative non-api/v1/ paths resolve against /ttml-hub/api/v1/ (e.g. "songs.json" -> /api/v1/songs.json).
                        indexUrl = cleanRel.StartsWith("api/v1/", StringComparison.OrdinalIgnoreCase)
                            ? $"{contentBase}/{encoded}"
                            : $"{LunaBeatApiV1}/{encoded}";
                    }
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private void SetLunaBeatMemory(string baseUrl, TtmlHubIndex index)
    {
        lock (_lunaBeatGate)
        {
            _lunaBeatMemory = (_timeProvider.GetUtcNow(), baseUrl, index);
        }
    }

    private Task<TtmlHubIndex?> LoadZennmnIndexAsync(CancellationToken callerToken)
    {
        var now = _timeProvider.GetUtcNow();
        Task<TtmlHubIndex?> task;

        lock (_zennmnGate)
        {
            if (_zennmnMemory is { } cached && now - cached.LoadedAt < IndexMaxAge)
            {
                return Task.FromResult<TtmlHubIndex?>(cached.Index);
            }

            task = _zennmnInFlight ??= RunDecoupledZennmnIndexLoadAsync();
        }

        return task.WaitAsync(callerToken);
    }

    private async Task<TtmlHubIndex?> RunDecoupledZennmnIndexLoadAsync()
    {
        try
        {
            return await FetchOrLoadZennmnIndexAsync().ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
        finally
        {
            lock (_zennmnGate)
            {
                _zennmnInFlight = null;
            }
        }
    }

    private async Task<TtmlHubIndex?> FetchOrLoadZennmnIndexAsync()
    {
        var freshDisk = await ReadDiskIndexCacheAsync(ZennmnCacheFileName, allowExpired: false).ConfigureAwait(false);
        if (freshDisk is not null)
        {
            var parsed = ParseHubIndex(freshDisk);
            if (parsed.Entries.Count > 0)
            {
                SetZennmnMemory(parsed);
                return parsed;
            }
        }

        async Task<TtmlHubIndex?> FallbackStaleAsync()
        {
            var stale = await ReadDiskIndexCacheAsync(ZennmnCacheFileName, allowExpired: true).ConfigureAwait(false);
            if (stale is null) return null;
            var parsed = ParseHubIndex(stale);
            if (parsed.Entries.Count == 0) return null;
            SetZennmnMemory(parsed);
            return parsed;
        }

        // Race all 3 Zennmn mirrors in parallel; first valid non-empty index wins and cancels remaining mirrors.
        var raceCts = new CancellationTokenSource();
        var ownershipTransferred = false;
        (string Body, TtmlHubIndex Index)? winner = null;
        try
        {
            var tasks = new List<Task<(string Body, TtmlHubIndex Index)?>>(ZennmnMirrors.Length);
            foreach (var (host, baseUrl) in ZennmnMirrors)
            {
                if (_cooldown.IsDegraded(host))
                {
                    continue;
                }

                var mirrorUrl = $"{baseUrl}/index.json";
                tasks.Add(FetchZennmnMirrorIndexAsync(mirrorUrl, raceCts.Token));
            }

            if (tasks.Count == 0)
            {
                return await FallbackStaleAsync().ConfigureAwait(false);
            }

            while (tasks.Count > 0)
            {
                var completed = await Task.WhenAny(tasks).ConfigureAwait(false);
                tasks.Remove(completed);
                var candidate = await completed.ConfigureAwait(false);
                if (candidate is not null)
                {
                    winner = candidate;
                    await raceCts.CancelAsync().ConfigureAwait(false);
                    if (tasks.Count > 0)
                    {
                        ownershipTransferred = true;
                        _ = ObserveAndDisposeAsync(tasks.ToArray(), raceCts);
                    }

                    break;
                }
            }
        }
        finally
        {
            if (!ownershipTransferred)
            {
                raceCts.Dispose();
            }
        }

        if (winner is { } hit)
        {
            await WriteDiskIndexCacheAsync(ZennmnCacheFileName, hit.Body).ConfigureAwait(false);
            SetZennmnMemory(hit.Index);
            return hit.Index;
        }

        return await FallbackStaleAsync().ConfigureAwait(false);
    }

    private async Task<(string Body, TtmlHubIndex Index)?> FetchZennmnMirrorIndexAsync(
        string url,
        CancellationToken cancellationToken)
    {
        try
        {
            var reply = await FetchAllowedTextAsync(
                url,
                MaxIndexBytes,
                IndexReadTimeout,
                IndexWallTimeout,
                cancellationToken).ConfigureAwait(false);

            if (reply.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(reply.Body))
            {
                return null;
            }

            var parsed = ParseHubIndex(reply.Body);
            return parsed.Entries.Count > 0 ? (reply.Body, parsed) : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private void SetZennmnMemory(TtmlHubIndex index)
    {
        lock (_zennmnGate)
        {
            _zennmnMemory = (_timeProvider.GetUtcNow(), index);
        }
    }

    private readonly record struct HttpTextReply(HttpStatusCode StatusCode, string Body, bool TransportFailed);

    private async Task<HttpTextReply> FetchAllowedTextAsync(
        string url,
        int maxBytes,
        TimeSpan readTimeout,
        TimeSpan wallTimeout,
        CancellationToken callerToken)
    {
        var currentUrl = url;
        var hops = 0;

        while (true)
        {
            callerToken.ThrowIfCancellationRequested();
            if (!TryValidateAllowedUri(currentUrl, out var uri))
            {
                return new HttpTextReply(HttpStatusCode.Forbidden, string.Empty, TransportFailed: false);
            }

            var host = uri.Host.ToLowerInvariant();
            if (!_cooldown.TryAcquireRequest(host, out var isProbe))
            {
                return new HttpTextReply(HttpStatusCode.ServiceUnavailable, string.Empty, TransportFailed: true);
            }

            var probeHandled = false;
            try
            {
                using var wallCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
                wallCts.CancelAfter(wallTimeout);

                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd($"PrismWave/{ApplicationVersion.Current} (+https://github.com/shanbei2033/PrismWave)");
                request.Headers.Accept.ParseAdd("application/json, application/xml, text/xml, text/plain;q=0.9");

                using var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    wallCts.Token).ConfigureAwait(false);

                // Defense-in-depth check if the supplied HttpClient followed a redirect internally.
                if (response.RequestMessage?.RequestUri is { } finalUri && !IsAllowedHttpsUri(finalUri))
                {
                    _cooldown.ReleaseProbe(host);
                    probeHandled = true;
                    return new HttpTextReply(HttpStatusCode.Forbidden, string.Empty, TransportFailed: false);
                }

                var code = (int)response.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308)
                {
                    _cooldown.ReleaseProbe(host);
                    probeHandled = true;
                    var location = response.Headers.Location;
                    if (location is null || hops >= MaxRedirects)
                    {
                        return new HttpTextReply(response.StatusCode, string.Empty, TransportFailed: false);
                    }

                    var nextUri = location.IsAbsoluteUri
                        ? location
                        : (Uri.TryCreate(uri, location, out var resolved) ? resolved : null);
                    if (nextUri is null || !IsAllowedHttpsUri(nextUri))
                    {
                        return new HttpTextReply(HttpStatusCode.Forbidden, string.Empty, TransportFailed: false);
                    }

                    currentUrl = nextUri.AbsoluteUri;
                    hops++;
                    continue;
                }

                var retryAfter = ResolveRetryAfter(response);
                _cooldown.RecordHttpStatus(host, response.StatusCode, retryAfter);
                probeHandled = true;

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    return new HttpTextReply(
                        response.StatusCode,
                        string.Empty,
                        TransportFailed: response.StatusCode == HttpStatusCode.TooManyRequests || code >= 500);
                }

                if (response.Content.Headers.ContentLength is { } contentLength && contentLength > maxBytes)
                {
                    return new HttpTextReply(HttpStatusCode.RequestEntityTooLarge, string.Empty, TransportFailed: false);
                }

                var body = await ReadBoundedStringAsync(response.Content, maxBytes, readTimeout, wallCts.Token).ConfigureAwait(false);
                if (body is null)
                {
                    return new HttpTextReply(HttpStatusCode.RequestEntityTooLarge, string.Empty, TransportFailed: false);
                }

                return new HttpTextReply(HttpStatusCode.OK, body, TransportFailed: false);
            }
            catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
            {
                if (isProbe && !probeHandled)
                {
                    _cooldown.ReleaseProbe(host);
                    probeHandled = true;
                }

                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or TimeoutException)
            {
                _cooldown.RecordTransportFailure(host);
                probeHandled = true;
                return new HttpTextReply(HttpStatusCode.RequestTimeout, string.Empty, TransportFailed: true);
            }
            finally
            {
                if (isProbe && !probeHandled)
                {
                    _cooldown.ReleaseProbe(host);
                }
            }
        }
    }

    private static async Task<string?> ReadBoundedStringAsync(
        HttpContent content,
        int maxBytes,
        TimeSpan readTimeout,
        CancellationToken wallToken)
    {
        await using var stream = await content.ReadAsStreamAsync(wallToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[16_384];

        while (true)
        {
            using var chunkCts = CancellationTokenSource.CreateLinkedTokenSource(wallToken);
            chunkCts.CancelAfter(readTimeout);
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), chunkCts.Token).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            if (output.Length + read > maxBytes)
            {
                return null;
            }

            output.Write(buffer, 0, read);
        }

        return new UTF8Encoding(false, false).GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    private TimeSpan? ResolveRetryAfter(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        if (retry is null) return null;
        if (retry.Delta is { } delta && delta > TimeSpan.Zero) return delta;
        if (retry.Date is { } date)
        {
            var diff = date - _timeProvider.GetUtcNow();
            if (diff > TimeSpan.Zero) return diff;
        }

        return null;
    }

    private async Task<ItunesTrackIdentity?> TryLookupItunesAsync(
        TrackModel track,
        string title,
        CancellationToken cancellationToken)
    {
        try
        {
            var artist = track.Artist.Trim().ToLowerInvariant() is "unknown artist" or "未知艺术家" or "未知歌手"
                ? null
                : track.Artist.Trim();
            return await _itunes.LookupIdentityAsync(
                title,
                string.IsNullOrWhiteSpace(artist) ? null : artist,
                string.IsNullOrWhiteSpace(track.Album) ? null : track.Album,
                track.DurationSeconds > 0 ? track.DurationSeconds : null,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static LyricsDocumentModel? ParseTtmlWithDurationGuard(string xml, TrackModel track, string provider)
    {
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > MaxTtmlBytes)
        {
            return null;
        }

        try
        {
            var doc = AmllTtmlParser.Parse(xml, provider);
            if (doc.IsEmpty)
            {
                return null;
            }

            if (track.DurationSeconds > 0 && doc.Lines[^1].TimeSeconds > track.DurationSeconds + 15.0)
            {
                return null;
            }

            return doc;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private async Task<string?> ReadDiskIndexCacheAsync(string fileName, bool allowExpired)
    {
        try
        {
            var path = Path.Combine(_cacheDirectory, fileName);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxIndexBytes)
            {
                return null;
            }

            if (!allowExpired && _timeProvider.GetUtcNow() - info.LastWriteTimeUtc > IndexMaxAge)
            {
                return null;
            }

            return await File.ReadAllTextAsync(path, Encoding.UTF8).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task WriteDiskIndexCacheAsync(string fileName, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        if (bytes.Length == 0 || bytes.Length > MaxIndexBytes)
        {
            return;
        }

        var target = Path.Combine(_cacheDirectory, fileName);
        var temp = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task SafePrewarmAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static async Task ObserveAndDisposeAsync(Task[] tasks, CancellationTokenSource cts)
    {
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            cts.Dispose();
        }
    }

    private static IReadOnlyList<string> MergeAppleIds(
        IReadOnlyList<string>? directIds,
        IReadOnlyList<string>? lookedUpIds)
    {
        var merged = new List<string>(6);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (directIds is not null)
        {
            foreach (var id in directIds)
            {
                if (ValidNumericId(id) && seen.Add(id))
                {
                    merged.Add(id);
                }
            }
        }

        if (lookedUpIds is not null)
        {
            foreach (var id in lookedUpIds)
            {
                if (ValidNumericId(id) && seen.Add(id))
                {
                    merged.Add(id);
                }
            }
        }

        return merged;
    }

    private static bool TryValidateAllowedUri(string rawUrl, out Uri uri)
    {
        if (Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsed) && IsAllowedHttpsUri(parsed))
        {
            uri = parsed;
            return true;
        }

        uri = null!;
        return false;
    }

    internal static bool IsAllowedHttpsUrl(string rawUrl) =>
        Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsed) && IsAllowedHttpsUri(parsed);

    private static bool IsAllowedHttpsUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo)
        && AllowedHosts.Contains(uri.Host);

    internal static string? EncodeRelativePathSegments(string path)
    {
        var segments = path.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return null;
        }

        var encoded = new string[segments.Length];
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment is "." or ".." || segment.Contains('\\', StringComparison.Ordinal))
            {
                return null;
            }

            encoded[i] = Uri.EscapeDataString(segment);
        }

        return string.Join('/', encoded);
    }

    private static bool IsSafeRelativeOrAllowedPath(string rawPath)
    {
        if (rawPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return IsAllowedHttpsUrl(rawPath);
        }

        return EncodeRelativePathSegments(rawPath) is not null;
    }

    private static bool ValidNumericId(string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length is >= 1 and <= 20
        && value[0] is >= '1' and <= '9'
        && value.All(char.IsAsciiDigit);

    private static bool ValidQqMid(string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length == 14
        && value.All(char.IsAsciiLetterOrDigit)
        && value.Any(char.IsAsciiLetter);

    private static string? ReadJsonString(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var el) || el.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = el.GetString()?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static List<string> ExtractStringArray(JsonElement obj, params string[] fieldNames)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fieldNames)
        {
            if (!obj.TryGetProperty(field, out var el)) continue;
            if (el.ValueKind == JsonValueKind.String)
            {
                var text = el.GetString()?.Trim();
                if (!string.IsNullOrEmpty(text) && seen.Add(text))
                {
                    results.Add(text);
                }
            }
            else if (el.ValueKind == JsonValueKind.Array)
            {
                var count = 0;
                foreach (var item in el.EnumerateArray())
                {
                    if (++count > 16) break;
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var text = item.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(text) && seen.Add(text))
                        {
                            results.Add(text);
                        }
                    }
                }
            }
        }

        return results;
    }

    private static void AddNumericIds(JsonElement element, HashSet<string> target)
    {
        void AddScalar(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var num) && num > 0)
            {
                target.Add(num.ToString());
            }
            else if (value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString()?.Trim();
                if (ValidNumericId(text))
                {
                    target.Add(text!);
                }
            }
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            var count = 0;
            foreach (var item in element.EnumerateArray())
            {
                if (++count > 16) break;
                AddScalar(item);
            }
        }
        else
        {
            AddScalar(element);
        }
    }

    internal static TtmlHubIndex ParseHubIndex(string rawJson)
    {
        var trimmed = rawJson.TrimStart('\uFEFF').Trim();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return new TtmlHubIndex([]);
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var entries = new List<TtmlHubEntry>();

            void ParseObjectEntry(JsonElement obj, string? fallbackPath = null)
            {
                if (obj.ValueKind != JsonValueKind.Object) return;
                if (obj.TryGetProperty("enabled", out var enabledEl) && enabledEl.ValueKind == JsonValueKind.False)
                {
                    return;
                }

                string? path = null;
                foreach (var field in new[] { "path", "file", "ttml", "url", "rawPath", "lyricPath" })
                {
                    path = ReadJsonString(obj, field);
                    if (path is not null) break;
                }

                path ??= fallbackPath;
                if (string.IsNullOrWhiteSpace(path) || !IsSafeRelativeOrAllowedPath(path))
                {
                    return;
                }

                var stem = path[(path.LastIndexOf('/') + 1)..];
                if (stem.EndsWith(".ttml", StringComparison.OrdinalIgnoreCase))
                {
                    stem = stem[..^5];
                }

                var titles = ExtractStringArray(obj, "title", "titles", "name", "musicName", "trackName", "songName");
                if (titles.Count == 0)
                {
                    var dashIndex = stem.IndexOf(" - ", StringComparison.Ordinal);
                    var inferredTitle = dashIndex >= 0 ? stem[(dashIndex + 3)..].Trim() : stem.Trim();
                    if (inferredTitle.Length > 0) titles.Add(inferredTitle);
                }

                var artists = ExtractStringArray(obj, "artist", "artists", "artistName", "singer");
                if (artists.Count == 0)
                {
                    var dashIndex = stem.IndexOf(" - ", StringComparison.Ordinal);
                    if (dashIndex > 0)
                    {
                        var inferredArtist = stem[..dashIndex].Trim();
                        if (inferredArtist.Length > 0) artists.Add(inferredArtist);
                    }
                }

                var albums = ExtractStringArray(obj, "album", "albums", "albumName");

                var appleIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var field in new[] { "appleMusicId", "apple_music_id", "appleId", "amId", "alternateIds", "id" })
                {
                    if (obj.TryGetProperty(field, out var idEl))
                    {
                        AddNumericIds(idEl, appleIds);
                    }
                }

                // LunaBeat nested sourceIds.appleMusicId[] / appleMusicIds[]
                if (obj.TryGetProperty("sourceIds", out var sourceIds) && sourceIds.ValueKind == JsonValueKind.Object)
                {
                    if (sourceIds.TryGetProperty("appleMusicId", out var nestedSingle))
                    {
                        AddNumericIds(nestedSingle, appleIds);
                    }

                    if (sourceIds.TryGetProperty("appleMusicIds", out var nestedPlural))
                    {
                        AddNumericIds(nestedPlural, appleIds);
                    }
                }

                double? durationSeconds = null;
                if (obj.TryGetProperty("duration", out var durEl) && durEl.ValueKind == JsonValueKind.Number && durEl.TryGetDouble(out var dur) && double.IsFinite(dur) && dur > 0)
                {
                    durationSeconds = dur > 3600.0 ? dur / 1000.0 : dur;
                }
                else if (obj.TryGetProperty("durationMs", out var durMsEl) && durMsEl.ValueKind == JsonValueKind.Number && durMsEl.TryGetDouble(out var durMs) && double.IsFinite(durMs) && durMs > 0)
                {
                    durationSeconds = durMs / 1000.0;
                }

                var storedPath = path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? path
                    : path.TrimStart('/');

                entries.Add(new TtmlHubEntry(
                    storedPath,
                    titles,
                    artists,
                    albums,
                    appleIds.ToArray(),
                    durationSeconds));
            }

            void ParseStringEntry(string item)
            {
                if (!item.EndsWith(".ttml", StringComparison.OrdinalIgnoreCase) || !IsSafeRelativeOrAllowedPath(item))
                {
                    return;
                }

                var stem = item[(item.LastIndexOf('/') + 1)..^5];
                var dashIndex = stem.IndexOf(" - ", StringComparison.Ordinal);
                var artists = dashIndex > 0 ? new[] { stem[..dashIndex].Trim() } : Array.Empty<string>();
                var titles = dashIndex >= 0 ? new[] { stem[(dashIndex + 3)..].Trim() } : new[] { stem.Trim() };
                var appleIds = ValidNumericId(stem) ? new[] { stem } : Array.Empty<string>();
                var storedPath = item.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? item
                    : item.TrimStart('/');
                entries.Add(new TtmlHubEntry(storedPath, titles, artists, Array.Empty<string>(), appleIds, null));
            }

            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object) ParseObjectEntry(item);
                    else if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s) ParseStringEntry(s);
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                JsonElement? arrayField = null;
                foreach (var name in new[] { "entries", "songs", "items", "tracks", "lyrics", "files", "data" })
                {
                    if (root.TryGetProperty(name, out var candidate) && candidate.ValueKind == JsonValueKind.Array)
                    {
                        arrayField = candidate;
                        break;
                    }
                }

                if (arrayField is { } arr)
                {
                    foreach (var item in arr.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object) ParseObjectEntry(item);
                        else if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s) ParseStringEntry(s);
                    }
                }
                else
                {
                    foreach (var prop in root.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.Object)
                        {
                            var fallbackPath = prop.Name.EndsWith(".ttml", StringComparison.OrdinalIgnoreCase) ? prop.Name : null;
                            ParseObjectEntry(prop.Value, fallbackPath);
                        }
                        else if (prop.Value.ValueKind == JsonValueKind.String
                            && prop.Value.GetString() is { } val
                            && val.EndsWith(".ttml", StringComparison.OrdinalIgnoreCase)
                            && IsSafeRelativeOrAllowedPath(val))
                        {
                            var stem = val[(val.LastIndexOf('/') + 1)..^5];
                            var dashIndex = stem.IndexOf(" - ", StringComparison.Ordinal);
                            var titles = dashIndex >= 0 ? new[] { stem[(dashIndex + 3)..].Trim() } : new[] { stem.Trim() };
                            var artists = dashIndex > 0 ? new[] { stem[..dashIndex].Trim() } : Array.Empty<string>();
                            var appleIds = ValidNumericId(prop.Name) ? new[] { prop.Name } : Array.Empty<string>();
                            var storedPath = val.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                                ? val
                                : val.TrimStart('/');
                            entries.Add(new TtmlHubEntry(storedPath, titles, artists, Array.Empty<string>(), appleIds, null));
                        }
                    }
                }
            }

            return new TtmlHubIndex(entries);
        }
        catch (JsonException)
        {
            return new TtmlHubIndex([]);
        }
    }

    internal sealed record TtmlHubEntry(
        string Path,
        IReadOnlyList<string> Titles,
        IReadOnlyList<string> Artists,
        IReadOnlyList<string> Albums,
        IReadOnlyList<string> AppleMusicIds,
        double? DurationSeconds)
    {
        public string PrimaryTitle => Titles.Count > 0 ? Titles[0] : string.Empty;
        public string JoinedArtists => Artists.Count > 0 ? string.Join(", ", Artists) : string.Empty;
    }

    internal sealed class TtmlHubIndex
    {
        private readonly Dictionary<string, TtmlHubEntry> _byAppleId;
        private readonly Dictionary<string, List<int>> _byNormTitle;

        public IReadOnlyList<TtmlHubEntry> Entries { get; }

        public TtmlHubIndex(IReadOnlyList<TtmlHubEntry> entries)
        {
            Entries = entries;
            _byAppleId = new Dictionary<string, TtmlHubEntry>(entries.Count, StringComparer.Ordinal);
            _byNormTitle = new Dictionary<string, List<int>>(entries.Count, StringComparer.Ordinal);

            for (var idx = 0; idx < entries.Count; idx++)
            {
                var entry = entries[idx];
                foreach (var aid in entry.AppleMusicIds)
                {
                    if (!string.IsNullOrEmpty(aid))
                    {
                        _byAppleId.TryAdd(aid, entry);
                    }
                }

                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var rawTitle in entry.Titles)
                {
                    var n1 = LyricsTextMatcher.NormalizeFull(rawTitle);
                    if (n1.Length > 0 && seenKeys.Add(n1))
                    {
                        AddBucket(n1, idx);
                    }

                    var n2 = LyricsTextMatcher.NormalizeKey(rawTitle);
                    if (n2.Length > 0 && seenKeys.Add(n2))
                    {
                        AddBucket(n2, idx);
                    }
                }
            }
        }

        private void AddBucket(string key, int idx)
        {
            if (!_byNormTitle.TryGetValue(key, out var list))
            {
                list = new List<int>(2);
                _byNormTitle[key] = list;
            }

            list.Add(idx);
        }

        public TtmlHubEntry? FindMatch(
            TrackModel track,
            string cleanTitle,
            IReadOnlyList<string> appleMusicIds,
            ItunesTrackIdentity? identity)
        {
            foreach (var aid in appleMusicIds)
            {
                if (!string.IsNullOrEmpty(aid) && _byAppleId.TryGetValue(aid, out var directHit))
                {
                    return directHit;
                }
            }

            var artist = track.Artist.Trim().ToLowerInvariant() is "unknown artist" or "未知艺术家" or "未知歌手"
                ? string.Empty
                : track.Artist.Trim();
            var album = track.Album.Trim();
            var duration = track.DurationSeconds > 0 ? track.DurationSeconds : (identity?.DurationSeconds ?? 0);

            var queryVariants = new List<(string Title, string Artist, string Album, double Duration)>(2)
            {
                (cleanTitle, artist, album, duration)
            };

            if (identity is not null && !string.IsNullOrWhiteSpace(identity.LocalizedTitle))
            {
                var locTitle = identity.LocalizedTitle.Trim();
                var locArtist = !string.IsNullOrWhiteSpace(identity.LocalizedArtist)
                    ? identity.LocalizedArtist.Trim()
                    : artist;
                var locAlbum = !string.IsNullOrWhiteSpace(identity.LocalizedAlbum)
                    ? identity.LocalizedAlbum.Trim()
                    : album;
                if (LyricsTextMatcher.NormalizeFull(locTitle) != LyricsTextMatcher.NormalizeFull(cleanTitle)
                    || LyricsTextMatcher.NormalizeFull(locArtist) != LyricsTextMatcher.NormalizeFull(artist))
                {
                    queryVariants.Add((locTitle, locArtist, locAlbum, duration));
                }
            }

            var candidateIndices = new HashSet<int>();
            foreach (var variant in queryVariants)
            {
                var n1 = LyricsTextMatcher.NormalizeFull(variant.Title);
                if (n1.Length > 0 && _byNormTitle.TryGetValue(n1, out var bucket1))
                {
                    candidateIndices.UnionWith(bucket1);
                }

                var n2 = LyricsTextMatcher.NormalizeKey(variant.Title);
                if (n2.Length > 0 && n2 != n1 && _byNormTitle.TryGetValue(n2, out var bucket2))
                {
                    candidateIndices.UnionWith(bucket2);
                }
            }

            if (candidateIndices.Count == 0)
            {
                return null;
            }

            var trackWantsNoise = LyricsTextMatcher.IsCoverOrTributeNoise(cleanTitle, album);
            TtmlHubEntry? bestEntry = null;
            var bestScore = 0.0;

            foreach (var idx in candidateIndices)
            {
                var entry = Entries[idx];
                if (!trackWantsNoise && LyricsTextMatcher.IsCoverOrTributeNoise(
                    entry.PrimaryTitle,
                    string.Join(' ', entry.Albums),
                    entry.JoinedArtists))
                {
                    continue;
                }

                foreach (var variant in queryVariants)
                {
                    var score = ScoreCatalogEntry(
                        variant.Title,
                        variant.Artist,
                        variant.Album,
                        variant.Duration,
                        entry);
                    if (score >= 92.0 && score > bestScore)
                    {
                        bestScore = score;
                        bestEntry = entry;
                    }
                }
            }

            return bestEntry;
        }

        private static double ScoreCatalogEntry(
            string queryTitle,
            string queryArtist,
            string queryAlbum,
            double queryDurationSec,
            TtmlHubEntry entry)
        {
            if (entry.Titles.Count == 0)
            {
                return 0.0;
            }

            var queryVersionTags = LyricsTextMatcher.ExtractVersionTags(queryTitle);
            if (!entry.Titles.Any(t => LyricsTextMatcher.ExtractVersionTags(t).SetEquals(queryVersionTags)))
            {
                return 0.0;
            }

            var candMeta = $"{entry.PrimaryTitle} {string.Join(' ', entry.Albums)}";
            if (LyricsTextMatcher.HasMismatchedEditionTag(queryTitle, queryAlbum, candMeta))
            {
                return 0.0;
            }

            var qCore = LyricsTextMatcher.CoreTitle(queryTitle);
            if (string.IsNullOrWhiteSpace(qCore)) qCore = queryTitle;

            var bestTitleSim = 0.0;
            foreach (var et in entry.Titles)
            {
                if (!LyricsTextMatcher.ExtractVersionTags(et).SetEquals(queryVersionTags)) continue;
                var eCore = LyricsTextMatcher.CoreTitle(et);
                if (string.IsNullOrWhiteSpace(eCore)) eCore = et;
                var sim = Math.Max(
                    LyricsTextMatcher.TextSimilarity(queryTitle, et),
                    LyricsTextMatcher.TextSimilarity(qCore, eCore));
                if (sim > bestTitleSim) bestTitleSim = sim;
            }

            if (bestTitleSim < 0.85)
            {
                return 0.0;
            }

            var artistJoined = entry.JoinedArtists;
            double artistScore;
            if (string.IsNullOrWhiteSpace(queryArtist))
            {
                artistScore = string.IsNullOrWhiteSpace(artistJoined) ? 20.0 : 14.0;
            }
            else if (string.IsNullOrWhiteSpace(artistJoined))
            {
                artistScore = 12.0;
            }
            else
            {
                if (!LyricsTextMatcher.AreArtistsCompatible(queryArtist, artistJoined))
                {
                    return 0.0;
                }

                var directSim = LyricsTextMatcher.TextSimilarity(queryArtist, artistJoined);
                foreach (var ea in entry.Artists)
                {
                    directSim = Math.Max(directSim, LyricsTextMatcher.TextSimilarity(queryArtist, ea));
                }

                artistScore = 20.0 + directSim * 15.0;
            }

            var albumScore = 0.0;
            if (!string.IsNullOrWhiteSpace(queryAlbum) && entry.Albums.Count > 0)
            {
                var albSim = 0.0;
                foreach (var ea in entry.Albums)
                {
                    albSim = Math.Max(albSim, LyricsTextMatcher.TextSimilarity(queryAlbum, ea));
                }

                albumScore = albSim >= 0.75 ? 12.0 : albSim * 6.0;
            }

            var durationScore = 0.0;
            if (queryDurationSec > 0 && entry.DurationSeconds is { } entryDur && entryDur > 0)
            {
                var delta = Math.Abs(queryDurationSec - entryDur);
                if (delta > 15.0)
                {
                    return 0.0;
                }

                durationScore = delta switch
                {
                    <= 3.0 => 14.0,
                    <= 8.0 => 8.0,
                    <= 15.0 => 3.0,
                    _ => -30.0
                };
            }

            return bestTitleSim * 70.0 + artistScore + albumScore + durationScore;
        }
    }
}
