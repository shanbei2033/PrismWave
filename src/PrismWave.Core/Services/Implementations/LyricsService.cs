using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class LyricsService : ILyricsService
{
    private const string LocalSource = "local";
    private const string OnlineSource = "online";
    private const string LrclibProvider = "lrclib";
    private const string KugouProvider = "kugou";
    private const string GdStudioProvider = "gdstudio";
    private const int MaxResponseBytes = 1_048_576;
    private const int MaxKugouDownloadBytes = 512 * 1024;
    private const double DefaultTranslationToleranceSeconds = 1.35;
    private const double NeteaseLrcBridgeWindowSeconds = 12.0;

    private static readonly Regex QqLyricContentPattern = new(
        @"<content[^>]*><!\[CDATA\[(?<content>[\s\S]*?)\]\]></content>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex QqTransContentPattern = new(
        @"<contentts[^>]*><!\[CDATA\[(?<content>[\s\S]*?)\]\]></contentts>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex HexLyricsPattern = new(
        @"^[0-9a-fA-F]+$",
        RegexOptions.Compiled);

    private static readonly Regex JsonpPrefixPattern = new(
        @"^[A-Za-z0-9_.$]{1,64}\(",
        RegexOptions.Compiled);

    private static readonly Regex LrcTimeTagStripPattern = new(
        @"\[(?:\d{1,2}:\d{2}(?:[\.:]\d{1,3})?)\]",
        RegexOptions.Compiled);

    private static readonly Regex KugouHashPattern = new(
        @"^[A-Fa-f0-9]{16,64}$",
        RegexOptions.Compiled);

    private static readonly Regex KugouAccessKeyPattern = new(
        @"^[A-Za-z0-9_-]{8,128}$",
        RegexOptions.Compiled);

    static LyricsService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    internal static TimeSpan DefaultRequestTimeout { get; } = TimeSpan.FromSeconds(12);

    private readonly ISettingsService _settingsService;
    private readonly HttpClient _httpClient;
    private readonly string _cacheDirectory;
    private readonly AmllLyricsClient _amll;
    private readonly ItunesCatalogService _itunes;
    private readonly CommunityTtmlLyricsClient _communityTtml;
    private readonly HostCooldownGuard _cooldown;
    private readonly INavidromeService? _navidromeService;
    private readonly GdStudioCircuitGuard _gdStudioGuard;
    private readonly SemaphoreSlim _cacheWriter = new(1, 1);

    internal TimeSpan SourceBudget { get; init; } = TimeSpan.FromSeconds(8);
    internal TimeSpan TranslationBackfillGrace { get; init; } = TimeSpan.FromMilliseconds(1200);

    public LyricsService(ISettingsService settingsService)
        : this(
            settingsService,
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PrismWave",
                "lyrics_cache"),
            itunesCatalog: null,
            communityTtml: null,
            cooldown: null,
            ttmlCacheDirectory: Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PrismWave",
                "ttml_index_cache"))
    {
    }

    public LyricsService(
        ISettingsService settingsService,
        ItunesCatalogService? itunesCatalog,
        CommunityTtmlLyricsClient? communityTtml = null,
        INavidromeService? navidromeService = null,
        GdStudioCircuitGuard? gdStudioGuard = null)
        : this(
            settingsService,
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PrismWave",
                "lyrics_cache"),
            itunesCatalog,
            communityTtml,
            cooldown: null,
            ttmlCacheDirectory: Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PrismWave",
                "ttml_index_cache"),
            navidromeService: navidromeService,
            gdStudioGuard: gdStudioGuard)
    {
    }

    public LyricsService(ISettingsService settingsService, HttpClient httpClient, string cacheDirectory)
        : this(settingsService, httpClient, cacheDirectory, itunesCatalog: null, communityTtml: null, cooldown: null, navidromeService: null, gdStudioGuard: null)
    {
    }

    public LyricsService(
        ISettingsService settingsService,
        HttpClient httpClient,
        string cacheDirectory,
        ItunesCatalogService? itunesCatalog,
        CommunityTtmlLyricsClient? communityTtml = null,
        HostCooldownGuard? cooldown = null,
        INavidromeService? navidromeService = null,
        GdStudioCircuitGuard? gdStudioGuard = null)
        : this(
            settingsService,
            httpClient,
            cacheDirectory,
            itunesCatalog,
            communityTtml,
            cooldown,
            ttmlCacheDirectory: Path.Combine(cacheDirectory, "ttml_index_cache"),
            navidromeService: navidromeService,
            gdStudioGuard: gdStudioGuard)
    {
    }

    private LyricsService(
        ISettingsService settingsService,
        HttpClient httpClient,
        string cacheDirectory,
        ItunesCatalogService? itunesCatalog,
        CommunityTtmlLyricsClient? communityTtml,
        HostCooldownGuard? cooldown,
        string ttmlCacheDirectory,
        INavidromeService? navidromeService = null,
        GdStudioCircuitGuard? gdStudioGuard = null)
    {
        _settingsService = settingsService;
        _httpClient = httpClient;
        _cacheDirectory = cacheDirectory;
        _cooldown = cooldown ?? new HostCooldownGuard();
        _navidromeService = navidromeService;
        _gdStudioGuard = gdStudioGuard ?? GdStudioCircuitGuard.Shared;
        _amll = new(httpClient, () => CanQuery);
        _itunes = itunesCatalog ?? new ItunesCatalogService(httpClient, () => CanQuery, _cooldown);
        _communityTtml = communityTtml ?? new CommunityTtmlLyricsClient(
            httpClient,
            () => CanQuery,
            _itunes,
            _cooldown,
            ttmlCacheDirectory);
    }

    public Task PrewarmCommunityIndexesAsync(CancellationToken cancellationToken = default)
    {
        if (!CanQuery)
        {
            return Task.CompletedTask;
        }

        return _communityTtml.PrewarmIndexesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(
        TrackModel track,
        CancellationToken cancellationToken = default)
    {
        var document = await LoadLyricsDocumentAsync(track, cancellationToken: cancellationToken);
        return document.Lines;
    }

    private bool CanQuery => _settingsService.Current is { OnlineModeEnabled: true, ExperimentalFeaturesEnabled: true };

    public async Task<LyricsDocumentModel> LoadLyricsDocumentAsync(
        TrackModel track, string? sourceOverride = null, bool forceOnline = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var isNavidrome = NavidromeTrackIdentity.IsNavidromeTrack(track);
        var preference = sourceOverride;
        if (preference == null) _settingsService.Current.PreferredLyricsSources?.TryGetValue(GetTrackKey(track), out preference);
        var local = LyricsDocumentModel.Empty((track.IsRemote && !isNavidrome) || preference == OnlineSource ? OnlineSource : LocalSource);
        if (preference != null) preference = NormalizeSource(preference);
        if (!forceOnline && preference == LocalSource)
        {
            if (!track.IsRemote) return await LoadLocalLyricsAsync(track, cancellationToken);
            if (isNavidrome) return await LoadNavidromeServerLyricsAsync(track, cancellationToken);
        }

        var cached = await LoadCacheAsync(track, cancellationToken);
        if (!forceOnline && cached.SelectionKind == LyricsSelectionKind.Manual) return cached;
        if (!track.IsRemote && preference != OnlineSource && !forceOnline)
        {
            local = await LoadLocalLyricsAsync(track, cancellationToken);
            if (local.HasTimedSegments) return local;
        }
        if (!forceOnline && cached.HasTimedSegments) return cached;
        var best = forceOnline ? LyricsDocumentModel.Empty(OnlineSource) : Better(local, cached);
        if (CanQuery)
        {
            best = await ResolveAsync(
                track,
                best,
                cancellationToken,
                includeNavidromeServer: isNavidrome && !forceOnline && preference != OnlineSource);
            if (!best.IsEmpty && best.Source == OnlineSource && !ReferenceEquals(best.Lines, cached.Lines))
                await SaveCacheAsync(track, best, cancellationToken, forceOnline ? cached : null);
        }
        else if (isNavidrome)
        {
            if (preference != OnlineSource)
            {
                var serverDoc = await LoadNavidromeServerLyricsAsync(track, cancellationToken);
                best = Better(best, serverDoc);
            }
            best = Better(best, cached);
            if (best.IsEmpty) best = best with { LookupIncomplete = true };
        }
        else best = Better(best, cached) with { LookupIncomplete = true };

        if (best.IsEmpty && sourceOverride == null && (preference == OnlineSource || forceOnline))
        {
            if (!track.IsRemote)
            {
                local = await LoadLocalLyricsAsync(track, cancellationToken);
                if (!local.IsEmpty) return local;
            }
            else if (isNavidrome)
            {
                var serverDoc = await LoadNavidromeServerLyricsAsync(track, cancellationToken);
                if (!serverDoc.IsEmpty) return serverDoc;
            }
        }
        return best;
    }

    // 0: empty
    // 1: plain text
    // 2: short line-synced (< 6 lines)
    // 3: non-rich word-synced (beats short 1-line LRC, loses to complete >= 6-line LRC)
    // 4: complete line-synced (>= 6 lines)
    // 5: rich word-synced (LyricsTextMatcher.IsRichWordHit)
    private static int Rank(LyricsDocumentModel doc)
    {
        if (doc.IsEmpty) return 0;
        if (LyricsTextMatcher.IsRichWordHit(doc)) return 5;
        if (doc.IsSynced && !doc.HasTimedSegments && doc.Lines.Count >= 6) return 4;
        if (doc.HasTimedSegments) return 3;
        if (doc.IsSynced) return 2;
        return 1;
    }

    private static bool HasAnyTranslation(LyricsDocumentModel doc) => doc.Lines.Any(line => line.HasTranslation);

    private static LyricsDocumentModel Better(LyricsDocumentModel current, LyricsDocumentModel? next)
    {
        if (next is null || next.IsEmpty) return current;
        var nextRank = Rank(next);
        var currentRank = Rank(current);
        if (nextRank > currentRank) return next;
        if (nextRank == currentRank && HasAnyTranslation(next) && !HasAnyTranslation(current)) return next;
        return current;
    }

    // A source timeout is a partial result, never a negative cache entry. WaitAsync also
    // bounds handlers that ignore cancellation; only the caller can commit a winner.
    private sealed class Lookup(TimeSpan budget, CancellationToken parent) : IDisposable
    {
        private readonly CancellationTokenSource _race = CancellationTokenSource.CreateLinkedTokenSource(parent);
        private int _failed;
        public bool Incomplete => Volatile.Read(ref _failed) != 0 || _race.IsCancellationRequested;
        public void Start() => _race.CancelAfter(DefaultRequestTimeout);
        public void Dispose()
        {
            _race.Cancel();
            _race.Dispose();
        }

        public async Task<T?> Run<T>(string provider, Func<CancellationToken, Task<T?>> query) where T : class
        {
            using var source = CancellationTokenSource.CreateLinkedTokenSource(_race.Token);
            source.CancelAfter(budget);
            try
            {
                var task = query(source.Token);
                try { return await task.WaitAsync(source.Token); }
                finally { if (!task.IsCompletedSuccessfully) _ = ObserveAsync(task); }
            }
            catch (Exception error)
            {
                if (!_race.IsCancellationRequested && !parent.IsCancellationRequested)
                {
                    Interlocked.Exchange(ref _failed, 1);
                    var reason = error is HttpRequestException { StatusCode: { } status } ? ((int)status).ToString() : error.GetType().Name;
                    StartupLog.Write($"lyrics.source.unavailable: provider={provider}, reason={reason}");
                }
                return null;
            }
        }
    }

    public async Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(
        TrackModel track, string query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanQuery) return [];
        var lookupTrack = track with
        {
            Artist = ItunesCatalogService.CleanMetadata(track.Artist),
            Album = ItunesCatalogService.CleanMetadata(track.Album)
        };
        var text = string.IsNullOrWhiteSpace(query) ? BuildDefaultQuery(lookupTrack) : query.Trim();
        if (text.Length == 0 || text.Contains("://") || Path.IsPathRooted(text)) return [];

        var settings = _settingsService.Current;
        using var lookup = new Lookup(SourceBudget, cancellationToken);
        lookup.Start();

        var lrclibTask = settings.LrcLibLyricsEnabled
            ? lookup.Run("lrclib", async ct => await RequestSearchAsync(text, ct))
            : Task.FromResult<IReadOnlyList<LyricsSearchResultModel>?>(Array.Empty<LyricsSearchResultModel>());
        var qqTask = settings.QqLyricsEnabled
            ? lookup.Run("qq", async ct => await SearchQqLyricsAsync(lookupTrack, text, ct))
            : Task.FromResult<IReadOnlyList<LyricsSearchResultModel>?>(Array.Empty<LyricsSearchResultModel>());
        var neteaseTask = settings.NetEaseLyricsEnabled
            ? lookup.Run("netease", async ct => await SearchNeteaseLyricsAsync(lookupTrack, text, ct))
            : Task.FromResult<IReadOnlyList<LyricsSearchResultModel>?>(Array.Empty<LyricsSearchResultModel>());
        var kugouTask = settings.KugouLyricsEnabled
            ? lookup.Run("kugou", async ct => await SearchKugouLyricsAsync(lookupTrack, text, ct))
            : Task.FromResult<IReadOnlyList<LyricsSearchResultModel>?>(Array.Empty<LyricsSearchResultModel>());
        var gdStudioTask = settings.GdStudioLyricsEnabled && !IsGdStudioLyricsThrottled()
            ? lookup.Run("gdstudio", async ct => await SearchGdStudioLyricsAsync(lookupTrack, text, ct))
            : Task.FromResult<IReadOnlyList<LyricsSearchResultModel>?>(Array.Empty<LyricsSearchResultModel>());
        var amllTask = settings.AmllLyricsEnabled
            ? lookup.Run("AMLL", async ct => await _amll.SearchManualAsync(text, ct))
            : Task.FromResult<IReadOnlyList<LyricsSearchResultModel>?>(Array.Empty<LyricsSearchResultModel>());

        var groups = await Task.WhenAll(lrclibTask, qqTask, neteaseTask, kugouTask, gdStudioTask, amllTask);
        cancellationToken.ThrowIfCancellationRequested();

        var amll = groups[5] ?? [];
        var others = ScoreResults(groups.Take(5).SelectMany(g => g ?? []), lookupTrack, text).Take(Math.Max(0, 20 - amll.Count));
        var results = ScoreResults(others.Concat(amll), lookupTrack, text).ToList();
        if (results.Count == 0 && lookup.Incomplete) throw new HttpRequestException("歌词源暂不可用，请稍后重试");
        return results;
    }

    public async Task<LyricsDocumentModel> LoadSearchResultAsync(
        TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LyricsDocumentModel? document;
        if (result.IsAmll)
        {
            if (!CanQuery) return LyricsDocumentModel.Empty(OnlineSource);
            using var lookup = new Lookup(SourceBudget, cancellationToken);
            lookup.Start();
            document = await lookup.Run("AMLL", ct => _amll.GetByIdAsync(result.Id, ct));
        }
        else document = ParseResult(track, result);
        cancellationToken.ThrowIfCancellationRequested();
        if (document == null || document.IsEmpty) return LyricsDocumentModel.Empty(OnlineSource);
        document = document with { SelectionKind = LyricsSelectionKind.Manual };
        await SaveCacheAsync(track, document, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await SetPreferredSourceAsync(track, OnlineSource);
        return document;
    }

    private static LyricsDocumentModel? SelectBestParsedResult(
        TrackModel track,
        IEnumerable<LyricsSearchResultModel> candidates)
    {
        var best = LyricsDocumentModel.Empty(OnlineSource);
        foreach (var candidate in candidates)
        {
            best = Better(best, ParseResult(track, candidate));
        }

        return best.IsEmpty ? null : best;
    }

    private static LyricsDocumentModel? ParseResult(TrackModel track, LyricsSearchResultModel? result)
    {
        if (result == null) return null;
        var raw = string.IsNullOrWhiteSpace(result.SyncedLyrics) ? result.PlainLyrics : result.SyncedLyrics;
        if (string.IsNullOrWhiteSpace(raw)) return null;

        LyricsDocumentModel doc;
        if (raw.TrimStart().StartsWith('<') && raw.Contains("http://www.w3.org/ns/ttml", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                doc = AmllTtmlParser.Parse(raw, result.Provider);
            }
            catch
            {
                return null;
            }
        }
        else
        {
            doc = LyricsParser.Parse(
                raw,
                track.DurationSeconds > 0 ? track.DurationSeconds : result.DurationSeconds,
                OnlineSource,
                result.Provider);
        }

        if (doc.IsEmpty) return null;

        if (!string.IsNullOrWhiteSpace(result.TranslationLyrics))
        {
            var transDoc = LyricsParser.Parse(
                result.TranslationLyrics,
                track.DurationSeconds > 0 ? track.DurationSeconds : result.DurationSeconds,
                OnlineSource,
                result.Provider);
            if (!transDoc.IsEmpty)
            {
                var merged = AttachTranslationsByTimestamp(doc.Lines, transDoc.Lines, DefaultTranslationToleranceSeconds);
                doc = doc with { Lines = merged };
            }
        }

        return doc;
    }

    public async Task<LyricsDocumentModel?> TryLoadWordSyncedLyricsDocumentAsync(
        TrackModel track, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var canPreferLocal = !track.IsRemote || NavidromeTrackIdentity.IsNavidromeTrack(track);
        if (!CanQuery || (canPreferLocal && _settingsService.Current.PreferredLyricsSources?.TryGetValue(
                GetTrackKey(track), out var source) == true && source == LocalSource)) return null;
        var cached = await LoadCacheAsync(track, cancellationToken);
        if (cached.SelectionKind == LyricsSelectionKind.Manual) return null;
        if (cached.HasTimedSegments) return cached;
        var doc = await ResolveAsync(track, cached, cancellationToken);
        if (!doc.HasTimedSegments) return null;
        await SaveCacheAsync(track, doc, cancellationToken);
        return doc;
    }

    private sealed record PendingSource(string Provider, bool IsTranslator, Task<LyricsDocumentModel?> Task);

    private async Task<LyricsDocumentModel> ResolveAsync(
        TrackModel track,
        LyricsDocumentModel best,
        CancellationToken token,
        bool includeNavidromeServer = false)
    {
        var settings = _settingsService.Current;
        using var lookup = new Lookup(SourceBudget, token);
        lookup.Start();

        var direct = GetNeteaseCandidate(track);
        var qqMid = AmllLyricsClient.ExtractQqMid(track);
        var cleanArtist = ItunesCatalogService.CleanMetadata(track.Artist);
        var cleanAlbum = ItunesCatalogService.CleanMetadata(track.Album);
        var lookupTrack = track with
        {
            Title = AmllLyricsClient.Title(track),
            Artist = cleanArtist,
            Album = cleanAlbum
        };
        var query = string.Join(" ", new[] { lookupTrack.Title, lookupTrack.Artist }.Where(v => !string.IsNullOrWhiteSpace(v)));
        var pending = new List<PendingSource>();
        var confirmedInstrumental = false;

        if (includeNavidromeServer && _navidromeService is not null)
        {
            pending.Add(new PendingSource(
                NavidromeTrackIdentity.ProviderKey,
                IsTranslator: false,
                lookup.Run(NavidromeTrackIdentity.ProviderKey, ct => LoadNavidromeServerLyricsNullableAsync(track, ct))));
        }

        track = lookupTrack;

        if (settings.NetEaseLyricsEnabled)
        {
            var neteaseTask = lookup.Run("netease", async ct =>
            {
                if (direct != null)
                {
                    var outcome = await FetchNeteaseLyricsOutcomeAsync(direct, ct);
                    if (outcome.IsInstrumental) Volatile.Write(ref confirmedInstrumental, true);
                    return ParseResult(track, outcome.Result);
                }

                var results = await SearchNeteaseLyricsAsync(track, query, ct, exactOnly: true);
                return SelectBestParsedResult(track, ScoreResults(results, track, query));
            });
            if (neteaseTask.IsCompletedSuccessfully
                && neteaseTask.Result is { HasTimedSegments: true } directHit
                && !NeedsChineseTranslationBackfill(directHit.Lines))
            {
                return directHit;
            }

            pending.Add(new PendingSource("netease", IsTranslator: true, neteaseTask));
        }

        if (settings.AmllLyricsEnabled)
        {
            var entryId = best.Provider == "AMLL" ? best.EntryId : null;
            pending.Add(new PendingSource(
                "AMLL",
                IsTranslator: false,
                lookup.Run("AMLL", ct => _amll.FindAsync(track, direct?.Id, entryId, ct, _itunes))));
            pending.Add(new PendingSource(
                "AMLL-static",
                IsTranslator: false,
                lookup.Run("AMLL-static", ct => _communityTtml.FindAmllStaticAsync(track, direct?.Id, qqMid, null, ct))));
        }

        if (settings.LunaBeatLyricsEnabled)
        {
            pending.Add(new PendingSource(
                "LunaBeat",
                IsTranslator: false,
                lookup.Run("LunaBeat", ct => _communityTtml.FindLunaBeatAsync(track, null, ct))));
        }

        if (settings.ZennmnLyricsEnabled)
        {
            pending.Add(new PendingSource(
                "Zennmn",
                IsTranslator: false,
                lookup.Run("Zennmn", ct => _communityTtml.FindZennmnAsync(track, null, ct))));
        }

        if (settings.QqLyricsEnabled)
        {
            pending.Add(new PendingSource(
                "qq",
                IsTranslator: true,
                lookup.Run("qq", async ct =>
                {
                    var results = await SearchQqLyricsAsync(track, query, ct, exactOnly: true);
                    return SelectBestParsedResult(track, results);
                })));
        }

        var hasImmediateWordHit = pending.Any(p => p.Task.IsCompletedSuccessfully && p.Task.Result?.HasTimedSegments == true);
        if (!hasImmediateWordHit)
        {
            if (settings.KugouLyricsEnabled)
            {
                pending.Add(new PendingSource(
                    "kugou",
                    IsTranslator: false,
                    lookup.Run("kugou", async ct =>
                    {
                        var results = await SearchKugouLyricsAsync(track, query, ct, exactOnly: true);
                        return SelectBestParsedResult(track, results);
                    })));
            }

            if (settings.LrcLibLyricsEnabled)
            {
                bool MatchesLrclib(LyricsSearchResultModel r) =>
                    IsExactOrCoreMatch(track.Title, track.Album, r.TrackName, track.Artist, r.ArtistName)
                    && (r.DurationSeconds <= 0 || track.DurationSeconds <= 0 || Math.Abs(r.DurationSeconds - track.DurationSeconds) <= 10);

                pending.Add(new PendingSource(
                    "lrclib",
                    IsTranslator: false,
                    lookup.Run("lrclib", async ct =>
                    {
                        var r = await RequestExactAsync(track, ct);
                        return r != null && MatchesLrclib(r) ? ParseResult(track, r) : null;
                    })));
                pending.Add(new PendingSource(
                    "lrclib",
                    IsTranslator: false,
                    lookup.Run("lrclib", async ct => SelectBestParsedResult(track,
                        ScoreResults((await RequestSearchAsync(query, ct)).Where(MatchesLrclib), track, query)))));
            }
        }

        IReadOnlyList<LyricLineModel>? bestChineseTranslations = null;

        void CaptureTranslations(LyricsDocumentModel? doc)
        {
            if (doc is null || doc.IsEmpty) return;
            var extracted = ExtractChineseTranslationLines(doc.Lines);
            if (extracted.Count > 0 && (bestChineseTranslations is null || extracted.Count > bestChineseTranslations.Count))
            {
                bestChineseTranslations = extracted;
            }
        }

        while (pending.Count > 0)
        {
            var finishedTask = await Task.WhenAny(pending.Select(p => p.Task));
            var finishedIndex = pending.FindIndex(p => ReferenceEquals(p.Task, finishedTask));
            if (finishedIndex >= 0) pending.RemoveAt(finishedIndex);

            token.ThrowIfCancellationRequested();
            var doc = await finishedTask;
            CaptureTranslations(doc);
            best = Better(best, doc);

            if (LyricsTextMatcher.IsRichWordHit(best))
            {
                break;
            }
        }

        // O(L+T) Monotonic Chinese Translation Backfill (±1.35s) with bounded <= 1.2s grace for in-flight NetEase/QQ tasks.
        if (best.HasTimedSegments && NeedsChineseTranslationBackfill(best.Lines))
        {
            if (bestChineseTranslations is { Count: > 0 })
            {
                best = best with
                {
                    Lines = AttachTranslationsByTimestamp(best.Lines, bestChineseTranslations, DefaultTranslationToleranceSeconds)
                };
            }

            if (NeedsChineseTranslationBackfill(best.Lines))
            {
                var remainingTranslators = pending.Where(p => p.IsTranslator).Select(p => p.Task).ToList();
                if (remainingTranslators.Count > 0 && TranslationBackfillGrace > TimeSpan.Zero)
                {
                    using var graceCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var graceTimer = Task.Delay(TranslationBackfillGrace, graceCts.Token);

                    while (remainingTranslators.Count > 0)
                    {
                        var waitList = new List<Task>(remainingTranslators.Count + 1);
                        waitList.AddRange(remainingTranslators);
                        waitList.Add(graceTimer);

                        var done = await Task.WhenAny(waitList);
                        token.ThrowIfCancellationRequested();
                        if (ReferenceEquals(done, graceTimer))
                        {
                            break;
                        }

                        var translatorTask = (Task<LyricsDocumentModel?>)done;
                        remainingTranslators.Remove(translatorTask);
                        var extraDoc = await translatorTask;
                        CaptureTranslations(extraDoc);
                        if (bestChineseTranslations is { Count: > 0 })
                        {
                            var merged = AttachTranslationsByTimestamp(
                                best.Lines,
                                bestChineseTranslations,
                                DefaultTranslationToleranceSeconds);
                            if (merged.Any(l => l.HasTranslation))
                            {
                                best = best with { Lines = merged };
                                break;
                            }
                        }
                    }

                    await graceCts.CancelAsync();
                }
            }
        }

        // GDStudio is demoted strictly to fallback-only when primary sources returned no synced lyrics and track is not instrumental.
        if ((!best.IsSynced || best.IsEmpty)
            && !Volatile.Read(ref confirmedInstrumental)
            && settings.GdStudioLyricsEnabled
            && !IsGdStudioLyricsThrottled()
            && !string.IsNullOrWhiteSpace(query))
        {
            var gdDoc = await lookup.Run("gdstudio", async ct =>
            {
                var results = await SearchGdStudioLyricsAsync(track, query, ct, exactOnly: true);
                return SelectBestParsedResult(track, results);
            });
            best = Better(best, gdDoc);
        }

        return best with { WordLookupAttempted = true, LookupIncomplete = lookup.Incomplete };
    }

    internal static bool NeedsChineseTranslationBackfill(IReadOnlyList<LyricLineModel> lines)
    {
        if (lines.Count == 0 || lines.Any(line => line.HasTranslation))
        {
            return false;
        }

        var hanCount = 0;
        var letterCount = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var text = lines[i].Text;
            for (var j = 0; j < text.Length; j++)
            {
                var ch = text[j];
                if (IsHanChar(ch))
                {
                    hanCount++;
                    letterCount++;
                }
                else if (char.IsLetter(ch))
                {
                    letterCount++;
                }
            }
        }

        var foreignChars = letterCount - hanCount;
        if (foreignChars < 24 || letterCount == 0)
        {
            return false;
        }

        return (double)hanCount / letterCount < 0.25;
    }

    /// <summary>
    /// O(L + T) monotonic two-pointer alignment attaching translation lines onto sorted primary lyric lines
    /// within ±<paramref name="toleranceSeconds"/> (default ±1.35s). Never overwrites existing translations.
    /// </summary>
    internal static IReadOnlyList<LyricLineModel> AttachTranslationsByTimestamp(
        IReadOnlyList<LyricLineModel> lines,
        IReadOnlyList<LyricLineModel> translations,
        double toleranceSeconds = DefaultTranslationToleranceSeconds)
    {
        if (lines.Count == 0 || translations.Count == 0)
        {
            return lines;
        }

        var validTrans = new List<(double TimeSeconds, string Text)>(translations.Count);
        for (var i = 0; i < translations.Count; i++)
        {
            var row = translations[i];
            var cleaned = row.Text.Trim();
            if (cleaned.Length == 0 || IsQqTranslationNoise(cleaned))
            {
                continue;
            }

            validTrans.Add((row.TimeSeconds, cleaned));
        }

        if (validTrans.Count == 0)
        {
            return lines;
        }

        validTrans.Sort((left, right) => left.TimeSeconds.CompareTo(right.TimeSeconds));

        var cursor = 0;
        var minCursor = 0;
        var count = validTrans.Count;
        var merged = new List<LyricLineModel>(lines.Count);

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.HasTranslation || minCursor >= count)
            {
                merged.Add(line);
                continue;
            }

            if (cursor < minCursor)
            {
                cursor = minCursor;
            }

            while (cursor + 1 < count && validTrans[cursor + 1].TimeSeconds <= line.TimeSeconds)
            {
                cursor++;
            }

            var bestIdx = -1;
            var bestDelta = double.MaxValue;
            var maxCandidate = Math.Min(cursor + 1, count - 1);
            for (var c = Math.Max(cursor, minCursor); c <= maxCandidate; c++)
            {
                var delta = Math.Abs(validTrans[c].TimeSeconds - line.TimeSeconds);
                if (delta > toleranceSeconds)
                {
                    continue;
                }

                // Lookahead: do not steal a translation that clearly aligns closer to the next untranslated line.
                if (i + 1 < lines.Count
                    && !lines[i + 1].HasTranslation
                    && Math.Abs(validTrans[c].TimeSeconds - lines[i + 1].TimeSeconds) < delta)
                {
                    continue;
                }

                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    bestIdx = c;
                }
            }

            if (bestIdx >= 0)
            {
                var transText = validTrans[bestIdx].Text;
                if (!string.Equals(transText, line.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    merged.Add(line with { Translation = transText });
                    minCursor = bestIdx + 1;
                    continue;
                }
            }

            merged.Add(line);
        }

        return merged;
    }

    private static IReadOnlyList<LyricLineModel> ExtractChineseTranslationLines(IReadOnlyList<LyricLineModel> lines)
    {
        var extracted = new List<LyricLineModel>();
        var containsHan = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var trans = line.Translation?.Trim();
            if (string.IsNullOrEmpty(trans) || IsQqTranslationNoise(trans))
            {
                continue;
            }

            if (!containsHan && ContainsHan(trans))
            {
                containsHan = true;
            }

            extracted.Add(new LyricLineModel(line.TimeSeconds, line.TimeLabel, trans));
        }

        return containsHan ? extracted : Array.Empty<LyricLineModel>();
    }

    private static bool IsHanChar(char ch) => ch is >= '\u4E00' and <= '\u9FFF';

    private static bool ContainsHan(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (IsHanChar(text[i])) return true;
        }

        return false;
    }

    internal static bool IsExactIdentity(string expected, string actual)
    {
        var expectedKey = NormalizeSearchText(expected);
        var actualKey = NormalizeSearchText(actual);
        return expectedKey.Length > 0 && expectedKey == actualKey;
    }

    internal static bool IsMatchingArtist(string expected, string actual)
    {
        if (IsExactIdentity(expected, actual))
        {
            return true;
        }

        var expectedArtists = SplitArtists(expected);
        var actualArtists = SplitArtists(actual);
        return expectedArtists.Count > 0
            && actualArtists.Count > 0
            && expectedArtists.SetEquals(actualArtists);
    }

    private static bool IsExactOrCoreMatch(
        string trackTitle,
        string trackAlbum,
        string candidateTitle,
        string trackArtist,
        string candidateArtist,
        string candidateAlbum = "")
    {
        var exactTitle = IsExactIdentity(trackTitle, candidateTitle);
        if (!exactTitle)
        {
            if (string.IsNullOrWhiteSpace(trackArtist))
            {
                return false;
            }

            var targetCore = LyricsTextMatcher.NormalizeKey(trackTitle);
            var candCore = LyricsTextMatcher.NormalizeKey(candidateTitle);
            if (targetCore.Length == 0 || targetCore != candCore)
            {
                return false;
            }
        }

        if (!LyricsTextMatcher.ExtractVersionTags(trackTitle).SetEquals(LyricsTextMatcher.ExtractVersionTags(candidateTitle))
            || LyricsTextMatcher.HasMismatchedEditionTag(trackTitle, trackAlbum, $"{candidateTitle} {candidateAlbum}"))
        {
            return false;
        }

        if (!LyricsTextMatcher.IsCoverOrTributeNoise(trackTitle, trackAlbum)
            && LyricsTextMatcher.IsCoverOrTributeNoise(candidateTitle, candidateAlbum, candidateArtist))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(trackArtist))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(candidateArtist)
            && IsCompatibleArtistEntity(trackArtist, candidateArtist);
    }

    internal static bool IsCompatibleArtistEntity(string expected, string actual)
    {
        if (IsMatchingArtist(expected, actual))
        {
            return true;
        }

        var expectedAliases = ExpandArtistEntityAliases(expected);
        var actualAliases = ExpandArtistEntityAliases(actual);
        return expectedAliases.Count > 0
            && actualAliases.Count > 0
            && expectedAliases.Overlaps(actualAliases);
    }

    private static HashSet<string> ExpandArtistEntityAliases(string value)
    {
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(value))
        {
            return aliases;
        }

        var simplified = ChineseScriptNormalizer.NormalizeNfkcSimplified(value);
        var normalized = Regex.Replace(
            simplified,
            @"\b(?:feat(?:uring)?|ft|with)\.?\b",
            "&",
            RegexOptions.IgnoreCase);
        foreach (var rawPart in normalized.Split(new[] { '&', '/', '\\', ',', '，', '、', ';', '；', '·', '~', '～' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var part = rawPart.Trim();
            if (part.Length == 0) continue;

            var full = NormalizeSearchText(part);
            if (full.Length > 0) aliases.Add(full);

            var stripped = Regex.Replace(part, @"\([^()]*\)|\[[^\[\]]*\]|（[^（）]*）|【[^【】]*】", " ").Trim();
            if (stripped.Length > 0 && !string.Equals(stripped, part, StringComparison.Ordinal))
            {
                var normStripped = NormalizeSearchText(stripped);
                if (normStripped.Length > 0) aliases.Add(normStripped);

                foreach (Match bracket in Regex.Matches(part, @"\(([^()]+)\)|\[([^\[\]]+)\]|（([^（）]+)）|【([^【】]+)】"))
                {
                    var inner = bracket.Groups[1].Success ? bracket.Groups[1].Value
                        : bracket.Groups[2].Success ? bracket.Groups[2].Value
                        : bracket.Groups[3].Success ? bracket.Groups[3].Value
                        : bracket.Groups[4].Value;
                    var normInner = NormalizeSearchText(inner);
                    if (normInner.Length > 0) aliases.Add(normInner);
                }
            }

            if (ChineseScriptNormalizer.ContainsCjk(part))
            {
                var cjk = new StringBuilder();
                var latin = new StringBuilder();
                foreach (var ch in part)
                {
                    if (ch is (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF') or (>= '\uAC00' and <= '\uD7AF'))
                    {
                        cjk.Append(ch);
                    }
                    else if (char.IsAsciiLetterOrDigit(ch))
                    {
                        latin.Append(char.ToLowerInvariant(ch));
                    }
                }

                if (cjk.Length >= 2 && latin.Length >= 2)
                {
                    aliases.Add(cjk.ToString());
                    aliases.Add(latin.ToString());
                }
            }
        }

        return aliases;
    }

    private static HashSet<string> SplitArtists(string value)
    {
        var normalized = Regex.Replace(
            ChineseScriptNormalizer.NormalizeNfkcSimplified(value),
            @"\b(?:feat(?:uring)?|ft)\.?\b",
            "&",
            RegexOptions.IgnoreCase);
        return normalized
            .Split(new[] { '&', '/', '\\', ',', '，', '、', ';', '；', '·' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeSearchText)
            .Where(item => item.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
    }

    public string GetPreferredSource(TrackModel track)
    {
        var isNavidrome = NavidromeTrackIdentity.IsNavidromeTrack(track);
        if (track.IsRemote && !isNavidrome)
        {
            return OnlineSource;
        }

        var key = GetTrackKey(track);
        var sources = _settingsService.Current.PreferredLyricsSources;
        return sources is not null && sources.TryGetValue(key, out var source)
            ? NormalizeSource(source)
            : isNavidrome ? OnlineSource : LocalSource;
    }

    public double GetOffsetSeconds(TrackModel track)
    {
        var key = GetTrackKey(track);
        var offsets = _settingsService.Current.LyricsOffsets;
        return offsets is not null && offsets.TryGetValue(key, out var offset) ? offset : 0;
    }

    public Task SetPreferredSourceAsync(TrackModel track, string source)
    {
        var key = GetTrackKey(track);
        var isNonNavidromeRemote = track.IsRemote && !NavidromeTrackIdentity.IsNavidromeTrack(track);
        var sources = new Dictionary<string, string>(
            _settingsService.Current.PreferredLyricsSources ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase)
        {
            [key] = isNonNavidromeRemote ? OnlineSource : NormalizeSource(source)
        };
        return _settingsService.SaveAsync(_settingsService.Current with { PreferredLyricsSources = sources });
    }

    public Task SetOffsetSecondsAsync(TrackModel track, double seconds)
    {
        var key = GetTrackKey(track);
        var rounded = Math.Round(seconds * 10, MidpointRounding.AwayFromZero) / 10d;
        var offsets = new Dictionary<string, double>(
            _settingsService.Current.LyricsOffsets ?? new Dictionary<string, double>(),
            StringComparer.OrdinalIgnoreCase);
        if (Math.Abs(rounded) < 0.001)
        {
            offsets.Remove(key);
        }
        else
        {
            offsets[key] = rounded;
        }

        return _settingsService.SaveAsync(_settingsService.Current with { LyricsOffsets = offsets });
    }

    private async Task<LyricsDocumentModel?> LoadNavidromeServerLyricsNullableAsync(
        TrackModel track,
        CancellationToken cancellationToken)
    {
        var document = await LoadNavidromeServerLyricsAsync(track, cancellationToken);
        return document.IsEmpty ? null : document;
    }

    private async Task<LyricsDocumentModel> LoadNavidromeServerLyricsAsync(
        TrackModel track,
        CancellationToken cancellationToken)
    {
        if (_navidromeService is null
            || !NavidromeTrackIdentity.TryParseTrackPath(track.Path, out var serverId, out var songId))
        {
            return LyricsDocumentModel.Empty(LocalSource);
        }

        try
        {
            var cleanArtist = ItunesCatalogService.CleanMetadata(track.Artist);
            var raw = await _navidromeService.TryGetServerLyricsAsync(
                serverId,
                songId,
                cleanArtist.Length > 0 ? cleanArtist : null,
                track.Title,
                cancellationToken);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return LyricsDocumentModel.Empty(LocalSource);
            }

            var document = LyricsParser.Parse(
                raw,
                track.DurationSeconds,
                LocalSource,
                NavidromeTrackIdentity.ProviderKey);
            if (!document.IsEmpty)
            {
                StartupLog.Write($"lyrics.navidrome.server: lines={document.Lines.Count}, synced={document.IsSynced}");
            }

            return document;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            StartupLog.Write($"lyrics.navidrome.server.failed: {OnlineProviderLogSanitizer.Describe(exception)}");
            return LyricsDocumentModel.Empty(LocalSource);
        }
    }

    private async Task<LyricsDocumentModel> LoadLocalLyricsAsync(
        TrackModel track,
        CancellationToken cancellationToken)
    {
        if (track.IsRemote || string.IsNullOrWhiteSpace(track.Path) || !File.Exists(track.Path))
        {
            return LyricsDocumentModel.Empty(LocalSource);
        }

        var sidecar = await ReadSidecarLyricsAsync(track.Path, cancellationToken);
        if (!string.IsNullOrWhiteSpace(sidecar))
        {
            var document = LyricsParser.Parse(sidecar, track.DurationSeconds, LocalSource, "sidecar");
            if (!document.IsEmpty)
            {
                StartupLog.Write($"lyrics.local.sidecar: lines={document.Lines.Count}");
                return document;
            }
        }

        var embedded = ReadEmbeddedLyrics(track.Path);
        if (!string.IsNullOrWhiteSpace(embedded))
        {
            var document = LyricsParser.Parse(embedded, track.DurationSeconds, LocalSource, "embedded");
            if (!document.IsEmpty)
            {
                StartupLog.Write($"lyrics.local.embedded: lines={document.Lines.Count}");
                return document;
            }
        }

        return LyricsDocumentModel.Empty(LocalSource);
    }

    private static NeteaseSongCandidate? GetNeteaseCandidate(TrackModel track)
    {
        if (!track.Provider.Equals("netease", StringComparison.OrdinalIgnoreCase)) return null;
        var id = track.OnlineProviderTrackId;
        if (string.IsNullOrWhiteSpace(id))
        {
            foreach (var value in new[] { track.OnlineCandidateKey, track.Id, track.Path })
            {
                if (value is null) continue;
                var match = Regex.Match(value, @"^(?:netease:|online://netease/)(\d+)$", RegexOptions.IgnoreCase);
                if (match.Success) { id = match.Groups[1].Value; break; }
            }
        }
        return string.IsNullOrWhiteSpace(id) || !id.All(char.IsAsciiDigit) ? null
            : new NeteaseSongCandidate(id, track.Title, track.Artist, track.Album, track.DurationSeconds);
    }

    private async Task<IReadOnlyList<LyricsSearchResultModel>> SearchNeteaseLyricsAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken,
        bool exactOnly = false)
    {
        using var search = await RequestJsonAsync(
            "music.163.com",
            "/api/cloudsearch/pc",
            new Dictionary<string, string>
            {
                ["s"] = query,
                ["type"] = "1",
                ["limit"] = "30",
                ["offset"] = "0"
            },
            cancellationToken);
        if (search is null
            || search.RootElement.ValueKind != JsonValueKind.Object
            || !search.RootElement.TryGetProperty("result", out var result)
            || result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("songs", out var songs)
            || songs.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<LyricsSearchResultModel>();
        }

        var candidates = songs.EnumerateArray()
            .Take(30)
            .Select(ReadNeteaseCandidate)
            .Where(candidate => candidate is not null)
            .Cast<NeteaseSongCandidate>()
            .Where(candidate => !exactOnly || (
                IsExactOrCoreMatch(track.Title, track.Album, candidate.Title, track.Artist, candidate.Artist, candidate.Album)
                && (track.DurationSeconds <= 0 || candidate.DurationSeconds <= 0
                    || Math.Abs(track.DurationSeconds - candidate.DurationSeconds) <= 10)))
            .OrderByDescending(candidate =>
                MatchScore(track.Title, candidate.Title, 50, 24)
                + MatchScore(track.Artist, candidate.Artist, 35, 16)
                + MatchScore(track.Album, candidate.Album, 12, 0))
            .Take(8)
            .ToList();
        if (candidates.Count == 0)
        {
            return Array.Empty<LyricsSearchResultModel>();
        }

        return await CollectCandidatesAsync(candidates.DistinctBy(c => c.Id), FetchNeteaseLyricsAsync, exactOnly, cancellationToken);
    }

    private static async Task<IReadOnlyList<LyricsSearchResultModel>> CollectCandidatesAsync<T>(
        IEnumerable<T> candidates, Func<T, CancellationToken, Task<LyricsSearchResultModel?>> fetch,
        bool automatic, CancellationToken token)
    {
        using var race = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = candidates.Select(c => fetch(c, race.Token)).ToList();
        var results = new List<LyricsSearchResultModel>();
        Exception? failure = null;
        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending);
            pending.Remove(completed);
            try
            {
                if (await completed is not { } result) continue;
                if (automatic && result.LyricsKind == LyricsSyncKind.WordSynced)
                {
                    var doc = LyricsParser.Parse(result.SyncedLyrics ?? "");
                    if (LyricsTextMatcher.IsRichWordHit(doc))
                    {
                        race.Cancel();
                        foreach (var other in pending) _ = ObserveAsync(other);
                        return [result];
                    }
                }

                results.Add(result);
            }
            catch (Exception ex) { failure = ex; }
        }
        token.ThrowIfCancellationRequested();
        if (results.Count == 0 && failure != null) throw failure;
        return results;
    }

    private readonly record struct NeteaseFetchOutcome(LyricsSearchResultModel? Result, bool IsInstrumental);

    private async Task<LyricsSearchResultModel?> FetchNeteaseLyricsAsync(
        NeteaseSongCandidate candidate,
        CancellationToken cancellationToken)
    {
        var outcome = await FetchNeteaseLyricsOutcomeAsync(candidate, cancellationToken);
        return outcome.Result;
    }

    private async Task<NeteaseFetchOutcome> FetchNeteaseLyricsOutcomeAsync(
        NeteaseSongCandidate candidate,
        CancellationToken cancellationToken)
    {
        Exception? v1Error = null;
        try
        {
            using var document = await RequestJsonAsync(
                "music.163.com",
                "/api/song/lyric/v1",
                new Dictionary<string, string>
                {
                    ["id"] = candidate.Id,
                    ["cp"] = "false",
                    ["tv"] = "-1",
                    ["lv"] = "-1",
                    ["rv"] = "-1",
                    ["kv"] = "-1",
                    ["yv"] = "-1",
                    ["ytv"] = "-1",
                    ["yrv"] = "-1"
                },
                cancellationToken);
            if (document is not null && document.RootElement.ValueKind == JsonValueKind.Object)
            {
                var v1Outcome = ParseNeteaseLyricDocument(document.RootElement, candidate);
                if (v1Outcome.Result is not null || v1Outcome.IsInstrumental)
                {
                    return v1Outcome;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TimeoutException or InvalidDataException)
        {
            v1Error = ex;
        }

        // Fallback to classic /api/song/lyric?os=pc when /v1 returns empty or errors.
        try
        {
            using var fallbackDoc = await RequestJsonAsync(
                "music.163.com",
                "/api/song/lyric",
                new Dictionary<string, string>
                {
                    ["os"] = "pc",
                    ["id"] = candidate.Id,
                    ["lv"] = "-1",
                    ["kv"] = "-1",
                    ["tv"] = "-1",
                    ["yv"] = "-1",
                    ["rv"] = "-1"
                },
                cancellationToken);
            if (fallbackDoc is not null && fallbackDoc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var fallbackOutcome = ParseNeteaseLyricDocument(fallbackDoc.RootElement, candidate);
                if (fallbackOutcome.Result is not null || fallbackOutcome.IsInstrumental)
                {
                    return fallbackOutcome;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TimeoutException or InvalidDataException)
        {
            v1Error ??= ex;
        }

        if (v1Error is not null)
        {
            throw v1Error;
        }

        return default;
    }

    private static NeteaseFetchOutcome ParseNeteaseLyricDocument(JsonElement root, NeteaseSongCandidate candidate)
    {
        string? ReadLyric(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Object
            ? ReadString(value, "lyric")
            : null;

        var rawYrc = StripNeteaseJsonCreditLines(ReadLyric("yrc"));
        var rawLrc = StripNeteaseJsonCreditLines(ReadLyric("lrc"));
        var rawYtlrc = StripNeteaseJsonCreditLines(ReadLyric("ytlrc"));
        var rawTlyric = StripNeteaseJsonCreditLines(ReadLyric("tlyric"));

        if (!string.IsNullOrWhiteSpace(rawYrc))
        {
            var parsedYrc = LyricsParser.Parse(rawYrc, candidate.DurationSeconds, OnlineSource, "netease-yrc");
            if (!parsedYrc.IsEmpty && parsedYrc.HasTimedSegments)
            {
                if (IsInstrumentalLyrics(parsedYrc.Lines))
                {
                    return new NeteaseFetchOutcome(null, IsInstrumental: true);
                }

                string? translationLyrics = null;
                if (!string.IsNullOrWhiteSpace(rawYtlrc))
                {
                    translationLyrics = rawYtlrc;
                }
                else if (!string.IsNullOrWhiteSpace(rawTlyric))
                {
                    var lrcDoc = string.IsNullOrWhiteSpace(rawLrc)
                        ? LyricsDocumentModel.Empty(OnlineSource)
                        : LyricsParser.Parse(rawLrc, candidate.DurationSeconds, OnlineSource, "netease");
                    var tlyricDoc = LyricsParser.Parse(rawTlyric, candidate.DurationSeconds, OnlineSource, "netease");
                    translationLyrics = BridgeNeteaseYrcTranslations(parsedYrc.Lines, lrcDoc.Lines, tlyricDoc.Lines);
                }

                return new NeteaseFetchOutcome(
                    new LyricsSearchResultModel(
                        candidate.Id,
                        candidate.Title,
                        candidate.Artist,
                        candidate.Album,
                        candidate.DurationSeconds,
                        rawYrc,
                        null,
                        "netease-yrc")
                    {
                        TranslationLyrics = translationLyrics
                    },
                    IsInstrumental: false);
            }
        }

        if (!string.IsNullOrWhiteSpace(rawLrc))
        {
            var parsedLrc = LyricsParser.Parse(rawLrc, candidate.DurationSeconds, OnlineSource, "netease");
            if (!parsedLrc.IsEmpty)
            {
                if (IsInstrumentalLyrics(parsedLrc.Lines))
                {
                    return new NeteaseFetchOutcome(null, IsInstrumental: true);
                }

                var translationLyrics = !string.IsNullOrWhiteSpace(rawTlyric)
                    ? rawTlyric
                    : !string.IsNullOrWhiteSpace(rawYtlrc) ? rawYtlrc : null;

                return new NeteaseFetchOutcome(
                    new LyricsSearchResultModel(
                        candidate.Id,
                        candidate.Title,
                        candidate.Artist,
                        candidate.Album,
                        candidate.DurationSeconds,
                        parsedLrc.IsSynced ? rawLrc : null,
                        parsedLrc.IsSynced ? null : rawLrc,
                        "netease")
                    {
                        TranslationLyrics = translationLyrics
                    },
                    IsInstrumental: false);
            }
        }

        if (ReadBool(root, "nolyric"))
        {
            return new NeteaseFetchOutcome(null, IsInstrumental: true);
        }

        return default;
    }

    internal static string StripNeteaseJsonCreditLines(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var builder = new StringBuilder(normalized.Length);
        var first = true;
        foreach (var line in normalized.Split('\n'))
        {
            if (line.TrimStart().StartsWith('{'))
            {
                continue;
            }

            if (!first)
            {
                builder.Append('\n');
            }

            builder.Append(line);
            first = false;
        }

        return builder.ToString().Trim();
    }

    internal static bool IsInstrumentalLyrics(IReadOnlyList<LyricLineModel> lines)
    {
        var nonEmpty = lines
            .Select(line => line.Text.Trim())
            .Where(text => text.Length > 0)
            .ToList();
        if (nonEmpty.Count == 0 || nonEmpty.Count > 3)
        {
            return false;
        }

        return nonEmpty.All(text =>
            text.Contains("纯音乐", StringComparison.Ordinal)
            || text.Contains("请欣赏", StringComparison.Ordinal)
            || text.Equals("Instrumental", StringComparison.OrdinalIgnoreCase)
            || text.Contains("pure music", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Bridges NetEase `tlyric` onto `yrc` lines via `lrc` normalized text matching within ±12s,
    /// followed by O(L+T) monotonic ±1.35s timestamp alignment for any remaining lines.
    /// Returns synthesized LRC-formatted translation text anchored on YRC line timestamps.
    /// </summary>
    internal static string? BridgeNeteaseYrcTranslations(
        IReadOnlyList<LyricLineModel> yrcLines,
        IReadOnlyList<LyricLineModel> lrcLines,
        IReadOnlyList<LyricLineModel> tlyricLines)
    {
        if (yrcLines.Count == 0 || tlyricLines.Count == 0)
        {
            return null;
        }

        var bridged = new LyricLineModel[yrcLines.Count];
        for (var i = 0; i < yrcLines.Count; i++)
        {
            bridged[i] = yrcLines[i];
        }

        if (lrcLines.Count > 0)
        {
            var lrcWithTrans = AttachTranslationsByTimestamp(lrcLines, tlyricLines, DefaultTranslationToleranceSeconds);
            var lrcByNormText = new Dictionary<string, List<(double TimeSeconds, string Translation)>>(StringComparer.Ordinal);
            foreach (var lrcLine in lrcWithTrans)
            {
                if (!lrcLine.HasTranslation) continue;
                var key = LyricsTextMatcher.NormalizeFull(lrcLine.Text);
                if (key.Length == 0) continue;
                if (!lrcByNormText.TryGetValue(key, out var list))
                {
                    list = new List<(double, string)>(2);
                    lrcByNormText[key] = list;
                }

                list.Add((lrcLine.TimeSeconds, lrcLine.Translation!));
            }

            if (lrcByNormText.Count > 0)
            {
                for (var i = 0; i < bridged.Length; i++)
                {
                    var yrcLine = bridged[i];
                    var key = LyricsTextMatcher.NormalizeFull(yrcLine.Text);
                    if (key.Length == 0 || !lrcByNormText.TryGetValue(key, out var candidates)) continue;

                    string? bestTrans = null;
                    var bestDelta = double.MaxValue;
                    for (var c = 0; c < candidates.Count; c++)
                    {
                        var delta = Math.Abs(candidates[c].TimeSeconds - yrcLine.TimeSeconds);
                        if (delta <= NeteaseLrcBridgeWindowSeconds && delta < bestDelta)
                        {
                            bestDelta = delta;
                            bestTrans = candidates[c].Translation;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(bestTrans))
                    {
                        bridged[i] = yrcLine with { Translation = bestTrans };
                    }
                }
            }
        }

        var completed = AttachTranslationsByTimestamp(bridged, tlyricLines, DefaultTranslationToleranceSeconds);
        var sb = new StringBuilder();
        foreach (var line in completed)
        {
            if (!line.HasTranslation) continue;
            var totalMs = (long)Math.Round(Math.Max(0, line.TimeSeconds) * 1000.0);
            var minutes = totalMs / 60_000;
            var seconds = (totalMs % 60_000) / 1000;
            var millis = totalMs % 1000;
            sb.Append(CultureInfo.InvariantCulture, $"[{minutes:00}:{seconds:00}.{millis:000}]{line.Translation}\n");
        }

        return sb.Length > 0 ? sb.ToString() : null;
    }

    private static NeteaseSongCandidate? ReadNeteaseCandidate(JsonElement item)
    {
        var id = item.TryGetProperty("id", out var idValue) ? idValue.ToString() : string.Empty;
        var title = ReadString(item, "name") ?? string.Empty;
        var artists = new List<string>();
        var artistProperty = item.TryGetProperty("artists", out var legacyArtists)
            ? legacyArtists
            : item.TryGetProperty("ar", out var modernArtists) ? modernArtists : default;
        if (artistProperty.ValueKind == JsonValueKind.Array)
        {
            artists.AddRange(artistProperty.EnumerateArray()
                .Select(artist => ReadString(artist, "name") ?? string.Empty)
                .Where(name => name.Length > 0));
        }

        var album = string.Empty;
        if (item.TryGetProperty("album", out var legacyAlbum)
            || item.TryGetProperty("al", out legacyAlbum))
        {
            album = ReadString(legacyAlbum, "name") ?? string.Empty;
        }

        var durationMilliseconds = ReadDouble(item, "duration");
        if (durationMilliseconds <= 0)
        {
            durationMilliseconds = ReadDouble(item, "dt");
        }

        return id.Length == 0 || title.Length == 0 || artists.Count == 0
            ? null
            : new NeteaseSongCandidate(
                id,
                title,
                string.Join(" / ", artists),
                album,
                durationMilliseconds / 1000d);
    }

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task;
        }
        catch
        {
        }
    }

    private async Task<LyricsSearchResultModel?> RequestExactAsync(
        TrackModel track,
        CancellationToken cancellationToken)
    {
        var cleanArtist = ItunesCatalogService.CleanMetadata(track.Artist);
        if (cleanArtist.Length == 0)
        {
            return null;
        }

        var cleanAlbum = ItunesCatalogService.CleanMetadata(track.Album);
        var parameters = new Dictionary<string, string>
        {
            ["track_name"] = track.Title,
            ["artist_name"] = cleanArtist
        };
        if (cleanAlbum.Length > 0)
        {
            parameters["album_name"] = cleanAlbum;
        }

        if (track.DurationSeconds > 0)
        {
            parameters["duration"] = Math.Round(track.DurationSeconds).ToString(CultureInfo.InvariantCulture);
        }

        using var document = await RequestJsonAsync("/api/get", parameters, cancellationToken);
        return document is not null && document.RootElement.ValueKind == JsonValueKind.Object
            ? ReadSearchResult(document.RootElement)
            : null;
    }

    private async Task<IReadOnlyList<LyricsSearchResultModel>> RequestSearchAsync(
        string query,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<LyricsSearchResultModel>();
        }

        using var document = await RequestJsonAsync(
            "/api/search",
            new Dictionary<string, string> { ["q"] = query },
            cancellationToken);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<LyricsSearchResultModel>();
        }

        return document.RootElement.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.Object)
            .Select(ReadSearchResult)
            .Where(item => item is not null)
            .Cast<LyricsSearchResultModel>()
            .ToList();
    }

    private async Task<IReadOnlyList<LyricsSearchResultModel>> SearchQqLyricsAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken, bool exactOnly = false)
    {
        var candidates = await SearchQqCandidatesAsync(query, cancellationToken);
        if (candidates.Count == 0)
        {
            return Array.Empty<LyricsSearchResultModel>();
        }

        var ordered = candidates
            .Where(c => !exactOnly || (
                IsExactOrCoreMatch(track.Title, track.Album, c.Title, track.Artist, c.Artist, c.Album)
                && (track.DurationSeconds <= 0 || c.DurationSeconds <= 0
                    || Math.Abs(track.DurationSeconds - c.DurationSeconds) <= 12)))
            .OrderByDescending(candidate =>
                MatchScore(track.Title, candidate.Title, 50, 24)
                + MatchScore(track.Artist, candidate.Artist, 35, 16)
                + MatchScore(track.Album, candidate.Album, 12, 0))
            .Take(6)
            .ToList();
        var usable = await CollectCandidatesAsync(ordered, FetchQqLyricsAsync, exactOnly, cancellationToken);
        return ScoreResults(usable, track, query).Take(20).ToList();
    }

    private async Task<IReadOnlyList<QqSongCandidate>> SearchQqCandidatesAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var suggestionsTask = SearchQqSuggestionsAsync(query, cancellationToken);
        var searchTask = SearchQqCatalogAsync(query, cancellationToken);
        try { await Task.WhenAll(suggestionsTask, searchTask); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested &&
            (suggestionsTask.IsCompletedSuccessfully && suggestionsTask.Result.Count > 0
             || searchTask.IsCompletedSuccessfully && searchTask.Result.Count > 0))
        {
            // The two QQ catalogues are independent. Keep the usable matches.
        }
        return new[] { searchTask, suggestionsTask }.Where(task => task.IsCompletedSuccessfully)
            .SelectMany(task => task.Result)
            .Where(candidate => candidate.Id.Length > 0
                && candidate.Mid.Length > 0
                && candidate.Title.Length > 0)
            .DistinctBy(candidate => candidate.Mid, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<IReadOnlyList<QqSongCandidate>> SearchQqSuggestionsAsync(
        string query,
        CancellationToken cancellationToken)
    {
        using var document = await RequestJsonAsync(
            "c.y.qq.com",
            "/splcloud/fcgi-bin/smartbox_new.fcg",
            new Dictionary<string, string> { ["key"] = query },
            cancellationToken);
        if (document is null
            || document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("song", out var song)
            || song.ValueKind != JsonValueKind.Object
            || !song.TryGetProperty("itemlist", out var items)
            || items.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<QqSongCandidate>();
        }

        var candidates = new List<QqSongCandidate>();
        foreach (var item in items.EnumerateArray())
        {
            var id = item.TryGetProperty("id", out var idValue)
                ? idValue.ValueKind == JsonValueKind.String ? idValue.GetString() ?? string.Empty : idValue.ToString()
                : string.Empty;
            var mid = ReadString(item, "mid") ?? string.Empty;
            var title = ReadString(item, "name") ?? string.Empty;
            var artist = ReadString(item, "singer") ?? "Unknown artist";
            if (id.Length == 0 || mid.Length == 0 || title.Length == 0)
            {
                continue;
            }

            candidates.Add(new QqSongCandidate(id, mid, title, artist));
        }

        return candidates;
    }

    private async Task<IReadOnlyList<QqSongCandidate>> SearchQqCatalogAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, string>
        {
            ["w"] = query,
            ["format"] = "json",
            ["p"] = "1",
            ["n"] = "12",
            ["cr"] = "1",
            ["new_json"] = "1"
        };

        Exception? lastFailure = null;
        foreach (var host in new[] { "shc6.y.qq.com", "shc.y.qq.com" })
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var document = await RequestJsonAsync(
                    host,
                    "/soso/fcgi-bin/client_search_cp",
                    parameters,
                    cancellationToken,
                    allowJsonpAndGb18030: true);
                if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var root = document.RootElement;
                if (root.TryGetProperty("syncedLyrics", out _) || root.TryGetProperty("plainLyrics", out _))
                {
                    return Array.Empty<QqSongCandidate>();
                }

                if (root.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.Number
                    && codeEl.TryGetInt32(out var qqCode) && qqCode != 0)
                {
                    continue;
                }

                if (!root.TryGetProperty("data", out var data)
                    || data.ValueKind != JsonValueKind.Object
                    || !data.TryGetProperty("song", out var song)
                    || song.ValueKind != JsonValueKind.Object
                    || !song.TryGetProperty("list", out var items)
                    || items.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var candidates = new List<QqSongCandidate>();
                foreach (var item in items.EnumerateArray())
                {
                    var id = ReadIdLike(item, "songid") ?? ReadIdLike(item, "id") ?? string.Empty;
                    var mid = ReadString(item, "songmid") ?? ReadString(item, "mid") ?? string.Empty;
                    var title = ReadString(item, "songname") ?? ReadString(item, "name") ?? ReadString(item, "title") ?? string.Empty;
                    var artists = new List<string>();
                    if (item.TryGetProperty("singer", out var singers) && singers.ValueKind == JsonValueKind.Array)
                    {
                        artists.AddRange(singers.EnumerateArray()
                            .Select(singer => ReadString(singer, "name") ?? string.Empty)
                            .Where(name => name.Length > 0));
                    }

                    var album = string.Empty;
                    if (item.TryGetProperty("album", out var albumObj) && albumObj.ValueKind == JsonValueKind.Object)
                    {
                        album = ReadString(albumObj, "name") ?? string.Empty;
                    }
                    if (album.Length == 0)
                    {
                        album = ReadString(item, "albumname") ?? string.Empty;
                    }

                    var interval = ReadDouble(item, "interval");
                    if (id.Length > 0 && mid.Length > 0 && title.Length > 0)
                    {
                        candidates.Add(new QqSongCandidate(id, mid, title, string.Join(" / ", artists), album, interval));
                    }
                }

                return candidates;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TimeoutException or InvalidDataException)
            {
                lastFailure = ex;
            }
        }

        if (lastFailure is not null)
        {
            throw lastFailure;
        }

        return Array.Empty<QqSongCandidate>();
    }

    private async Task<LyricsSearchResultModel?> FetchQqLyricsAsync(
        QqSongCandidate candidate,
        CancellationToken cancellationToken)
    {
        // A failed QRC endpoint must not disable the legacy QRC and line endpoints.
        Exception? failure = null;
        Func<QqSongCandidate, CancellationToken, Task<LyricsSearchResultModel?>>[] endpoints =
            [FetchQqMusicUQrcLyricsAsync, FetchLegacyQqQrcLyricsAsync, FetchQqLineLyricsAsync];
        foreach (var fetch in endpoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await fetch(candidate, cancellationToken) is { } result) return result;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TimeoutException or InvalidDataException)
            {
                failure = ex;
            }
        }
        if (failure != null) throw failure;
        return null;
    }

    private async Task<LyricsSearchResultModel?> FetchQqMusicUQrcLyricsAsync(
        QqSongCandidate candidate,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(candidate.Id, out var songId))
        {
            return null;
        }

        var payload = new
        {
            comm = new
            {
                ct = 24,
                cv = 0,
                format = "json",
                inCharset = "utf-8",
                outCharset = "utf-8"
            },
            req = new
            {
                module = "music.musichallSong.PlayLyricInfo",
                method = "GetPlayLyricInfo",
                param = new
                {
                    format = "json",
                    crypt = 1,
                    ct = 19,
                    cv = 1873,
                    interval = 0,
                    lrc_t = 0,
                    qrc = 1,
                    qrc_t = 0,
                    roma = 1,
                    roma_t = 0,
                    songID = songId,
                    trans = 1,
                    trans_t = 0,
                    type = -1
                }
            }
        };
        using var document = await RequestJsonPostAsync(
            "u.y.qq.com",
            "/cgi-bin/musicu.fcg",
            payload,
            cancellationToken);
        if (document is null
            || document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("req", out var requestResult)
            || requestResult.ValueKind != JsonValueKind.Object
            || !requestResult.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var encrypted = ReadString(data, "lyric");
        if (string.IsNullOrWhiteSpace(encrypted))
        {
            return null;
        }

        var resolved = HexLyricsPattern.IsMatch(encrypted) && encrypted.Length % 16 == 0
            ? QqQrcDecoder.Decrypt(encrypted)
            : encrypted;
        var parsed = string.IsNullOrWhiteSpace(resolved)
            ? LyricsDocumentModel.Empty(OnlineSource)
            : LyricsParser.Parse(resolved, candidate.DurationSeconds, OnlineSource, "qqmusic-qrc");
        if (parsed.IsEmpty || !parsed.HasTimedSegments)
        {
            return null;
        }

        var rawTrans = DecodeOptionalQqEncryptedField(ReadString(data, "trans"));
        var cleanedTrans = CleanQqTranslationLyrics(rawTrans);

        return new LyricsSearchResultModel(
            candidate.Id,
            candidate.Title,
            candidate.Artist,
            candidate.Album,
            candidate.DurationSeconds,
            resolved,
            null,
            "qqmusic-qrc")
        {
            TranslationLyrics = cleanedTrans
        };
    }

    private async Task<LyricsSearchResultModel?> FetchLegacyQqQrcLyricsAsync(
        QqSongCandidate candidate,
        CancellationToken cancellationToken)
    {
        var response = await RequestTextAsync(
            "c.y.qq.com",
            "/qqmusic/fcgi-bin/lyric_download.fcg",
            new Dictionary<string, string>
            {
                ["version"] = "15",
                ["miniversion"] = "82",
                ["lrctype"] = "4",
                ["musicid"] = candidate.Id
            },
            cancellationToken);
        if (string.IsNullOrWhiteSpace(response))
        {
            return null;
        }

        var match = QqLyricContentPattern.Match(response);
        if (!match.Success)
        {
            return null;
        }

        var content = WebUtility.HtmlDecode(match.Groups["content"].Value).Trim();
        var resolved = DecodeOptionalQqEncryptedField(content);
        if (string.IsNullOrWhiteSpace(resolved)
            || LyricsParser.Parse(resolved, candidate.DurationSeconds, OnlineSource, "qqmusic").IsEmpty)
        {
            return null;
        }

        string? cleanedTrans = null;
        var transMatch = QqTransContentPattern.Match(response);
        if (transMatch.Success)
        {
            var rawTransContent = WebUtility.HtmlDecode(transMatch.Groups["content"].Value).Trim();
            cleanedTrans = CleanQqTranslationLyrics(DecodeOptionalQqEncryptedField(rawTransContent));
        }

        return new LyricsSearchResultModel(
            candidate.Id,
            candidate.Title,
            candidate.Artist,
            candidate.Album,
            candidate.DurationSeconds,
            resolved,
            null,
            "qqmusic")
        {
            TranslationLyrics = cleanedTrans
        };
    }

    private async Task<LyricsSearchResultModel?> FetchQqLineLyricsAsync(
        QqSongCandidate candidate,
        CancellationToken cancellationToken)
    {
        using var document = await RequestJsonAsync(
            "c.y.qq.com",
            "/lyric/fcgi-bin/fcg_query_lyric_new.fcg",
            new Dictionary<string, string>
            {
                ["songmid"] = candidate.Mid,
                ["format"] = "json",
                ["nobase64"] = "1",
                ["trans"] = "1",
                ["g_tk"] = "5381",
                ["loginUin"] = "0",
                ["hostUin"] = "0",
                ["inCharset"] = "utf8",
                ["outCharset"] = "utf-8",
                ["notice"] = "0",
                ["platform"] = "yqq.json",
                ["needNewCode"] = "0"
            },
            cancellationToken,
            allowJsonpAndGb18030: true);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var root = document.RootElement;
        var rawLyric = ReadString(root, "lyric");
        var lyric = string.IsNullOrWhiteSpace(rawLyric) ? null : WebUtility.HtmlDecode(rawLyric);
        if (string.IsNullOrWhiteSpace(lyric))
        {
            var retcode = root.TryGetProperty("retcode", out var rc) && rc.ValueKind == JsonValueKind.Number && rc.TryGetInt32(out var rcVal) ? rcVal : 0;
            var code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var cVal) ? cVal : 0;
            if (retcode != 0 || code != 0)
            {
                throw new HttpRequestException($"QQ lyric provider rejected request (retcode={retcode}, code={code})");
            }

            return null;
        }

        if (LyricsParser.Parse(lyric, candidate.DurationSeconds, OnlineSource, "qqmusic").IsEmpty)
        {
            return null;
        }

        var rawTrans = ReadString(root, "trans");
        var cleanedTrans = CleanQqTranslationLyrics(string.IsNullOrWhiteSpace(rawTrans) ? null : WebUtility.HtmlDecode(rawTrans));

        return new LyricsSearchResultModel(
            candidate.Id,
            candidate.Title,
            candidate.Artist,
            candidate.Album,
            candidate.DurationSeconds,
            lyric,
            null,
            "qqmusic")
        {
            TranslationLyrics = cleanedTrans
        };
    }

    private static string? DecodeOptionalQqEncryptedField(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length % 16 == 0 && HexLyricsPattern.IsMatch(trimmed))
        {
            return QqQrcDecoder.Decrypt(trimmed);
        }

        return trimmed;
    }

    internal static bool IsQqTranslationNoise(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length == 0
            || trimmed == "//"
            || trimmed.Contains("QQ音乐享有本翻译作品的著作权", StringComparison.Ordinal)
            || trimmed.Contains("TME享有本翻译作品的著作权", StringComparison.Ordinal);
    }

    internal static string? CleanQqTranslationLyrics(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var decoded = WebUtility.HtmlDecode(raw)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var sb = new StringBuilder(decoded.Length);
        foreach (var line in decoded.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            var body = LrcTimeTagStripPattern.Replace(trimmed, string.Empty).Trim();
            if (IsQqTranslationNoise(body)) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(trimmed);
        }

        return sb.Length > 0 ? sb.ToString() : null;
    }

    /// <summary>
    /// Tier-1 Kugou Public Plain LRC (`songsearch.kugou.com/song_search_v2` -> `krcs.kugou.com/search` ->
    /// `lyrics.kugou.com/download?fmt=lrc&amp;charset=utf8`, Base64 UTF-8 decode). Zero KRC/Concept keys.
    /// </summary>
    private async Task<IReadOnlyList<LyricsSearchResultModel>> SearchKugouLyricsAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken,
        bool exactOnly = false)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<LyricsSearchResultModel>();
        }

        using var searchDoc = await RequestJsonAsync(
            "songsearch.kugou.com",
            "/song_search_v2",
            new Dictionary<string, string>
            {
                ["keyword"] = query.Length > 100 ? query[..100] : query,
                ["page"] = "1",
                ["pagesize"] = "15",
                ["platform"] = "WebFilter"
            },
            cancellationToken);
        if (searchDoc is null
            || searchDoc.RootElement.ValueKind != JsonValueKind.Object
            || !searchDoc.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("lists", out var lists)
            || lists.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<LyricsSearchResultModel>();
        }

        var candidates = new List<KugouSongCandidate>();
        foreach (var row in lists.EnumerateArray().Take(15))
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var hash = ReadString(row, "FileHash");
            if (string.IsNullOrWhiteSpace(hash)) hash = ReadString(row, "SQFileHash");
            if (string.IsNullOrWhiteSpace(hash) || !KugouHashPattern.IsMatch(hash)) continue;
            var title = ReadString(row, "SongName") ?? string.Empty;
            if (title.Length == 0) continue;
            var artist = ReadString(row, "SingerName") ?? string.Empty;
            var album = ReadString(row, "AlbumName") ?? string.Empty;
            var durationSec = ReadDouble(row, "Duration");
            if (exactOnly)
            {
                if (!IsExactOrCoreMatch(track.Title, track.Album, title, track.Artist, artist, album)) continue;
                if (track.DurationSeconds > 0 && durationSec > 0 && Math.Abs(track.DurationSeconds - durationSec) > 12) continue;
            }

            candidates.Add(new KugouSongCandidate(hash, title, artist, album, durationSec));
        }

        if (candidates.Count == 0)
        {
            return Array.Empty<LyricsSearchResultModel>();
        }

        var ordered = candidates
            .OrderByDescending(c =>
                MatchScore(track.Title, c.Title, 50, 24)
                + MatchScore(track.Artist, c.Artist, 35, 16)
                + MatchScore(track.Album, c.Album, 12, 0))
            .Take(exactOnly ? 2 : 5)
            .ToList();

        var results = new List<LyricsSearchResultModel>();
        foreach (var cand in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var durationMs = cand.DurationSeconds > 0
                ? (long)Math.Round(cand.DurationSeconds * 1000.0)
                : (long)Math.Round(Math.Max(0, track.DurationSeconds) * 1000.0);

            using var krcSearchDoc = await RequestJsonAsync(
                "krcs.kugou.com",
                "/search",
                new Dictionary<string, string>
                {
                    ["ver"] = "1",
                    ["man"] = "yes",
                    ["client"] = "mobi",
                    ["keyword"] = query.Length > 100 ? query[..100] : query,
                    ["duration"] = durationMs.ToString(CultureInfo.InvariantCulture),
                    ["hash"] = cand.Hash
                },
                cancellationToken);
            if (krcSearchDoc is null
                || krcSearchDoc.RootElement.ValueKind != JsonValueKind.Object
                || !krcSearchDoc.RootElement.TryGetProperty("candidates", out var krcCandidates)
                || krcCandidates.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var first = krcCandidates.EnumerateArray().FirstOrDefault();
            if (first.ValueKind != JsonValueKind.Object) continue;
            var lyricId = ReadIdLike(first, "id");
            var accessKey = ReadString(first, "accesskey");
            if (string.IsNullOrWhiteSpace(lyricId)
                || string.IsNullOrWhiteSpace(accessKey)
                || !KugouAccessKeyPattern.IsMatch(accessKey))
            {
                continue;
            }

            using var downloadDoc = await RequestJsonAsync(
                "lyrics.kugou.com",
                "/download",
                new Dictionary<string, string>
                {
                    ["ver"] = "1",
                    ["client"] = "pc",
                    ["id"] = lyricId,
                    ["accesskey"] = accessKey,
                    ["fmt"] = "lrc",
                    ["charset"] = "utf8"
                },
                cancellationToken);
            if (downloadDoc is null || downloadDoc.RootElement.ValueKind != JsonValueKind.Object) continue;

            var decodedLrc = DecodeKugouBase64Lrc(ReadString(downloadDoc.RootElement, "content"));
            if (string.IsNullOrWhiteSpace(decodedLrc)) continue;

            var parsed = LyricsParser.Parse(decodedLrc, cand.DurationSeconds, OnlineSource, KugouProvider);
            if (parsed.IsEmpty) continue;

            var model = new LyricsSearchResultModel(
                $"{cand.Hash}:{lyricId}",
                cand.Title,
                cand.Artist,
                cand.Album,
                cand.DurationSeconds,
                parsed.IsSynced ? decodedLrc : null,
                parsed.IsSynced ? null : decodedLrc,
                KugouProvider);
            results.Add(model);
            if (exactOnly && parsed.IsSynced)
            {
                return results;
            }
        }

        return results;
    }

    internal static string? DecodeKugouBase64Lrc(string? encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded) || encoded.Length > MaxKugouDownloadBytes)
        {
            return null;
        }

        try
        {
            var sanitized = new StringBuilder(encoded.Length);
            foreach (var ch in encoded)
            {
                if (!char.IsWhiteSpace(ch))
                {
                    sanitized.Append(ch);
                }
            }

            var bytes = Convert.FromBase64String(sanitized.ToString());
            if (bytes.Length == 0 || bytes.Length > MaxKugouDownloadBytes)
            {
                return null;
            }

            var text = new UTF8Encoding(false, false).GetString(bytes);
            return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private bool IsGdStudioLyricsThrottled() => _gdStudioGuard.IsDeferred(isPlayback: false);

    private async Task<IReadOnlyList<LyricsSearchResultModel>> SearchGdStudioLyricsAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken,
        bool exactOnly = false)
    {
        if (IsGdStudioLyricsThrottled() || string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<LyricsSearchResultModel>();
        }

        var results = new List<LyricsSearchResultModel>();
        foreach (var source in new[] { "netease", "kuwo" })
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsGdStudioLyricsThrottled()) break;

            using var searchDoc = await RequestJsonAsync(
                "music-api.gdstudio.xyz",
                "/api.php",
                new Dictionary<string, string>
                {
                    ["types"] = "search",
                    ["source"] = source,
                    ["name"] = query.Length > 100 ? query[..100] : query,
                    ["count"] = "8",
                    ["pages"] = "1"
                },
                cancellationToken,
                trackGdStudioThrottle: true);
            if (searchDoc is null || searchDoc.RootElement.ValueKind != JsonValueKind.Array) continue;

            var matched = new List<(string LyricId, string Title, string Artist, string Album)>();
            foreach (var row in searchDoc.RootElement.EnumerateArray().Take(10))
            {
                if (row.ValueKind != JsonValueKind.Object) continue;
                var lyricId = ReadIdLike(row, "lyric_id") ?? ReadIdLike(row, "id");
                var title = ReadString(row, "name") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(lyricId) || title.Length == 0) continue;

                var artist = string.Empty;
                if (row.TryGetProperty("artist", out var artistEl))
                {
                    if (artistEl.ValueKind == JsonValueKind.Array)
                    {
                        artist = string.Join(" / ", artistEl.EnumerateArray()
                            .Where(x => x.ValueKind == JsonValueKind.String)
                            .Select(x => x.GetString()?.Trim() ?? string.Empty)
                            .Where(s => s.Length > 0));
                    }
                    else if (artistEl.ValueKind == JsonValueKind.String)
                    {
                        artist = artistEl.GetString()?.Trim() ?? string.Empty;
                    }
                }

                var album = ReadString(row, "album") ?? string.Empty;
                if (exactOnly && !IsExactOrCoreMatch(track.Title, track.Album, title, track.Artist, artist, album))
                {
                    continue;
                }

                matched.Add((lyricId!, title, artist, album));
            }

            foreach (var cand in matched.Take(exactOnly ? 2 : 3))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsGdStudioLyricsThrottled()) return results;

                using var lyricDoc = await RequestJsonAsync(
                    "music-api.gdstudio.xyz",
                    "/api.php",
                    new Dictionary<string, string>
                    {
                        ["types"] = "lyric",
                        ["source"] = source,
                        ["id"] = cand.LyricId
                    },
                    cancellationToken,
                    trackGdStudioThrottle: true);
                if (lyricDoc is null || lyricDoc.RootElement.ValueKind != JsonValueKind.Object) continue;

                var rawLyric = StripNeteaseJsonCreditLines(ReadString(lyricDoc.RootElement, "lyric"));
                if (string.IsNullOrWhiteSpace(rawLyric)) continue;
                var parsed = LyricsParser.Parse(rawLyric, track.DurationSeconds, OnlineSource, GdStudioProvider);
                if (parsed.IsEmpty || IsInstrumentalLyrics(parsed.Lines)) continue;

                var rawTrans = StripNeteaseJsonCreditLines(ReadString(lyricDoc.RootElement, "tlyric"));
                var model = new LyricsSearchResultModel(
                    $"{source}:{cand.LyricId}",
                    cand.Title,
                    cand.Artist,
                    cand.Album,
                    track.DurationSeconds,
                    parsed.IsSynced ? rawLyric : null,
                    parsed.IsSynced ? null : rawLyric,
                    GdStudioProvider)
                {
                    TranslationLyrics = string.IsNullOrWhiteSpace(rawTrans) ? null : rawTrans
                };
                results.Add(model);
                if (exactOnly && parsed.IsSynced)
                {
                    return results;
                }
            }
        }

        return results;
    }

    private async Task<JsonDocument?> RequestJsonAsync(
        string path,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        return await RequestJsonAsync("lrclib.net", path, parameters, cancellationToken);
    }

    private async Task<JsonDocument?> RequestJsonAsync(
        string host,
        string path,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken,
        bool allowJsonpAndGb18030 = false,
        bool trackGdStudioThrottle = false)
    {
        var query = string.Join(
            "&",
            parameters
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Value))
                .Select(entry => $"{Uri.EscapeDataString(entry.Key)}={Uri.EscapeDataString(entry.Value)}"));
        var uri = new Uri($"https://{host}{path}?{query}");
        if (!CanQuery) throw new HttpRequestException("Offline");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("application/json, text/plain;q=0.9");
        request.Headers.UserAgent.ParseAdd("PrismWave/1.0.0 (+https://github.com/shanbei2033/PrismWave)");
        if (host.EndsWith("y.qq.com", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Referrer = new Uri("https://y.qq.com/");
            request.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
        }
        else if (host.EndsWith("music.163.com", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Referrer = new Uri("https://music.163.com/");
        }
        else if (host.Equals("music-api.gdstudio.xyz", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Referrer = new Uri("https://music.gdstudio.xyz/");
        }

        var isGdStudio = trackGdStudioThrottle || GdStudioCircuitGuard.IsGdStudioHost(host);
        IDisposable? gdStudioSlot = null;
        if (isGdStudio)
        {
            if (_gdStudioGuard.IsDeferred(isPlayback: false)) return null;
            gdStudioSlot = await _gdStudioGuard.AcquireSlotAsync(cancellationToken);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DefaultRequestTimeout);

        try
        {
            if (isGdStudio && _gdStudioGuard.IsDeferred(isPlayback: false)) return null;
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (isGdStudio && response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                _gdStudioGuard.RecordRateLimit(isPlayback: false, response.Headers.RetryAfter);
                return null;
            }

            if (isGdStudio && (int)response.StatusCode >= 500)
            {
                _gdStudioGuard.RecordTransientFailure(isPlayback: false);
                return null;
            }

            response.EnsureSuccessStatusCode();

            // Accept application/json AND text/plain (NetEase often sends text/plain JSON), while strictly rejecting text/html!
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Rejected HTML response from {host}{path}.");
            }

            var bytes = await ReadBoundedBytesAsync(response.Content, MaxResponseBytes, timeout.Token);
            if (bytes.Length == 0)
            {
                return null;
            }

            var text = DecodeText(bytes, allowGb18030Fallback: allowJsonpAndGb18030);
            if (allowJsonpAndGb18030)
            {
                text = StripOptionalJsonp(text);
            }
            else
            {
                text = text.TrimStart('\uFEFF').Trim();
            }

            if (text.Length == 0 || (text[0] != '{' && text[0] != '['))
            {
                throw new JsonException($"Non-JSON payload from {host}{path}.");
            }

            return JsonDocument.Parse(text);
        }
        catch (HttpRequestException) when (isGdStudio)
        {
            _gdStudioGuard.RecordTransientFailure(isPlayback: false);
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (isGdStudio)
            {
                _gdStudioGuard.RecordTransientFailure(isPlayback: false);
            }

            throw new TimeoutException();
        }
        finally
        {
            gdStudioSlot?.Dispose();
        }
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, int maxBytes, CancellationToken token)
    {
        if (content.Headers.ContentLength is { } length && length > maxBytes)
        {
            throw new InvalidDataException("Lyrics HTTP response exceeds maximum allowed size.");
        }

        await using var stream = await content.ReadAsStreamAsync(token);
        using var ms = new MemoryStream();
        var buffer = new byte[16_384];
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
            if (read <= 0) break;
            if (ms.Length + read > maxBytes)
            {
                throw new InvalidDataException("Lyrics HTTP response exceeds maximum allowed size.");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    internal static string DecodeText(byte[] bytes, bool allowGb18030Fallback)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (!allowGb18030Fallback)
        {
            return new UTF8Encoding(false, false).GetString(bytes);
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding("GB18030").GetString(bytes);
        }
    }

    internal static string StripOptionalJsonp(string raw)
    {
        var trimmed = raw.TrimStart('\uFEFF').Trim();
        if (trimmed.Length == 0 || trimmed[0] == '{' || trimmed[0] == '[')
        {
            return trimmed;
        }

        var match = JsonpPrefixPattern.Match(trimmed);
        if (!match.Success)
        {
            return trimmed;
        }

        var withoutPrefix = trimmed[match.Length..].TrimEnd();
        if (withoutPrefix.EndsWith(");", StringComparison.Ordinal))
        {
            return withoutPrefix[..^2].Trim();
        }

        if (withoutPrefix.EndsWith(')'))
        {
            return withoutPrefix[..^1].Trim();
        }

        return trimmed;
    }

    private async Task<JsonDocument?> RequestJsonPostAsync(
        string host,
        string path,
        object payload,
        CancellationToken cancellationToken)
    {
        var uri = new Uri($"https://{host}{path}");
        if (!CanQuery) throw new HttpRequestException("Offline");
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(payload, JsonOptions),
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 PrismWave/0.6");
        if (host.EndsWith("y.qq.com", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Referrer = new Uri("https://y.qq.com/");
            request.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DefaultRequestTimeout);
        try
        {
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();

            var bytes = await ReadBoundedBytesAsync(response.Content, MaxResponseBytes, timeout.Token);
            if (bytes.Length == 0)
            {
                return null;
            }

            var text = DecodeText(bytes, allowGb18030Fallback: false).TrimStart('\uFEFF').Trim();
            if (text.Length == 0 || (text[0] != '{' && text[0] != '['))
            {
                throw new JsonException($"Non-JSON POST payload from {host}{path}.");
            }

            return JsonDocument.Parse(text);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException();
        }
    }

    private async Task<string?> RequestTextAsync(
        string host,
        string path,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        var query = string.Join(
            "&",
            parameters
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Value))
                .Select(entry => $"{Uri.EscapeDataString(entry.Key)}={Uri.EscapeDataString(entry.Value)}"));
        var uri = new Uri($"https://{host}{path}?{query}");
        if (!CanQuery) throw new HttpRequestException("Offline");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("*/*");
        request.Headers.UserAgent.ParseAdd("PrismWave/1.0.0 (+https://github.com/shanbei2033/PrismWave)");
        if (host.EndsWith("y.qq.com", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Referrer = new Uri("https://y.qq.com/");
            request.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DefaultRequestTimeout);
        try
        {
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();

            var bytes = await ReadBoundedBytesAsync(response.Content, MaxResponseBytes, timeout.Token);
            return bytes.Length == 0
                ? string.Empty
                : DecodeText(bytes, allowGb18030Fallback: host.EndsWith("y.qq.com", StringComparison.OrdinalIgnoreCase));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException();
        }
    }

    private static LyricsSearchResultModel? ReadSearchResult(JsonElement item)
    {
        if (ReadBool(item, "instrumental"))
        {
            return null;
        }

        var synced = ReadString(item, "syncedLyrics");
        var plain = ReadString(item, "plainLyrics");
        if (string.IsNullOrWhiteSpace(synced) && string.IsNullOrWhiteSpace(plain))
        {
            return null;
        }

        return new LyricsSearchResultModel(
            ReadId(item),
            ReadString(item, "trackName") ?? ReadString(item, "name") ?? "Unknown track",
            ReadString(item, "artistName") ?? "Unknown artist",
            ReadString(item, "albumName") ?? string.Empty,
            ReadDouble(item, "duration"),
            synced,
            plain,
            LrclibProvider);
    }

    private static IEnumerable<LyricsSearchResultModel> ScoreResults(
        IEnumerable<LyricsSearchResultModel> results,
        TrackModel track,
        string query)
    {
        return results
            .Where(result => result.IsAmll || !string.IsNullOrWhiteSpace(result.SyncedLyrics) || !string.IsNullOrWhiteSpace(result.PlainLyrics))
            .DistinctBy(result => result.IsAmll ? $"AMLL:{result.Id}" : $"{result.Provider}|{result.Id}|{result.LyricsKind}", StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(result => result.LyricsQualityRank)
            .ThenByDescending(result => ScoreResult(result, track, query));
    }

    private static int ScoreResult(LyricsSearchResultModel result, TrackModel track, string query)
    {
        var score = string.IsNullOrWhiteSpace(result.SyncedLyrics) ? 0 : 10;
        if (!string.IsNullOrWhiteSpace(result.TranslationLyrics))
        {
            score += 4;
        }

        score += MatchScore(track.Title, result.TrackName, 50, 24);
        score += MatchScore(track.Artist, result.ArtistName, 35, 16);
        score += MatchScore(track.Album, result.AlbumName, 12, 0);
        score += MatchScore(query, result.TrackName, 12, 6);
        if (LyricsTextMatcher.HasMismatchedEditionTag(track.Title, track.Album, $"{result.TrackName} {result.AlbumName}"))
        {
            score -= 35;
        }

        if (track.DurationSeconds > 0 && result.DurationSeconds > 0)
        {
            var delta = Math.Abs(track.DurationSeconds - result.DurationSeconds);
            score += delta <= 2 ? 16 : delta <= 5 ? 10 : delta <= 10 ? 5 : 0;
        }

        return score;
    }

    private static int MatchScore(string expected, string actual, int exact, int partial)
    {
        var expectedKey = NormalizeSearchText(expected);
        var actualKey = NormalizeSearchText(actual);
        if (expectedKey.Length == 0 || actualKey.Length == 0)
        {
            return 0;
        }

        if (expectedKey == actualKey)
        {
            return exact;
        }

        return expectedKey.Contains(actualKey, StringComparison.Ordinal)
            || actualKey.Contains(expectedKey, StringComparison.Ordinal)
            ? partial
            : 0;
    }

    private async Task<LyricsDocumentModel> LoadCacheAsync(TrackModel track, CancellationToken cancellationToken)
    {
        var path = GetCachePath(track);
        if (!File.Exists(path))
        {
            return LyricsDocumentModel.Empty(OnlineSource);
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var document = await JsonSerializer.DeserializeAsync<LyricsDocumentModel>(stream, JsonOptions, cancellationToken);
            return document?.Lines is not { Count: > 0 } ? LyricsDocumentModel.Empty(OnlineSource) : document;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            StartupLog.Write($"lyrics.cache.readFailed: {exception.GetType().Name}");
            return LyricsDocumentModel.Empty(OnlineSource);
        }
    }

    private async Task SaveCacheAsync(
        TrackModel track,
        LyricsDocumentModel document,
        CancellationToken cancellationToken, LyricsDocumentModel? refreshed = null)
    {
        if (document.IsEmpty) return;
        await _cacheWriter.WaitAsync(cancellationToken);
        var path = GetCachePath(track);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (document.SelectionKind == LyricsSelectionKind.Auto)
            {
                var previous = await LoadCacheAsync(track, cancellationToken);
                if (Rank(previous) > Rank(document)) return;
                if (previous.SelectionKind == LyricsSelectionKind.Manual &&
                    (refreshed?.SelectionKind != LyricsSelectionKind.Manual || previous.EntryId != refreshed.EntryId
                     || previous.Provider != refreshed.Provider || previous.RawText != refreshed.RawText)) return;
            }
            Directory.CreateDirectory(_cacheDirectory);
            await using (var stream = File.Create(temporary))
                await JsonSerializer.SerializeAsync(stream, document, JsonOptions, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StartupLog.Write($"lyrics.cache.writeFailed: {exception.GetType().Name}");
        }
        finally
        {
            _cacheWriter.Release();
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private string GetCachePath(TrackModel track)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(GetTrackKey(track).ToUpperInvariant()));
        return Path.Combine(_cacheDirectory, $"{Convert.ToHexString(bytes).ToLowerInvariant()}.json");
    }

    private static async Task<string?> ReadSidecarLyricsAsync(
        string audioPath,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(audioPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        var baseName = Path.GetFileNameWithoutExtension(audioPath);
        var candidateDirectories = new[]
        {
            directory,
            Path.Combine(directory, "lyrics"),
            Path.Combine(Path.GetDirectoryName(directory) ?? directory, "lyrics")
        };
        foreach (var candidateDirectory in candidateDirectories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var extension in new[] { ".qrc", ".lrc", ".txt" })
            {
                var candidate = Path.Combine(candidateDirectory, $"{baseName}{extension}");
                if (!File.Exists(candidate))
                {
                    continue;
                }

                return await ReadTextFileAsync(candidate, cancellationToken);
            }
        }

        return null;
    }

    private static async Task<string> ReadTextFileAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(936).GetString(bytes);
        }
    }

    private static string? ReadEmbeddedLyrics(string audioPath)
    {
        try
        {
            using var file = TagLib.File.Create(audioPath);
            return string.IsNullOrWhiteSpace(file.Tag.Lyrics) ? null : file.Tag.Lyrics;
        }
        catch
        {
            return null;
        }
    }

    private static string GetTrackKey(TrackModel track)
    {
        return !string.IsNullOrWhiteSpace(track.Path) ? track.Path : track.Id;
    }

    private static string NormalizeSource(string? source)
    {
        return string.Equals(source, OnlineSource, StringComparison.OrdinalIgnoreCase)
            ? OnlineSource
            : LocalSource;
    }

    private static string BuildDefaultQuery(TrackModel track)
    {
        return string.Join(" ", new[] { AmllLyricsClient.Title(track), ItunesCatalogService.CleanMetadata(track.Artist) }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private static string NormalizeSearchText(string value)
    {
        var simplified = ChineseScriptNormalizer.NormalizeNfkcSimplified(value);
        return new string(simplified
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray());
    }

    private static string ReadId(JsonElement item)
    {
        if (!item.TryGetProperty("id", out var value))
        {
            return Guid.NewGuid().ToString("N");
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
    }

    private static string? ReadIdLike(JsonElement item, string property)
    {
        if (!item.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.ToString(),
            _ => null
        };
    }

    private static string? ReadString(JsonElement item, string property)
    {
        return item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static double ReadDouble(JsonElement item, string property)
    {
        if (!item.TryGetProperty(property, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) => number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
            _ => 0
        };
    }

    private static bool ReadBool(JsonElement item, string property)
    {
        return item.TryGetProperty(property, out var value)
            && value.ValueKind is JsonValueKind.True;
    }

    private static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private sealed record QqSongCandidate(
        string Id,
        string Mid,
        string Title,
        string Artist,
        string Album = "",
        double DurationSeconds = 0);

    private sealed record NeteaseSongCandidate(
        string Id,
        string Title,
        string Artist,
        string Album,
        double DurationSeconds);

    private sealed record KugouSongCandidate(
        string Hash,
        string Title,
        string Artist,
        string Album,
        double DurationSeconds);
}
