using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class CoverService : ICoverService
{
    private const int MaxSearchTerms = 4;
    private const int MaxSearchResults = 18;
    private const int MaxImageBytes = 10 * 1024 * 1024;
    private static readonly TimeSpan SearchCacheLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan ChinaFastRaceBudget = TimeSpan.FromMilliseconds(2600);
    private static readonly TimeSpan ChinaFastSearchTimeout = TimeSpan.FromMilliseconds(2600);
    private static readonly Uri NetEaseReferer = new("https://music.163.com/");
    private static readonly Uri QqReferer = new("https://y.qq.com/");
    private static readonly Regex ArtistSeparatorPattern = new(
        @"(?:\s*[,/、;×]\s*|\s+(?:&|x|feat\.?|ft\.?|featuring|with)\s+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FeaturingParentheticalPattern = new(
        @"[\(\[（【]\s*(?:feat\.?|ft\.?|featuring|with|narr\.?|narrated\s+by)\b[^\)\]）】]*[\)\]）】]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TrailingFeaturingSuffixPattern = new(
        @"\s+(?:feat\.?|ft\.?|featuring|narr\.?)\s+.+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ParentheticalContentPattern = new(
        @"[\(\[（【]([^\)\]）】]+)[\)\]）】]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex AlbumReleaseSuffixPattern = new(
        @"(?:\s*[-–—]\s*(?:single|ep)\s*|\s*[\(\[（【]\s*(?:single|ep)\s*[\)\]）】]\s*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DisallowedAutoEditionPattern = new(
        @"(?:\b(?:remix|edit|version|mix|live|vip|karaoke|instrumental|rework|sped\s*up|slowed|reverb|piano|cover|dj)\b|钢琴版|钢琴|翻唱|伴奏|现场|纯音乐)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DisallowedAlbumFallbackEditionPattern = new(
        @"(?:\b(?:remix|live|vip|karaoke|instrumental|rework|sped\s*up|slowed|reverb|piano|cover|dj)\b|钢琴版|钢琴|翻唱|伴奏|现场|纯音乐)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> GenericAlbumNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "single",
        "ep",
        "album",
        "unknown",
        "unknown album",
        "various artists",
        "greatest hits",
        "best of",
        "top hits",
        "hits",
        "ost",
        "soundtrack",
        "demo",
        "live",
        "compilation",
        "精选",
        "精选集",
        "精選",
        "精選集",
        "单曲",
        "單曲",
        "未知专辑",
        "未知專輯",
        "群星"
    };
    private static readonly Regex QqAlbumMidPattern = new(
        @"^[A-Za-z0-9_-]{4,64}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NetEaseParamQueryPattern = new(
        @"^\?param=\d{1,5}y\d{1,5}(?:&quality=\d{1,3})?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] NetEasePlaceholderMarkers =
    [
        "/109951163598290987.",
        "/5639395138885805.",
        "/18686200114669622."
    ];
    private static readonly Regex AppleArtworkSizePattern = new(
        @"\d{2,4}x\d{2,4}bb",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BracketDecorationPattern = new(
        @"\[[^\]]*\]|\([^)]*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SearchDecorationPattern = new(
        @"\b(feat|ft|with)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RankingDecorationPattern = new(
        @"feat\.?|ft\.?|ver\.?|version|live|remix",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NonAlphaNumericPattern = new(
        @"[^\p{L}\p{Nd}]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VariantPattern = new(
        @"\b(remix|edit|version|mix|live|vip|karaoke|instrumental|rework|sped\s*up|slowed|reverb)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly ISettingsService _settingsService;
    private readonly HttpClient _httpClient;
    private readonly ItunesCatalogService? _itunesCatalog;
    private ItunesCatalogService? _fallbackItunesCatalog;
    private readonly string _cacheRoot;
    private readonly string _imageCacheDirectory;
    private readonly string _searchCacheDirectory;
    private readonly SemaphoreSlim _musicBrainzGate = new(1, 1);
    private DateTimeOffset _lastMusicBrainzRequest = DateTimeOffset.MinValue;

    public CoverService(
        ISettingsService settingsService,
        HttpClient? httpClient = null,
        string? cacheRoot = null,
        ItunesCatalogService? itunesCatalog = null)
    {
        _settingsService = settingsService;
        _httpClient = httpClient ?? new HttpClient();
        _itunesCatalog = itunesCatalog;
        _cacheRoot = cacheRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PrismWave",
            "WinUI",
            "cover_cache");
        _imageCacheDirectory = Path.Combine(_cacheRoot, "images");
        _searchCacheDirectory = Path.Combine(_cacheRoot, "search_cache");
        Directory.CreateDirectory(_cacheRoot);
    }

    public event EventHandler<CoverChangedEventArgs>? CoverChanged;

    public static bool IsOverseasSlowCoverUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmed = url.Trim();
        var candidate = trimmed.StartsWith("//", StringComparison.Ordinal)
            ? $"https:{trimmed}"
            : trimmed;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            || (uri.Scheme is not ("http" or "https")))
        {
            return false;
        }

        var host = uri.Host;
        return host.Equals("api.deezer.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("dzcdn.net", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".dzcdn.net", StringComparison.OrdinalIgnoreCase)
            || host.Equals("coverartarchive.org", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".coverartarchive.org", StringComparison.OrdinalIgnoreCase);
    }

    public string? ResolveCoverPath(TrackModel track)
    {
        return ResolveCustomCoverPath(track) ?? track.CoverPath;
    }

    private string? ResolveCustomCoverPath(TrackModel track)
    {
        if (_settingsService.Current.CustomCoverPaths is not { } customCovers)
        {
            return null;
        }

        var identityKey = TrackCoverIdentity.CreateKey(track.Title, track.Artist);
        var legacyKey = TrackKey(track);
        foreach (var key in new[] { identityKey, legacyKey }.Where(value => value.Length > 0))
        {
            if (customCovers.TryGetValue(key, out var customCover)
                && !string.IsNullOrWhiteSpace(customCover)
                && File.Exists(customCover))
            {
                return customCover;
            }
        }

        return null;
    }

    public async Task<string?> TryResolveAutomaticCoverUrlAsync(
        TrackModel track,
        CancellationToken cancellationToken = default)
    {
        if (track is null
            || string.IsNullOrWhiteSpace(track.Title)
            || !string.IsNullOrWhiteSpace(ResolveCoverPath(track))
            || !_settingsService.Current.OnlineModeEnabled)
        {
            return null;
        }

        var lookupTrack = CreateCleanLookupTrack(track);
        var resolved = await RaceChinaFastCoverAsync(lookupTrack, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(resolved))
        {
            StartupLog.Write($"cover.auto.resolved: track={track.Id}, cover=True, artist=False, album=False");
        }

        return resolved;
    }

    public async Task<string?> TryRescueCoverUrlAsync(
        TrackModel track,
        CancellationToken cancellationToken = default)
    {
        if (track is null
            || string.IsNullOrWhiteSpace(track.Title)
            || !_settingsService.Current.OnlineModeEnabled)
        {
            return null;
        }

        // Preserve any user-chosen local custom cover even when rescuing a broken remote CoverPath.
        if (ResolveCustomCoverPath(track) is { } customCover)
        {
            return customCover;
        }

        var lookupTrack = CreateCleanLookupTrack(track);
        var rescued = await RaceChinaFastCoverAsync(lookupTrack, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(rescued))
        {
            StartupLog.Write($"cover.rescue.resolved: track={track.Id}");
        }

        return rescued;
    }

    public async Task<AutomaticTrackMetadata?> TryResolveAutomaticMetadataAsync(
        TrackModel track,
        CancellationToken cancellationToken = default)
    {
        if (track is null
            || string.IsNullOrWhiteSpace(track.Title)
            || !_settingsService.Current.OnlineModeEnabled)
        {
            return null;
        }

        var existingCover = ResolveCoverPath(track);
        var needsCover = string.IsNullOrWhiteSpace(existingCover);
        var cleanArtist = ItunesCatalogService.CleanMetadata(track.Artist);
        var cleanAlbum = ItunesCatalogService.CleanMetadata(track.Album);
        var needsArtist = string.IsNullOrWhiteSpace(cleanArtist);
        var needsAlbum = string.IsNullOrWhiteSpace(cleanAlbum);
        if (!needsCover && !needsArtist && !needsAlbum)
        {
            return null;
        }

        var lookupTrack = track with
        {
            Artist = cleanArtist,
            Album = cleanAlbum
        };

        // When only cover artwork is needed, run the fast 3-way parallel race directly (<= 2.6s).
        if (!needsArtist && !needsAlbum)
        {
            var fastCover = await RaceChinaFastCoverAsync(lookupTrack, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(fastCover))
            {
                return null;
            }

            StartupLog.Write($"cover.auto.resolved: track={track.Id}, cover=True, artist=False, album=False");
            return new AutomaticTrackMetadata(fastCover, null, null);
        }

        // Preserve ItunesCatalogService artist/album backfill when metadata is missing, while
        // racing NetEase and QQ in parallel for fast cover backfill if cover is also missing.
        var queryTitle = CleanCoverQueryTitle(lookupTrack.Title);
        var queryArtist = NormalizeQueryQuotes(lookupTrack.Artist).Trim();
        var queryAlbum = NormalizeQueryQuotes(cleanAlbum).Trim();
        CancellationTokenSource? fallbackCoverCts = null;
        Task<string?>? fallbackCoverTask = null;
        var handedOffFallbackCts = false;
        try
        {
            if (needsCover)
            {
                fallbackCoverCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                fallbackCoverCts.CancelAfter(ChinaFastRaceBudget);
                var query = ComposeQuery(queryTitle, queryArtist);
                fallbackCoverTask = RaceTasksForFirstValidCoverAsync(
                    [
                        TryLookupNetEaseCoverAsync(lookupTrack, query, fallbackCoverCts.Token),
                        TryLookupQqCoverAsync(lookupTrack, query, fallbackCoverCts.Token)
                    ],
                    fallbackCoverCts,
                    cancellationToken,
                    out handedOffFallbackCts);
            }

            ItunesTrackIdentity? identity = null;
            try
            {
                var catalog = GetItunesCatalog();
                identity = await catalog.LookupIdentityAsync(
                    queryTitle,
                    queryArtist,
                    queryAlbum,
                    lookupTrack.DurationSeconds > 0 ? lookupTrack.DurationSeconds : null,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
            {
                StartupLog.Write($"cover.auto.failed: {OnlineProviderLogSanitizer.Describe(exception)}");
            }

            var hdUrl = needsCover && !string.IsNullOrWhiteSpace(identity?.HdCoverUrl)
                ? ArtworkUrlNormalizer.UpgradeToHd(identity.HdCoverUrl)
                : null;
            if (needsCover && string.IsNullOrWhiteSpace(hdUrl) && fallbackCoverTask is not null)
            {
                hdUrl = await fallbackCoverTask.ConfigureAwait(false);
            }
            else if (fallbackCoverCts is not null)
            {
                try { fallbackCoverCts.Cancel(); } catch (ObjectDisposedException) { }
                if (fallbackCoverTask is not null)
                {
                    _ = fallbackCoverTask.ContinueWith(
                        static t => _ = t.Exception,
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }

            var resolvedArtist = needsArtist
                ? ItunesCatalogService.CleanMetadata(identity?.LocalizedArtist ?? identity?.Artist)
                : string.Empty;
            var resolvedAlbum = needsAlbum
                ? ItunesCatalogService.CleanMetadata(identity?.LocalizedAlbum ?? identity?.Album)
                : string.Empty;
            var metadata = new AutomaticTrackMetadata(
                hdUrl,
                resolvedArtist.Length > 0 ? resolvedArtist : null,
                resolvedAlbum.Length > 0 ? resolvedAlbum : null);
            if (!metadata.HasAny)
            {
                return null;
            }

            StartupLog.Write(
                $"cover.auto.resolved: track={track.Id}, cover={hdUrl is not null}, artist={metadata.Artist is not null}, album={metadata.Album is not null}");
            return metadata;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            StartupLog.Write($"cover.auto.failed: {OnlineProviderLogSanitizer.Describe(exception)}");
            return null;
        }
        finally
        {
            if (fallbackCoverCts is not null && !handedOffFallbackCts)
            {
                fallbackCoverCts.Dispose();
            }
        }
    }

    public async Task<IReadOnlyList<CoverSearchResultModel>> SearchOnlineCoversAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken = default)
    {
        var lookupTrack = CreateCleanLookupTrack(track);
        var normalizedQuery = string.IsNullOrWhiteSpace(query) ? lookupTrack.Title.Trim() : query.Trim();
        var cached = await LoadSearchCacheAsync(lookupTrack, normalizedQuery, cancellationToken);
        if (cached.Count > 0)
        {
            StartupLog.Write($"cover.search.cache-hit: track={track.Id}, count={cached.Count}");
            return cached;
        }

        if (!_settingsService.Current.OnlineModeEnabled)
        {
            return Array.Empty<CoverSearchResultModel>();
        }

        var appleResults = await SearchAppleAsync(lookupTrack, normalizedQuery, cancellationToken);
        IReadOnlyList<CoverSearchResultModel> netEaseResults = Array.Empty<CoverSearchResultModel>();
        IReadOnlyList<CoverSearchResultModel> qqResults = Array.Empty<CoverSearchResultModel>();
        if (!HasEnoughCoverage(appleResults))
        {
            var netEaseTask = SearchNetEaseAsync(lookupTrack, normalizedQuery, cancellationToken);
            var qqTask = SearchQqAsync(lookupTrack, normalizedQuery, cancellationToken);
            await Task.WhenAll(netEaseTask, qqTask);
            netEaseResults = netEaseTask.Result;
            qqResults = qqTask.Result;
        }

        var chinaFastResults = appleResults
            .Concat(netEaseResults)
            .Concat(qqResults)
            .ToList();

        // Only fall back to slower overseas sources when all China-fast sources return zero results.
        IReadOnlyList<CoverSearchResultModel> deezerResults = Array.Empty<CoverSearchResultModel>();
        IReadOnlyList<CoverSearchResultModel> fallbackResults = Array.Empty<CoverSearchResultModel>();
        if (chinaFastResults.Count == 0)
        {
            deezerResults = await SearchDeezerAsync(lookupTrack, normalizedQuery, cancellationToken);
            fallbackResults = HasEnoughCoverage(deezerResults)
                ? Array.Empty<CoverSearchResultModel>()
                : await SearchMusicBrainzAsync(lookupTrack, normalizedQuery, cancellationToken);
        }

        var merged = MergeAndRank(
            lookupTrack,
            normalizedQuery,
            chinaFastResults.Concat(deezerResults).Concat(fallbackResults));
        if (merged.Count > 0)
        {
            await SaveSearchCacheAsync(lookupTrack, normalizedQuery, merged, cancellationToken);
        }

        StartupLog.Write(
            $"cover.search.complete: track={track.Id}, apple={appleResults.Count}, netease={netEaseResults.Count}, qq={qqResults.Count}, deezer={deezerResults.Count}, musicbrainz={fallbackResults.Count}, total={merged.Count}");
        return merged;
    }

    public async Task<string> ApplyOnlineCoverAsync(
        TrackModel track,
        CoverSearchResultModel result,
        CancellationToken cancellationToken = default)
    {
        var urls = new[] { result.FullImageUrl, result.ThumbnailUrl }
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Select(url => ArtworkUrlNormalizer.UpgradeToHd(url!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (urls.Count == 0)
        {
            throw new InvalidDataException("The selected cover has no downloadable image URL.");
        }

        DownloadedImage? downloaded = null;
        foreach (var url in urls)
        {
            downloaded = await DownloadImageAsync(url, cancellationToken);
            if (downloaded is not null)
            {
                break;
            }
        }

        if (downloaded is null)
        {
            throw new InvalidDataException("The selected cover did not return a supported image.");
        }

        Directory.CreateDirectory(_imageCacheDirectory);
        var key = TrackCoverIdentity.CreateKey(track.Title, track.Artist);
        if (key.Length == 0)
        {
            key = TrackKey(track);
        }
        var contentHash = Convert.ToHexString(
            SHA256.HashData(downloaded.Bytes)).ToLowerInvariant();
        var destination = Path.Combine(
            _imageCacheDirectory,
            $"{StableHash(key.ToLowerInvariant() + ":" + contentHash)}{downloaded.Extension}");
        await WriteAtomicAsync(destination, downloaded.Bytes, cancellationToken);

        var customCovers = new Dictionary<string, string>(
            _settingsService.Current.CustomCoverPaths
                ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase)
        {
            [key] = destination
        };
        await _settingsService.SaveAsync(_settingsService.Current with { CustomCoverPaths = customCovers });
        StartupLog.Write(
            $"cover.apply: track={track.Id}, source={result.Source}, bytes={downloaded.Bytes.Length}, path={destination}");
        CoverChanged?.Invoke(this, new CoverChangedEventArgs(
            track.Id,
            track.Path,
            destination,
            track.Title,
            track.Artist));
        return destination;
    }

    private async Task<IReadOnlyList<CoverSearchResultModel>> SearchAppleAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken)
    {
        if (!_settingsService.Current.OnlineModeEnabled)
        {
            return Array.Empty<CoverSearchResultModel>();
        }

        var results = new List<CoverSearchResultModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (_itunesCatalog is not null)
        {
            var identity = await _itunesCatalog.LookupIdentityAsync(
                query,
                track.Artist,
                track.Album,
                track.DurationSeconds > 0 ? track.DurationSeconds : null,
                cancellationToken);
            if (identity is not null && !string.IsNullOrWhiteSpace(identity.HdCoverUrl))
            {
                var hdUrl = ArtworkUrlNormalizer.UpgradeToHd(identity.HdCoverUrl);
                var title = identity.LocalizedTitle ?? identity.Title ?? track.Title;
                var artist = identity.LocalizedArtist ?? identity.Artist ?? track.Artist;
                var album = identity.LocalizedAlbum ?? identity.Album ?? track.Album;
                var dedupeKey = $"{title}|{artist}|{hdUrl}";
                if (seen.Add(dedupeKey))
                {
                    var id = identity.AppleMusicIds.FirstOrDefault() ?? hdUrl;
                    results.Add(new CoverSearchResultModel(
                        $"apple:{id}",
                        title,
                        artist,
                        album,
                        UpgradeAppleArtworkUrl(hdUrl, 300),
                        hdUrl,
                        "apple"));
                }
            }
        }

        var isCjk = ChineseScriptNormalizer.ContainsCjk(query)
            || ChineseScriptNormalizer.ContainsCjk(track.Title)
            || ChineseScriptNormalizer.ContainsCjk(track.Artist);
        // Avoid degraded country=cn alone: race HK+TW for CJK or US+HK for Latin queries.
        (string Country, string Lang)[] storefronts = isCjk
            ? [("hk", "zh_cn"), ("tw", "zh_cn")]
            : [("us", "en_us"), ("hk", "zh_cn")];

        foreach (var term in BuildSearchTerms(track, query).Take(MaxSearchTerms))
        {
            var encodedTerm = Uri.EscapeDataString(term);
            var documents = await Task.WhenAll(storefronts.Select(sf =>
                RequestJsonAsync(
                    new Uri($"https://itunes.apple.com/search?term={encodedTerm}&media=music&entity=song&limit=14&country={sf.Country}&lang={sf.Lang}"),
                    cancellationToken,
                    timeoutOverride: ChinaFastSearchTimeout)));

            var anyDocument = false;
            foreach (var document in documents)
            {
                using (document)
                {
                    if (document is null)
                    {
                        continue;
                    }

                    anyDocument = true;
                    if (!document.RootElement.TryGetProperty("results", out var items)
                        || items.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var item in items.EnumerateArray())
                    {
                        var artwork = ReadString(item, "artworkUrl100");
                        var title = ReadString(item, "trackName");
                        var artist = ReadString(item, "artistName");
                        if (string.IsNullOrWhiteSpace(artwork)
                            || string.IsNullOrWhiteSpace(title)
                            || string.IsNullOrWhiteSpace(artist))
                        {
                            continue;
                        }

                        var fullUrl = ArtworkUrlNormalizer.UpgradeToHd(artwork);
                        var dedupeKey = $"{title}|{artist}|{fullUrl}";
                        if (!seen.Add(dedupeKey))
                        {
                            continue;
                        }

                        var id = ReadString(item, "trackId")
                            ?? ReadString(item, "collectionId")
                            ?? fullUrl;
                        results.Add(new CoverSearchResultModel(
                            $"apple:{id}",
                            title,
                            artist,
                            ReadString(item, "collectionName") ?? string.Empty,
                            UpgradeAppleArtworkUrl(artwork, 300),
                            fullUrl,
                            "apple"));
                    }
                }
            }

            if (!anyDocument && results.Count == 0)
            {
                // All storefronts failed/timed out on the first term; do not stall across remaining terms.
                break;
            }

            if (results.Count >= 10)
            {
                break;
            }
        }

        return MergeAndRank(track, query, results);
    }

    private ItunesCatalogService GetItunesCatalog() =>
        _itunesCatalog ?? (_fallbackItunesCatalog ??= new ItunesCatalogService(
            _httpClient,
            canQuery: () => _settingsService.Current.OnlineModeEnabled));

    private static TrackModel CreateCleanLookupTrack(TrackModel track) =>
        track with
        {
            Artist = ItunesCatalogService.CleanMetadata(track.Artist),
            Album = ItunesCatalogService.CleanMetadata(track.Album)
        };

    private Task<string?> RaceChinaFastCoverAsync(
        TrackModel lookupTrack,
        CancellationToken cancellationToken)
    {
        var queryTitle = CleanCoverQueryTitle(lookupTrack.Title);
        var queryArtist = NormalizeQueryQuotes(lookupTrack.Artist).Trim();
        var query = ComposeQuery(queryTitle, queryArtist);
        var raceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        raceCts.CancelAfter(ChinaFastRaceBudget);
        var raceToken = raceCts.Token;

        var racers = new List<Task<string?>>(3)
        {
            TryLookupAppleCoverAsync(lookupTrack, raceToken),
            TryLookupNetEaseCoverAsync(lookupTrack, query, raceToken),
            TryLookupQqCoverAsync(lookupTrack, query, raceToken)
        };

        return RaceTasksForFirstValidCoverAsync(racers, raceCts, cancellationToken, out _);
    }

    private static Task<string?> RaceTasksForFirstValidCoverAsync(
        List<Task<string?>> pending,
        CancellationTokenSource raceCts,
        CancellationToken callerToken,
        out bool ownsRaceCtsDisposal)
    {
        ownsRaceCtsDisposal = true;
        return ExecuteRaceAsync(pending, raceCts, callerToken);

        static async Task<string?> ExecuteRaceAsync(
            List<Task<string?>> tasks,
            CancellationTokenSource cts,
            CancellationToken externalToken)
        {
            string? winner = null;
            try
            {
                while (tasks.Count > 0)
                {
                    var completed = await Task.WhenAny(tasks).ConfigureAwait(false);
                    tasks.Remove(completed);

                    string? candidate = null;
                    try
                    {
                        candidate = await completed.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (externalToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        // Individual provider timeout/error does not cancel sibling racers.
                    }

                    if (!string.IsNullOrWhiteSpace(candidate) && !IsOverseasSlowCoverUrl(candidate))
                    {
                        winner = candidate;
                        break;
                    }
                }
            }
            finally
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }

                if (tasks.Count == 0)
                {
                    cts.Dispose();
                }
                else
                {
                    // Defer CTS disposal until remaining cancelled racers unwind so their token registrations never throw ObjectDisposedException.
                    _ = Task.WhenAll(tasks).ContinueWith(
                        static (completedTask, state) =>
                        {
                            _ = completedTask.Exception;
                            ((CancellationTokenSource)state!).Dispose();
                        },
                        cts,
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }

            if (externalToken.IsCancellationRequested)
            {
                externalToken.ThrowIfCancellationRequested();
            }

            return winner;
        }
    }

    private async Task<string?> TryLookupAppleCoverAsync(
        TrackModel lookupTrack,
        CancellationToken cancellationToken)
    {
        try
        {
            var identity = await GetItunesCatalog().LookupIdentityAsync(
                CleanCoverQueryTitle(lookupTrack.Title),
                NormalizeQueryQuotes(lookupTrack.Artist).Trim(),
                NormalizeQueryQuotes(lookupTrack.Album).Trim(),
                lookupTrack.DurationSeconds > 0 ? lookupTrack.DurationSeconds : null,
                cancellationToken).ConfigureAwait(false);
            if (identity is null || string.IsNullOrWhiteSpace(identity.HdCoverUrl))
            {
                return null;
            }

            var hdUrl = ArtworkUrlNormalizer.UpgradeToHd(identity.HdCoverUrl);
            return string.IsNullOrWhiteSpace(hdUrl) || IsOverseasSlowCoverUrl(hdUrl) ? null : hdUrl;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    private async Task<string?> TryLookupNetEaseCoverAsync(
        TrackModel lookupTrack,
        string query,
        CancellationToken cancellationToken)
    {
        var candidates = await SearchNetEaseTermWithAliasesAsync(
            query,
            ChinaFastRaceBudget,
            cancellationToken).ConfigureAwait(false);
        var matched = SelectBestAutoCoverUrl(lookupTrack, query, candidates);
        if (!string.IsNullOrWhiteSpace(matched) || cancellationToken.IsCancellationRequested)
        {
            return matched;
        }

        // Secondary NetEase album+artist lookup when primary title+artist yields no match
        // (e.g., cross-language track title on an album with an English/translated alias).
        if (!TryBuildNetEaseAlbumFallbackQuery(lookupTrack, query, out var cleanAlbum, out var albumQuery))
        {
            return null;
        }

        var albumCandidates = await SearchNetEaseTermWithAliasesAsync(
            albumQuery,
            ChinaFastRaceBudget,
            cancellationToken).ConfigureAwait(false);
        return SelectBestAlbumAutoCoverUrl(lookupTrack, cleanAlbum, albumQuery, albumCandidates);
    }

    private async Task<string?> TryLookupQqCoverAsync(
        TrackModel lookupTrack,
        string query,
        CancellationToken cancellationToken)
    {
        var candidates = await SearchQqTermAsync(query, ChinaFastRaceBudget, cancellationToken).ConfigureAwait(false);
        var wrapped = candidates
            .Select(static result => new CoverCandidate(
                result,
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>()))
            .ToList();
        return SelectBestAutoCoverUrl(lookupTrack, query, wrapped);
    }

    private async Task<IReadOnlyList<CoverSearchResultModel>> SearchNetEaseAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken)
    {
        if (!_settingsService.Current.OnlineModeEnabled)
        {
            return Array.Empty<CoverSearchResultModel>();
        }

        var results = new List<CoverSearchResultModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var searchedTerms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var term in BuildSearchTerms(track, query).Take(2))
        {
            searchedTerms.Add(term);
            var batch = await SearchNetEaseTermWithAliasesAsync(term, ChinaFastSearchTimeout, cancellationToken).ConfigureAwait(false);
            foreach (var candidate in batch)
            {
                var item = candidate.Result;
                var dedupeKey = $"{item.Title}|{item.Artist}|{item.FullImageUrl}";
                if (seen.Add(dedupeKey))
                {
                    results.Add(item);
                }
            }

            if (results.Count >= 10)
            {
                break;
            }
        }

        if (results.Count == 0
            && !cancellationToken.IsCancellationRequested
            && TryBuildNetEaseAlbumFallbackQuery(track, query, out _, out var albumQuery)
            && searchedTerms.Add(albumQuery))
        {
            var albumBatch = await SearchNetEaseTermWithAliasesAsync(albumQuery, ChinaFastSearchTimeout, cancellationToken).ConfigureAwait(false);
            foreach (var candidate in albumBatch)
            {
                var item = candidate.Result;
                var dedupeKey = $"{item.Title}|{item.Artist}|{item.FullImageUrl}";
                if (seen.Add(dedupeKey))
                {
                    results.Add(item);
                }
            }
        }

        return MergeAndRank(track, query, results);
    }

    private async Task<IReadOnlyList<CoverCandidate>> SearchNetEaseTermWithAliasesAsync(
        string term,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var normalizedTerm = NormalizeQueryQuotes(term).Trim();
        if (string.IsNullOrWhiteSpace(normalizedTerm))
        {
            return Array.Empty<CoverCandidate>();
        }

        var uri = new Uri(
            $"https://music.163.com/api/cloudsearch/pc?s={Uri.EscapeDataString(normalizedTerm)}&type=1&limit=10&offset=0");
        using var document = await RequestJsonAsync(
            uri,
            cancellationToken,
            referrer: NetEaseReferer,
            origin: "https://music.163.com",
            timeoutOverride: timeout).ConfigureAwait(false);
        if (document is null
            || !TryGetObjectProperty(document.RootElement, "result", out var result)
            || !TryGetObjectProperty(result, "songs", out var songs)
            || songs.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<CoverCandidate>();
        }

        var results = new List<CoverCandidate>();
        foreach (var song in songs.EnumerateArray())
        {
            if (song.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var title = ReadString(song, "name");
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            JsonElement albumElement = default;
            var hasAlbum = TryGetObjectProperty(song, "al", out albumElement)
                || TryGetObjectProperty(song, "album", out albumElement);
            if (!hasAlbum || albumElement.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var rawPicUrl = ReadString(albumElement, "picUrl");
            var fullUrl = NormalizeNetEaseCoverUrl(rawPicUrl, 1000);
            if (string.IsNullOrWhiteSpace(fullUrl))
            {
                continue;
            }

            var thumbUrl = NormalizeNetEaseCoverUrl(rawPicUrl, 300) ?? fullUrl;
            var (artist, artistAliases) = ReadNetEaseArtistsWithAliases(song);
            if (string.IsNullOrWhiteSpace(artist))
            {
                continue;
            }

            var album = ReadString(albumElement, "name") ?? string.Empty;
            var titleAliases = ReadStringArrays(song, "tns", "alia", "alias");
            var albumAliases = ReadStringArrays(albumElement, "tns", "alias");
            var id = ReadString(song, "id") ?? fullUrl;
            results.Add(new CoverCandidate(
                new CoverSearchResultModel(
                    $"netease:{id}",
                    title,
                    artist,
                    album,
                    thumbUrl,
                    fullUrl,
                    "NetEase"),
                titleAliases,
                artistAliases,
                albumAliases));
        }

        return results;
    }

    private async Task<IReadOnlyList<CoverSearchResultModel>> SearchQqAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken)
    {
        if (!_settingsService.Current.OnlineModeEnabled)
        {
            return Array.Empty<CoverSearchResultModel>();
        }

        var results = new List<CoverSearchResultModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var term in BuildSearchTerms(track, query).Take(2))
        {
            var batch = await SearchQqTermAsync(term, ChinaFastSearchTimeout, cancellationToken).ConfigureAwait(false);
            foreach (var item in batch)
            {
                var dedupeKey = $"{item.Title}|{item.Artist}|{item.FullImageUrl}";
                if (seen.Add(dedupeKey))
                {
                    results.Add(item);
                }
            }

            if (results.Count >= 10)
            {
                break;
            }
        }

        return MergeAndRank(track, query, results);
    }

    private async Task<IReadOnlyList<CoverSearchResultModel>> SearchQqTermAsync(
        string term,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var trimmedTerm = NormalizeQueryQuotes(term).Trim();
        if (string.IsNullOrWhiteSpace(trimmedTerm))
        {
            return Array.Empty<CoverSearchResultModel>();
        }

        // Try QQ Music desktop musicu endpoint first (clean JSON, high reliability in mainland China).
        var payload = JsonSerializer.Serialize(new
        {
            comm = new { ct = "19", cv = "1859", uin = "0" },
            req = new
            {
                method = "DoSearchForQQMusicDesktop",
                module = "music.search.SearchCgiService",
                param = new
                {
                    grp = 1,
                    num_per_page = 10,
                    page_num = 1,
                    query = trimmedTerm,
                    search_type = 0
                }
            }
        });
        using (var musicuDoc = await PostJsonAsync(
            new Uri("https://u.y.qq.com/cgi-bin/musicu.fcg"),
            payload,
            cancellationToken,
            referrer: QqReferer,
            origin: "https://y.qq.com",
            timeoutOverride: timeout).ConfigureAwait(false))
        {
            if (musicuDoc is not null
                && TryGetObjectProperty(musicuDoc.RootElement, "req", out var reqEl)
                && TryGetObjectProperty(reqEl, "data", out var dataEl)
                && TryGetObjectProperty(dataEl, "body", out var bodyEl)
                && TryGetObjectProperty(bodyEl, "song", out var songEl)
                && TryGetObjectProperty(songEl, "list", out var listEl)
                && listEl.ValueKind == JsonValueKind.Array)
            {
                var parsed = ParseQqSongList(listEl);
                if (parsed.Count > 0)
                {
                    return parsed;
                }
            }
        }

        // Fall back to classic c.y.qq.com search endpoint when musicu yields no results.
        var classicUri = new Uri(
            $"https://c.y.qq.com/soso/fcgi-bin/client_search_cp?ct=24&qqmusic_ver=1298&new_json=1&remoteplace=txt.yqq.song&searchid=1&t=0&aggr=1&cr=1&catZhida=1&lossless=0&flag_qc=0&p=1&n=10&w={Uri.EscapeDataString(trimmedTerm)}&format=json");
        using var classicDoc = await RequestJsonAsync(
            classicUri,
            cancellationToken,
            referrer: QqReferer,
            origin: "https://y.qq.com",
            timeoutOverride: timeout,
            allowJsonp: true).ConfigureAwait(false);
        if (classicDoc is not null
            && TryGetObjectProperty(classicDoc.RootElement, "data", out var classicData)
            && TryGetObjectProperty(classicData, "song", out var classicSong)
            && TryGetObjectProperty(classicSong, "list", out var classicList)
            && classicList.ValueKind == JsonValueKind.Array)
        {
            return ParseQqSongList(classicList);
        }

        return Array.Empty<CoverSearchResultModel>();
    }

    private static List<CoverSearchResultModel> ParseQqSongList(JsonElement list)
    {
        var results = new List<CoverSearchResultModel>();
        foreach (var song in list.EnumerateArray())
        {
            if (song.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var title = ReadString(song, "title")
                ?? ReadString(song, "name")
                ?? ReadString(song, "songname");
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            string? albumMid = null;
            string? albumName = null;
            if (TryGetObjectProperty(song, "album", out var albumEl) && albumEl.ValueKind == JsonValueKind.Object)
            {
                albumMid = ReadString(albumEl, "mid");
                albumName = ReadString(albumEl, "name") ?? ReadString(albumEl, "title");
            }

            albumMid ??= ReadString(song, "albummid");
            albumName ??= ReadString(song, "albumname") ?? string.Empty;
            if (!IsValidQqAlbumMid(albumMid))
            {
                continue;
            }

            var artist = ReadNamedArray(song, "singer", "singers");
            if (string.IsNullOrWhiteSpace(artist))
            {
                continue;
            }

            var fullUrl = $"https://y.gtimg.cn/music/photo_new/T002R800x800M000{albumMid}.jpg";
            var thumbUrl = $"https://y.gtimg.cn/music/photo_new/T002R300x300M000{albumMid}.jpg";
            var id = ReadString(song, "mid")
                ?? ReadString(song, "songmid")
                ?? ReadString(song, "id")
                ?? albumMid!;
            results.Add(new CoverSearchResultModel(
                $"qq:{id}",
                title,
                artist,
                albumName,
                thumbUrl,
                fullUrl,
                "QQ Music"));
        }

        return results;
    }

    private static bool IsValidQqAlbumMid(string? albumMid)
    {
        if (string.IsNullOrWhiteSpace(albumMid))
        {
            return false;
        }

        var trimmed = albumMid.Trim();
        if (!QqAlbumMidPattern.IsMatch(trimmed))
        {
            return false;
        }

        // Reject all-zero placeholder MIDs returned for tracks without album artwork.
        return trimmed.Any(ch => ch != '0');
    }

    private static string? NormalizeNetEaseCoverUrl(string? rawUrl, int size)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return null;
        }

        var trimmed = rawUrl.Trim();
        var candidate = trimmed.StartsWith("//", StringComparison.Ordinal)
            ? $"https:{trimmed}"
            : trimmed;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        foreach (var marker in NetEasePlaceholderMarkers)
        {
            if (uri.AbsolutePath.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        var host = uri.Host;
        if (host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase)
            || host.Equals("music.126.net", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(uri.Query) || NetEaseParamQueryPattern.IsMatch(uri.Query))
            {
                return $"https://{host}{uri.AbsolutePath}?param={size}y{size}";
            }

            return ArtworkUrlNormalizer.UpgradeToHd(uri.AbsoluteUri);
        }

        return ArtworkUrlNormalizer.UpgradeToHd(uri.AbsoluteUri);
    }

    private static bool TryGetObjectProperty(JsonElement element, string property, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    private static (string Artist, IReadOnlyList<string> Aliases) ReadNetEaseArtistsWithAliases(JsonElement song)
    {
        JsonElement array = default;
        if (!(TryGetObjectProperty(song, "ar", out array) && array.ValueKind == JsonValueKind.Array)
            && !(TryGetObjectProperty(song, "artists", out array) && array.ValueKind == JsonValueKind.Array))
        {
            return (string.Empty, Array.Empty<string>());
        }

        var names = new List<string>();
        var aliases = new List<string>();
        var seenAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = ReadString(item, "name") ?? ReadString(item, "title");
            if (!string.IsNullOrWhiteSpace(name))
            {
                names.Add(name);
            }

            foreach (var alias in ReadStringArrays(item, "tns", "alias"))
            {
                if (seenAliases.Add(alias))
                {
                    aliases.Add(alias);
                }
            }
        }

        return (string.Join(", ", names), aliases);
    }

    private static IReadOnlyList<string> ReadStringArrays(JsonElement element, params string[] properties)
    {
        List<string>? values = null;
        HashSet<string>? seen = null;
        foreach (var property in properties)
        {
            if (!TryGetObjectProperty(element, property, out var array) || array.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var text = item.GetString()?.Trim();
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                values ??= new List<string>();
                seen ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (seen.Add(text))
                {
                    values.Add(text);
                }
            }
        }

        return values is null ? Array.Empty<string>() : values;
    }

    private static string ReadNamedArray(JsonElement element, string primaryProperty, string fallbackProperty)
    {
        JsonElement array = default;
        if (!(TryGetObjectProperty(element, primaryProperty, out array) && array.ValueKind == JsonValueKind.Array)
            && !(TryGetObjectProperty(element, fallbackProperty, out array) && array.ValueKind == JsonValueKind.Array))
        {
            return string.Empty;
        }

        var names = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = ReadString(item, "name") ?? ReadString(item, "title");
            if (!string.IsNullOrWhiteSpace(name))
            {
                names.Add(name);
            }
        }

        return string.Join(", ", names);
    }

    private static string? SelectBestAutoCoverUrl(
        TrackModel track,
        string query,
        IReadOnlyList<CoverCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        string? bestUrl = null;
        var bestTier = -1;
        var bestScore = int.MinValue;
        foreach (var candidate in candidates)
        {
            if (!TryEvaluateAutoCoverMatch(track, candidate, out var tier))
            {
                continue;
            }

            var score = ScoreResult(track, query, candidate.Result);
            if (tier > bestTier || (tier == bestTier && score > bestScore))
            {
                bestTier = tier;
                bestScore = score;
                bestUrl = candidate.Result.FullImageUrl;
            }
        }

        return bestUrl;
    }

    private static string? SelectBestAlbumAutoCoverUrl(
        TrackModel track,
        string cleanAlbum,
        string query,
        IReadOnlyList<CoverCandidate> candidates)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        string? bestUrl = null;
        var bestTier = -1;
        var bestScore = int.MinValue;
        foreach (var candidate in candidates)
        {
            if (!TryEvaluateAlbumFallbackMatch(track, cleanAlbum, candidate, out var tier))
            {
                continue;
            }

            var score = ScoreResult(track, query, candidate.Result);
            if (tier > bestTier || (tier == bestTier && score > bestScore))
            {
                bestTier = tier;
                bestScore = score;
                bestUrl = candidate.Result.FullImageUrl;
            }
        }

        return bestUrl;
    }

    private static bool TryEvaluateAutoCoverMatch(
        TrackModel track,
        CoverCandidate candidate,
        out int matchTier)
    {
        matchTier = 0;
        var result = candidate.Result;
        if (!IsValidFastCoverUrl(result.FullImageUrl))
        {
            return false;
        }

        if (!MatchesTitle(track.Title, result.Title, candidate.TitleAliases, out var titleExact, out var titlePartial)
            || (!titleExact && !titlePartial))
        {
            return false;
        }

        // Reject unrequested remix/live/karaoke/instrumental/piano/cover variants for automatic cover selection.
        if (HasUnrequestedDisallowedEdition(track.Title, result.Title))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(NormalizeKeepBrackets(track.Artist)))
        {
            if (!MatchesArtist(track.Artist, result.Artist, candidate.ArtistAliases, out var artistExact, out var artistPartial)
                || (!artistExact && !artistPartial))
            {
                return false;
            }

            matchTier = (titleExact, artistExact) switch
            {
                (true, true) => 4,
                (true, false) => 3,
                (false, true) => 2,
                _ => 1
            };
            return true;
        }

        // When track artist is unknown (untagged file), require an exact normalized title match.
        if (!titleExact)
        {
            return false;
        }

        matchTier = 2;
        return true;
    }

    private static bool TryEvaluateAlbumFallbackMatch(
        TrackModel track,
        string cleanAlbum,
        CoverCandidate candidate,
        out int matchTier)
    {
        matchTier = 0;
        var result = candidate.Result;
        if (!IsValidFastCoverUrl(result.FullImageUrl))
        {
            return false;
        }

        // Require verified artist match (supporting cross-language ar[].tns / alias) AND album match (including al.tns).
        if (!MatchesArtist(track.Artist, result.Artist, candidate.ArtistAliases, out var artistExact, out var artistPartial)
            || (!artistExact && !artistPartial))
        {
            return false;
        }

        if (!MatchesAlbum(cleanAlbum, result.Album, candidate.AlbumAliases, out var albumExact, out var albumPartial)
            || (!albumExact && !albumPartial))
        {
            return false;
        }

        // Reject alternate/cover/piano/karaoke editions on either track title or album title unless requested.
        if (HasUnrequestedDisallowedEdition(track.Title, result.Title, DisallowedAlbumFallbackEditionPattern)
            || HasUnrequestedDisallowedEdition(cleanAlbum, result.Album, DisallowedAlbumFallbackEditionPattern))
        {
            return false;
        }

        var titleMatched = MatchesTitle(
            track.Title,
            result.Title,
            candidate.TitleAliases,
            out var titleExact,
            out var titlePartial) && (titleExact || titlePartial);

        matchTier = (artistExact, albumExact) switch
        {
            (true, true) => 4,
            (true, false) => 3,
            (false, true) => 3,
            _ => 2
        };
        if (titleMatched)
        {
            matchTier += titleExact ? 8 : 4;
        }

        return true;
    }

    private static bool IsValidFastCoverUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && !IsOverseasSlowCoverUrl(url)
        && Uri.TryCreate(url, UriKind.Absolute, out var coverUri)
        && coverUri.Scheme is "http" or "https";

    private static bool HasUnrequestedDisallowedEdition(
        string requestedText,
        string candidateText,
        Regex? pattern = null)
    {
        if (string.IsNullOrWhiteSpace(candidateText))
        {
            return false;
        }

        var regex = pattern ?? DisallowedAutoEditionPattern;
        var requestedVariants = regex.Matches(NormalizeQueryQuotes(requestedText))
            .Select(match => match.Value.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in regex.Matches(NormalizeQueryQuotes(candidateText)))
        {
            if (!requestedVariants.Contains(match.Value.ToLowerInvariant()))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesTitle(
        string requestedTitle,
        string candidateTitle,
        IReadOnlyList<string> candidateTitleAliases,
        out bool exact,
        out bool partial)
    {
        exact = false;
        partial = false;

        var requestedKeys = CollectNormalizedTitleKeys(requestedTitle);
        if (requestedKeys.Count == 0)
        {
            return false;
        }

        var candidateKeys = new HashSet<string>(StringComparer.Ordinal);
        AddNormalizedTitleKeys(candidateTitle, candidateKeys);
        foreach (var alias in candidateTitleAliases)
        {
            AddNormalizedTitleKeys(alias, candidateKeys);
        }

        if (candidateKeys.Count == 0)
        {
            return false;
        }

        foreach (var expected in requestedKeys)
        {
            if (candidateKeys.Contains(expected))
            {
                exact = true;
                return true;
            }
        }

        foreach (var expected in requestedKeys)
        {
            foreach (var actual in candidateKeys)
            {
                if (IsSafeContainmentMatch(expected, actual, minLatinLength: 3, minCjkLength: 2))
                {
                    partial = true;
                    return true;
                }
            }
        }

        return false;
    }

    private static HashSet<string> CollectNormalizedTitleKeys(string title)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        AddNormalizedTitleKeys(title, keys);
        return keys;
    }

    private static void AddNormalizedTitleKeys(string? title, HashSet<string> target)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        var cleaned = CleanCoverQueryTitle(title);
        var cleanKey = Normalize(cleaned);
        if (cleanKey.Length > 0)
        {
            target.Add(cleanKey);
        }

        var rawKey = Normalize(NormalizeQueryQuotes(title));
        if (rawKey.Length > 0)
        {
            target.Add(rawKey);
        }
    }

    private static bool MatchesArtist(
        string requestedArtist,
        string candidateArtist,
        IReadOnlyList<string> candidateArtistAliases,
        out bool exact,
        out bool partial)
    {
        exact = false;
        partial = false;

        var expectedSegments = ExtractArtistSegments(requestedArtist);
        if (expectedSegments.Count == 0)
        {
            return false;
        }

        var candidateSegments = new HashSet<string>(StringComparer.Ordinal);
        AddArtistSegments(candidateArtist, candidateSegments);
        foreach (var alias in candidateArtistAliases)
        {
            AddArtistSegments(alias, candidateSegments);
        }

        if (candidateSegments.Count == 0)
        {
            return false;
        }

        foreach (var expected in expectedSegments)
        {
            if (candidateSegments.Contains(expected))
            {
                exact = true;
                return true;
            }
        }

        foreach (var expected in expectedSegments)
        {
            foreach (var actual in candidateSegments)
            {
                if (IsSafeContainmentMatch(expected, actual, minLatinLength: 3, minCjkLength: 2))
                {
                    partial = true;
                    return true;
                }
            }
        }

        return false;
    }

    private static HashSet<string> ExtractArtistSegments(string? artist)
    {
        var segments = new HashSet<string>(StringComparer.Ordinal);
        AddArtistSegments(artist, segments);
        return segments;
    }

    private static void AddArtistSegments(string? artist, HashSet<string> target)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return;
        }

        var normalizedInput = NormalizeQueryQuotes(artist).Trim();
        var withoutBrackets = Normalize(normalizedInput);
        if (withoutBrackets.Length > 0)
        {
            target.Add(withoutBrackets);
        }

        var withBrackets = NormalizeKeepBrackets(normalizedInput);
        if (withBrackets.Length > 0)
        {
            target.Add(withBrackets);
        }

        // Preserve romanized/translated artist names embedded in parentheses, e.g. "전소연(SOYEON)".
        foreach (Match match in ParentheticalContentPattern.Matches(normalizedInput))
        {
            var inner = NormalizeKeepBrackets(match.Groups[1].Value);
            if (inner.Length >= 2)
            {
                target.Add(inner);
            }
        }

        foreach (var part in ArtistSeparatorPattern.Split(normalizedInput))
        {
            var cleanPart = Normalize(part);
            if (cleanPart.Length >= 2)
            {
                target.Add(cleanPart);
            }

            foreach (Match match in ParentheticalContentPattern.Matches(part))
            {
                var inner = NormalizeKeepBrackets(match.Groups[1].Value);
                if (inner.Length >= 2)
                {
                    target.Add(inner);
                }
            }
        }
    }

    private static bool MatchesAlbum(
        string requestedAlbum,
        string candidateAlbum,
        IReadOnlyList<string> candidateAlbumAliases,
        out bool exact,
        out bool partial)
    {
        exact = false;
        partial = false;

        var expectedKeys = CollectNormalizedAlbumKeys(requestedAlbum);
        if (expectedKeys.Count == 0)
        {
            return false;
        }

        var candidateKeys = new HashSet<string>(StringComparer.Ordinal);
        AddNormalizedAlbumKeys(candidateAlbum, candidateKeys);
        foreach (var alias in candidateAlbumAliases)
        {
            AddNormalizedAlbumKeys(alias, candidateKeys);
        }

        if (candidateKeys.Count == 0)
        {
            return false;
        }

        foreach (var expected in expectedKeys)
        {
            if (candidateKeys.Contains(expected))
            {
                exact = true;
                return true;
            }
        }

        foreach (var expected in expectedKeys)
        {
            foreach (var actual in candidateKeys)
            {
                if (IsSafeContainmentMatch(expected, actual, minLatinLength: 4, minCjkLength: 2))
                {
                    partial = true;
                    return true;
                }
            }
        }

        return false;
    }

    private static HashSet<string> CollectNormalizedAlbumKeys(string album)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        AddNormalizedAlbumKeys(album, keys);
        return keys;
    }

    private static void AddNormalizedAlbumKeys(string? album, HashSet<string> target)
    {
        if (string.IsNullOrWhiteSpace(album))
        {
            return;
        }

        var quoted = NormalizeQueryQuotes(album).Trim();
        var stripped = StripAlbumReleaseSuffix(quoted);
        var strippedKey = Normalize(stripped);
        if (strippedKey.Length > 0)
        {
            target.Add(strippedKey);
        }

        var rawKey = Normalize(quoted);
        if (rawKey.Length > 0)
        {
            target.Add(rawKey);
        }
    }

    private static bool IsSafeContainmentMatch(
        string expected,
        string actual,
        int minLatinLength,
        int minCjkLength)
    {
        if (expected.Length == 0 || actual.Length == 0)
        {
            return false;
        }

        var shorter = expected.Length <= actual.Length ? expected : actual;
        var minRequired = ChineseScriptNormalizer.ContainsCjk(shorter) ? minCjkLength : minLatinLength;
        if (shorter.Length < minRequired)
        {
            return false;
        }

        return expected.Contains(actual, StringComparison.Ordinal)
            || actual.Contains(expected, StringComparison.Ordinal);
    }

    private static bool TryBuildNetEaseAlbumFallbackQuery(
        TrackModel track,
        string primaryQuery,
        out string cleanAlbum,
        out string albumQuery)
    {
        cleanAlbum = string.Empty;
        albumQuery = string.Empty;

        var primaryArtist = ExtractPrimaryArtist(track.Artist);
        if (string.IsNullOrWhiteSpace(primaryArtist))
        {
            return false;
        }

        var cleaned = ItunesCatalogService.CleanMetadata(track.Album);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return false;
        }

        var normalizedAlbum = StripAlbumReleaseSuffix(NormalizeQueryQuotes(cleaned).Trim());
        if (string.IsNullOrWhiteSpace(normalizedAlbum)
            || GenericAlbumNames.Contains(normalizedAlbum))
        {
            return false;
        }

        var normalizedAlbumKey = Normalize(normalizedAlbum);
        var minLength = ChineseScriptNormalizer.ContainsCjk(normalizedAlbumKey) ? 2 : 3;
        if (normalizedAlbumKey.Length < minLength)
        {
            return false;
        }

        var candidateQuery = ComposeQuery(normalizedAlbum, primaryArtist);
        if (string.IsNullOrWhiteSpace(candidateQuery)
            || string.Equals(candidateQuery, primaryQuery.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        cleanAlbum = normalizedAlbum;
        albumQuery = candidateQuery;
        return true;
    }

    private static string ExtractPrimaryArtist(string? artist)
    {
        var cleaned = NormalizeQueryQuotes(ItunesCatalogService.CleanMetadata(artist)).Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return string.Empty;
        }

        foreach (var part in ArtistSeparatorPattern.Split(cleaned))
        {
            var trimmed = part.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                return trimmed;
            }
        }

        return cleaned;
    }

    private static string StripAlbumReleaseSuffix(string album)
    {
        var stripped = AlbumReleaseSuffixPattern.Replace(album, string.Empty).Trim();
        return string.IsNullOrWhiteSpace(stripped) ? album.Trim() : stripped;
    }

    private static string NormalizeQueryQuotes(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        return input
            .Replace('\u2018', '\'')
            .Replace('\u2019', '\'')
            .Replace('\u201B', '\'')
            .Replace('\u2032', '\'')
            .Replace('\u201C', '"')
            .Replace('\u201D', '"')
            .Replace('\u201E', '"')
            .Replace('\u2033', '"');
    }

    private static string CleanCoverQueryTitle(string? title)
    {
        var normalized = NormalizeQueryQuotes(title).Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return string.Empty;
        }

        var withoutParentheticalFeat = FeaturingParentheticalPattern.Replace(normalized, " ");
        var withoutTrailingFeat = TrailingFeaturingSuffixPattern.Replace(withoutParentheticalFeat, string.Empty);
        var collapsed = Regex.Replace(withoutTrailingFeat, @"\s+", " ").Trim();
        return string.IsNullOrWhiteSpace(collapsed) ? normalized : collapsed;
    }

    private static string NormalizeKeepBrackets(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var folded = ChineseScriptNormalizer.NormalizeNfkcSimplified(NormalizeQueryQuotes(input));
        var value = RankingDecorationPattern.Replace(folded.ToLowerInvariant(), string.Empty);
        return NonAlphaNumericPattern.Replace(value, string.Empty);
    }

    private async Task<IReadOnlyList<CoverSearchResultModel>> SearchDeezerAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken)
    {
        var results = new List<CoverSearchResultModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var term in BuildSearchTerms(track, query).Take(MaxSearchTerms))
        {
            var uri = new Uri(
                $"https://api.deezer.com/search?q={Uri.EscapeDataString(term)}&limit=14");
            using var document = await RequestJsonAsync(uri, cancellationToken);
            if (document is null
                || !document.RootElement.TryGetProperty("data", out var items)
                || items.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in items.EnumerateArray())
            {
                var title = ReadString(item, "title");
                if (string.IsNullOrWhiteSpace(title)
                    || !item.TryGetProperty("artist", out var artistElement)
                    || !item.TryGetProperty("album", out var albumElement))
                {
                    continue;
                }

                var artist = ReadString(artistElement, "name");
                var album = ReadString(albumElement, "title") ?? string.Empty;
                var thumbnail = ReadString(albumElement, "cover_medium")
                    ?? ReadString(albumElement, "cover");
                var full = ReadString(albumElement, "cover_xl")
                    ?? ReadString(albumElement, "cover_big")
                    ?? thumbnail;
                if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(full))
                {
                    continue;
                }

                full = ArtworkUrlNormalizer.UpgradeToHd(full);

                var dedupeKey = $"{title}|{artist}|{full}";
                if (!seen.Add(dedupeKey))
                {
                    continue;
                }

                results.Add(new CoverSearchResultModel(
                    $"deezer:{ReadString(item, "id") ?? full}",
                    title,
                    artist,
                    album,
                    thumbnail ?? full,
                    full,
                    "deezer"));
            }

            if (results.Count >= 10)
            {
                break;
            }
        }

        return MergeAndRank(track, query, results);
    }

    private async Task<IReadOnlyList<CoverSearchResultModel>> SearchMusicBrainzAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken)
    {
        await WaitForMusicBrainzSlotAsync(cancellationToken);
        var searchTerm = string.Join(
            ' ',
            new[] { query, track.Artist, track.Album }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var uri = new Uri(
            $"https://musicbrainz.org/ws/2/release-group?query={Uri.EscapeDataString(searchTerm)}&fmt=json&limit=10");
        using var document = await RequestJsonAsync(uri, cancellationToken);
        if (document is null
            || !document.RootElement.TryGetProperty("release-groups", out var groups)
            || groups.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<CoverSearchResultModel>();
        }

        var candidates = groups.EnumerateArray()
            .Select(ParseReleaseGroup)
            .Where(candidate => candidate is not null)
            .Select(candidate => candidate!)
            .Take(8)
            .ToList();
        var covers = await Task.WhenAll(candidates.Select(candidate =>
            ResolveMusicBrainzCoverAsync(candidate, cancellationToken)));
        return MergeAndRank(track, query, covers.Where(cover => cover is not null).Select(cover => cover!));
    }

    private async Task<CoverSearchResultModel?> ResolveMusicBrainzCoverAsync(
        ReleaseGroupCandidate candidate,
        CancellationToken cancellationToken)
    {
        var uri = new Uri($"https://coverartarchive.org/release-group/{Uri.EscapeDataString(candidate.Id)}");
        using var document = await RequestJsonAsync(uri, cancellationToken);
        if (document is null
            || !document.RootElement.TryGetProperty("images", out var images)
            || images.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var image in images.EnumerateArray())
        {
            if (ReadBool(image, "approved") == false || ReadBool(image, "front") != true)
            {
                continue;
            }

            var full = ReadString(image, "image");
            string? thumbnail = null;
            if (image.TryGetProperty("thumbnails", out var thumbnails))
            {
                thumbnail = ReadString(thumbnails, "500")
                    ?? ReadString(thumbnails, "250")
                    ?? ReadString(thumbnails, "small");
            }

            if (!string.IsNullOrWhiteSpace(full) && !string.IsNullOrWhiteSpace(thumbnail))
            {
                return new CoverSearchResultModel(
                    candidate.Id,
                    candidate.Title,
                    candidate.Artist,
                    candidate.Album,
                    thumbnail,
                    full,
                    "musicbrainz");
            }
        }

        return null;
    }

    private async Task<JsonDocument?> RequestJsonAsync(
        Uri uri,
        CancellationToken cancellationToken,
        Uri? referrer = null,
        string? origin = null,
        TimeSpan? timeoutOverride = null,
        bool allowJsonp = false)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(timeoutOverride ?? RequestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.UserAgent.ParseAdd("PrismWave/1.0.0 (+https://github.com/shanbei2033/PrismWave)");
            if (referrer is not null)
            {
                request.Headers.Referrer = referrer;
            }

            if (!string.IsNullOrWhiteSpace(origin))
            {
                request.Headers.TryAddWithoutValidation("Origin", origin);
            }

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await ParseJsonResponseAsync(response, allowJsonp, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<JsonDocument?> PostJsonAsync(
        Uri uri,
        string jsonBody,
        CancellationToken cancellationToken,
        Uri? referrer = null,
        string? origin = null,
        TimeSpan? timeoutOverride = null)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(timeoutOverride ?? RequestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.UserAgent.ParseAdd("PrismWave/1.0.0 (+https://github.com/shanbei2033/PrismWave)");
            if (referrer is not null)
            {
                request.Headers.Referrer = referrer;
            }

            if (!string.IsNullOrWhiteSpace(origin))
            {
                request.Headers.TryAddWithoutValidation("Origin", origin);
            }

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await ParseJsonResponseAsync(response, allowJsonp: false, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<JsonDocument?> ParseJsonResponseAsync(
        HttpResponseMessage response,
        bool allowJsonp,
        CancellationToken cancellationToken)
    {
        if (!allowJsonp)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }

        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        var trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed[0] is not ('{' or '['))
        {
            var start = trimmed.IndexOf('(');
            var end = trimmed.LastIndexOf(')');
            if (start < 0 || end <= start + 1)
            {
                return null;
            }

            trimmed = trimmed[(start + 1)..end].Trim();
        }

        return JsonDocument.Parse(trimmed);
    }

    private async Task<DownloadedImage?> DownloadImageAsync(
        string url,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
            request.Headers.UserAgent.ParseAdd("PrismWave/1.0.0 (+https://github.com/shanbei2033/PrismWave)");
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (!response.IsSuccessStatusCode
                || response.Content.Headers.ContentLength is > MaxImageBytes)
            {
                return null;
            }

            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var destination = new MemoryStream();
            var buffer = new byte[81920];
            while (true)
            {
                var read = await source.ReadAsync(buffer, timeout.Token);
                if (read == 0)
                {
                    break;
                }

                if (destination.Length + read > MaxImageBytes)
                {
                    return null;
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
            }

            var bytes = destination.ToArray();
            var extension = DetectImageExtension(bytes);
            return extension is null ? null : new DownloadedImage(bytes, extension);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private IReadOnlyList<CoverSearchResultModel> MergeAndRank(
        TrackModel track,
        string query,
        IEnumerable<CoverSearchResultModel> results)
    {
        return results
            .Where(result => !string.IsNullOrWhiteSpace(result.FullImageUrl))
            .GroupBy(
                result => $"{Normalize(result.Title)}|{Normalize(result.Artist)}|{result.FullImageUrl}",
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Select(result => result with { Score = ScoreResult(track, query, result) })
            .OrderByDescending(result => result.Score)
            .ThenBy(result => result.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(result => result.Artist, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxSearchResults)
            .ToList();
    }

    private static int ScoreResult(TrackModel track, string query, CoverSearchResultModel result)
    {
        var score = 0;
        var queryKey = Normalize(query);
        var titleKey = Normalize(track.Title);
        var artistKey = Normalize(track.Artist);
        var albumKey = Normalize(track.Album);
        var resultTitleKey = Normalize(result.Title);
        var resultArtistKey = Normalize(result.Artist);
        var resultAlbumKey = Normalize(result.Album);

        var titleExact = titleKey.Length > 0 && titleKey == resultTitleKey;
        var artistExact = artistKey.Length > 0 && artistKey == resultArtistKey;
        score += MatchScore(titleKey, resultTitleKey, 52, 22);
        score += MatchScore(artistKey, resultArtistKey, 38, 8);
        score += MatchScore(albumKey, resultAlbumKey, 18, 8);
        if (!string.IsNullOrWhiteSpace(queryKey)
            && (resultTitleKey.Contains(queryKey, StringComparison.Ordinal)
                || queryKey.Contains(resultTitleKey, StringComparison.Ordinal)
                || resultAlbumKey.Contains(queryKey, StringComparison.Ordinal)))
        {
            score += 10;
        }

        score += titleExact && artistExact ? result.Source.ToLowerInvariant() switch
        {
            "apple" => 12,
            "netease" => 11,
            "qq music" or "qq" => 11,
            "deezer" => 10,
            "musicbrainz" => 4,
            _ => 0
        } : 0;
        if (!artistExact)
        {
            score -= 36;
        }

        var requestedVariants = VariantPattern.Matches(track.Title)
            .Select(match => match.Value.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var resultVariants = VariantPattern.Matches(result.Title)
            .Select(match => match.Value.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        score -= resultVariants.Except(requestedVariants).Count() * 30;
        return score;
    }

    private static int MatchScore(string expected, string actual, int exact, int partial)
    {
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(actual))
        {
            return 0;
        }

        if (string.Equals(expected, actual, StringComparison.Ordinal))
        {
            return exact;
        }

        return expected.Contains(actual, StringComparison.Ordinal)
            || actual.Contains(expected, StringComparison.Ordinal)
            ? partial
            : 0;
    }

    private static IReadOnlyList<string> BuildSearchTerms(TrackModel track, string query)
    {
        var normalizedQuery = CleanCoverQueryTitle(query);
        var normalizedTitle = CleanCoverQueryTitle(track.Title);
        var normalizedArtist = NormalizeQueryQuotes(track.Artist).Trim();
        var normalizedAlbum = NormalizeQueryQuotes(track.Album).Trim();
        var cleanQuery = StripSearchDecorations(normalizedQuery);
        var cleanTitle = StripSearchDecorations(normalizedTitle);
        var cleanArtist = StripSearchDecorations(normalizedArtist);
        var cleanAlbum = StripSearchDecorations(normalizedAlbum);
        var simplifiedTitle = SimplifyTitle(string.IsNullOrWhiteSpace(cleanTitle) ? normalizedQuery : cleanTitle);
        var terms = new[]
        {
            ComposeQuery(normalizedQuery, cleanArtist),
            normalizedQuery,
            cleanQuery,
            $"{normalizedTitle} {normalizedArtist}",
            $"{cleanTitle} {cleanArtist}",
            $"{simplifiedTitle} {cleanArtist}",
            $"{cleanTitle} {cleanArtist} {cleanAlbum}",
            $"{simplifiedTitle} {cleanArtist} {cleanAlbum}",
            $"{cleanAlbum} {cleanArtist}",
            cleanTitle
        };
        return terms
            .Select(term => Regex.Replace(term, @"\s+", " ").Trim())
            .Where(term => !string.IsNullOrWhiteSpace(term))
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Take(8)
            .ToList();
    }

    private static string ComposeQuery(string query, string artist)
    {
        return !string.IsNullOrWhiteSpace(artist)
            && !Normalize(query).Contains(Normalize(artist), StringComparison.Ordinal)
                ? $"{query} {artist}".Trim()
                : query.Trim();
    }

    private static string StripSearchDecorations(string value)
    {
        var withoutBrackets = BracketDecorationPattern.Replace(value, " ");
        var withoutFeatures = SearchDecorationPattern.Replace(withoutBrackets, " ");
        return Regex.Replace(withoutFeatures, @"\s+", " ").Trim();
    }

    private static string SimplifyTitle(string value)
    {
        var separator = Regex.Match(value, @"\s[-:|/]\s");
        if (separator.Success)
        {
            var left = value[..separator.Index].Trim();
            var right = value[(separator.Index + separator.Length)..].Trim();
            if (!string.IsNullOrWhiteSpace(left) && VariantPattern.IsMatch(right))
            {
                return left;
            }
        }

        var simplified = Regex.Replace(VariantPattern.Replace(value, " "), @"\s+", " ").Trim();
        return string.IsNullOrWhiteSpace(simplified) ? value.Trim() : simplified;
    }

    private static string Normalize(string input)
    {
        var folded = ChineseScriptNormalizer.NormalizeNfkcSimplified(input);
        var value = BracketDecorationPattern.Replace(folded.ToLowerInvariant(), string.Empty);
        value = RankingDecorationPattern.Replace(value, string.Empty);
        return NonAlphaNumericPattern.Replace(value, string.Empty);
    }

    private static string UpgradeAppleArtworkUrl(string input, int size)
    {
        return AppleArtworkSizePattern.Replace(input, $"{size}x{size}bb", 1);
    }

    private static bool HasEnoughCoverage(IReadOnlyList<CoverSearchResultModel> results)
    {
        return results.Count >= 6 || (results.Count > 0 && results[0].Score >= 84);
    }

    private async Task<IReadOnlyList<CoverSearchResultModel>> LoadSearchCacheAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken)
    {
        var path = SearchCachePath(track, query);
        if (!File.Exists(path))
        {
            return Array.Empty<CoverSearchResultModel>();
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var cache = await JsonSerializer.DeserializeAsync<SearchCacheEnvelope>(
                stream,
                JsonOptions,
                cancellationToken);
            if (cache is null
                || DateTimeOffset.UtcNow - cache.SavedAt > SearchCacheLifetime
                || cache.Results.Count == 0)
            {
                return Array.Empty<CoverSearchResultModel>();
            }

            return cache.Results
                .Where(result => !string.IsNullOrWhiteSpace(result.ThumbnailUrl)
                    && !string.IsNullOrWhiteSpace(result.FullImageUrl))
                .ToList();
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            return Array.Empty<CoverSearchResultModel>();
        }
    }

    private async Task SaveSearchCacheAsync(
        TrackModel track,
        string query,
        IReadOnlyList<CoverSearchResultModel> results,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_searchCacheDirectory);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new SearchCacheEnvelope(DateTimeOffset.UtcNow, results.ToList()),
            JsonOptions);
        await WriteAtomicAsync(SearchCachePath(track, query), payload, cancellationToken);
    }

    private string SearchCachePath(TrackModel track, string query)
    {
        var raw = $"v2::{TrackKey(track).ToLowerInvariant()}::{Normalize(query)}::{Normalize(track.Artist)}::{Normalize(track.Album)}";
        return Path.Combine(_searchCacheDirectory, $"{StableHash(raw)}.json");
    }

    private async Task WaitForMusicBrainzSlotAsync(CancellationToken cancellationToken)
    {
        await _musicBrainzGate.WaitAsync(cancellationToken);
        try
        {
            var delay = TimeSpan.FromMilliseconds(1100) - (DateTimeOffset.UtcNow - _lastMusicBrainzRequest);
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            _lastMusicBrainzRequest = DateTimeOffset.UtcNow;
        }
        finally
        {
            _musicBrainzGate.Release();
        }
    }

    private static ReleaseGroupCandidate? ParseReleaseGroup(JsonElement element)
    {
        var id = ReadString(element, "id");
        var title = ReadString(element, "title");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var artists = new List<string>();
        if (element.TryGetProperty("artist-credit", out var credits)
            && credits.ValueKind == JsonValueKind.Array)
        {
            foreach (var credit in credits.EnumerateArray())
            {
                var name = ReadString(credit, "name");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    artists.Add(name);
                }
            }
        }

        return new ReleaseGroupCandidate(id, title, string.Join(", ", artists), title);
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

    private static bool? ReadBool(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private static string TrackKey(TrackModel track)
    {
        return !string.IsNullOrWhiteSpace(track.Path) ? track.Path : track.Id;
    }

    private static string? DetectImageExtension(byte[] bytes)
    {
        if (bytes.Length >= 8
            && bytes[0] == 0x89
            && bytes[1] == 0x50
            && bytes[2] == 0x4E
            && bytes[3] == 0x47)
        {
            return ".png";
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return ".jpg";
        }

        if (bytes.Length >= 12
            && bytes[0] == 0x52
            && bytes[1] == 0x49
            && bytes[2] == 0x46
            && bytes[3] == 0x46
            && bytes[8] == 0x57
            && bytes[9] == 0x45
            && bytes[10] == 0x42
            && bytes[11] == 0x50)
        {
            return ".webp";
        }

        if (bytes.Length >= 6
            && bytes[0] == 0x47
            && bytes[1] == 0x49
            && bytes[2] == 0x46)
        {
            return ".gif";
        }

        if (bytes.Length >= 2 && bytes[0] == 0x42 && bytes[1] == 0x4D)
        {
            return ".bmp";
        }

        return null;
    }

    private static async Task WriteAtomicAsync(
        string destination,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = $"{destination}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static string StableHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes.AsSpan(0, 12)).ToLowerInvariant();
    }

    private static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private sealed record CoverCandidate(
        CoverSearchResultModel Result,
        IReadOnlyList<string> TitleAliases,
        IReadOnlyList<string> ArtistAliases,
        IReadOnlyList<string> AlbumAliases);
    private sealed record DownloadedImage(byte[] Bytes, string Extension);
    private sealed record ReleaseGroupCandidate(string Id, string Title, string Artist, string Album);
    private sealed record SearchCacheEnvelope(DateTimeOffset SavedAt, List<CoverSearchResultModel> Results);
}
