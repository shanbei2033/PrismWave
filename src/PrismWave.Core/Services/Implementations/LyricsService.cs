using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class LyricsService : ILyricsService
{
    private const string LocalSource = "local";
    private const string OnlineSource = "online";
    private const string LrclibProvider = "lrclib";
    private static readonly Regex QqLyricContentPattern = new(
        @"<content[^>]*><!\[CDATA\[(?<content>[\s\S]*?)\]\]></content>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex HexLyricsPattern = new(
        @"^[0-9a-fA-F]+$",
        RegexOptions.Compiled);
    internal static TimeSpan DefaultRequestTimeout { get; } = TimeSpan.FromSeconds(12);
    private readonly ISettingsService _settingsService;
    private readonly HttpClient _httpClient;
    private readonly string _cacheDirectory;

    public LyricsService(ISettingsService settingsService)
        : this(
            settingsService,
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PrismWave",
                "lyrics_cache"))
    {
    }

    public LyricsService(ISettingsService settingsService, HttpClient httpClient, string cacheDirectory)
    {
        _settingsService = settingsService;
        _httpClient = httpClient;
        _amll = new(httpClient, () => CanQuery);
        _cacheDirectory = cacheDirectory;
    }

    public async Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(
        TrackModel track,
        CancellationToken cancellationToken = default)
    {
        var document = await LoadLyricsDocumentAsync(track, cancellationToken: cancellationToken);
        return document.Lines;
    }

    private bool CanQuery => _settingsService.Current is { OnlineModeEnabled: true, ExperimentalFeaturesEnabled: true };
    private readonly AmllLyricsClient _amll;
    private readonly SemaphoreSlim _cacheWriter = new(1, 1);
    internal TimeSpan SourceBudget { get; init; } = TimeSpan.FromSeconds(8);

    public async Task<LyricsDocumentModel> LoadLyricsDocumentAsync(
        TrackModel track, string? sourceOverride = null, bool forceOnline = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var preference = sourceOverride;
        if (preference == null) _settingsService.Current.PreferredLyricsSources?.TryGetValue(GetTrackKey(track), out preference);
        var local = LyricsDocumentModel.Empty(track.IsRemote || preference == OnlineSource ? OnlineSource : LocalSource);
        if (preference != null) preference = NormalizeSource(preference);
        if (!track.IsRemote && !forceOnline && preference == LocalSource)
            return await LoadLocalLyricsAsync(track, cancellationToken);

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
            best = await ResolveAsync(track, best, cancellationToken);
            if (!best.IsEmpty && best.Source == OnlineSource && !ReferenceEquals(best.Lines, cached.Lines))
                await SaveCacheAsync(track, best, cancellationToken, forceOnline ? cached : null);
        }
        else best = Better(best, cached) with { LookupIncomplete = true };
        if (best.IsEmpty && !track.IsRemote && sourceOverride == null && (preference == OnlineSource || forceOnline))
        {
            local = await LoadLocalLyricsAsync(track, cancellationToken);
            if (!local.IsEmpty) return local;
        }
        return best;
    }

    private static int Rank(LyricsDocumentModel doc) => doc.IsEmpty ? 0 : doc.HasTimedSegments ? 3 : doc.IsSynced ? 2 : 1;
    private static LyricsDocumentModel Better(LyricsDocumentModel current, LyricsDocumentModel? next) =>
        next != null && Rank(next) > Rank(current) ? next : current;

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
        var text = string.IsNullOrWhiteSpace(query) ? BuildDefaultQuery(track) : query.Trim();
        if (text.Length == 0 || text.Contains("://") || Path.IsPathRooted(text)) return [];
        using var lookup = new Lookup(SourceBudget, cancellationToken);
        lookup.Start();
        var groups = await Task.WhenAll(
            lookup.Run("lrclib", async ct => await RequestSearchAsync(text, ct)),
            lookup.Run("qq", async ct => await SearchQqLyricsAsync(track, text, ct)),
            lookup.Run("netease", async ct => await SearchNeteaseLyricsAsync(track, text, ct)),
            lookup.Run("AMLL", async ct => await _amll.SearchManualAsync(text, ct)));
        cancellationToken.ThrowIfCancellationRequested();
        var amll = groups[3] ?? [];
        var others = ScoreResults(groups.Take(3).SelectMany(g => g ?? []), track, text).Take(20 - amll.Count);
        var results = ScoreResults(others.Concat(amll), track, text).ToList();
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

    private static LyricsDocumentModel? ParseResult(TrackModel track, LyricsSearchResultModel? result)
    {
        if (result == null) return null;
        var raw = string.IsNullOrWhiteSpace(result.SyncedLyrics) ? result.PlainLyrics : result.SyncedLyrics;
        return string.IsNullOrWhiteSpace(raw) ? null : LyricsParser.Parse(raw,
            track.DurationSeconds > 0 ? track.DurationSeconds : result.DurationSeconds, OnlineSource, result.Provider);
    }

    public async Task<LyricsDocumentModel?> TryLoadWordSyncedLyricsDocumentAsync(
        TrackModel track, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanQuery || (!track.IsRemote && _settingsService.Current.PreferredLyricsSources?.TryGetValue(
                GetTrackKey(track), out var source) == true && source == LocalSource)) return null;
        var cached = await LoadCacheAsync(track, cancellationToken);
        if (cached.SelectionKind == LyricsSelectionKind.Manual) return null;
        if (cached.HasTimedSegments) return cached;
        var doc = await ResolveAsync(track, cached, cancellationToken);
        if (!doc.HasTimedSegments) return null;
        await SaveCacheAsync(track, doc, cancellationToken);
        return doc;
    }

    private async Task<LyricsDocumentModel> ResolveAsync(TrackModel track, LyricsDocumentModel best, CancellationToken token)
    {
        using var lookup = new Lookup(SourceBudget, token);
        lookup.Start();
        var direct = GetNeteaseCandidate(track);
        track = track with { Title = AmllLyricsClient.Title(track) };
        var query = string.Join(" ", new[] { track.Title, track.Artist }.Where(v => !string.IsNullOrWhiteSpace(v)));
        var pending = new List<Task<LyricsDocumentModel?>>();
        var netease = lookup.Run("netease", async ct =>
        {
            if (direct != null) return ParseResult(track, await FetchNeteaseLyricsAsync(direct, ct));
            var results = await SearchNeteaseLyricsAsync(track, query, ct, exactOnly: true);
            return ParseResult(track, ScoreResults(results, track, query).FirstOrDefault());
        });
        if (netease.IsCompletedSuccessfully && netease.Result?.HasTimedSegments == true) return netease.Result;
        pending.Add(netease);
        var entryId = best.Provider == "AMLL" ? best.EntryId : null;
        pending.Add(lookup.Run("AMLL", ct => _amll.FindAsync(track, direct?.Id, entryId, ct)));
        pending.Add(lookup.Run("qq", async ct =>
        {
            var results = await SearchQqLyricsAsync(track, query, ct, exactOnly: true);
            return ParseResult(track, results.FirstOrDefault());
        }));
        if (!pending.Any(t => t.IsCompletedSuccessfully && t.Result?.HasTimedSegments == true))
        {
            bool Matches(LyricsSearchResultModel r) => IsExactIdentity(track.Title, r.TrackName)
                && IsMatchingArtist(track.Artist, r.ArtistName)
                && (r.DurationSeconds <= 0 || track.DurationSeconds <= 0 || Math.Abs(r.DurationSeconds - track.DurationSeconds) <= 10);
            pending.Add(lookup.Run("lrclib", async ct =>
            {
                var r = await RequestExactAsync(track, ct);
                return r != null && Matches(r) ? ParseResult(track, r) : null;
            }));
            pending.Add(lookup.Run("lrclib", async ct => ParseResult(track,
                ScoreResults((await RequestSearchAsync(query, ct)).Where(Matches), track, query).FirstOrDefault())));
        }
        while (pending.Count > 0)
        {
            var task = await Task.WhenAny(pending);
            pending.Remove(task);
            token.ThrowIfCancellationRequested();
            var doc = await task;
            best = Better(best, doc);
            if (best.HasTimedSegments) break;
        }
        return best with { WordLookupAttempted = true, LookupIncomplete = lookup.Incomplete };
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

    private static HashSet<string> SplitArtists(string value)
    {
        var normalized = Regex.Replace(
            value,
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
        if (track.IsRemote)
        {
            return OnlineSource;
        }

        var key = GetTrackKey(track);
        var sources = _settingsService.Current.PreferredLyricsSources;
        return sources is not null && sources.TryGetValue(key, out var source)
            ? NormalizeSource(source)
            : LocalSource;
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
        var sources = new Dictionary<string, string>(
            _settingsService.Current.PreferredLyricsSources ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase)
        {
            [key] = track.IsRemote ? OnlineSource : NormalizeSource(source)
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
            || !search.RootElement.TryGetProperty("result", out var result)
            || !result.TryGetProperty("songs", out var songs)
            || songs.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<LyricsSearchResultModel>();
        }

        var candidates = songs.EnumerateArray()
            .Select(ReadNeteaseCandidate)
            .Where(candidate => candidate is not null)
            .Cast<NeteaseSongCandidate>()
            .Where(candidate => !exactOnly || (IsExactIdentity(track.Title, candidate.Title)
                && IsMatchingArtist(track.Artist, candidate.Artist)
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
                if (automatic && result.LyricsKind == LyricsSyncKind.WordSynced
                    && LyricsParser.Parse(result.SyncedLyrics ?? "").HasTimedSegments)
                {
                    race.Cancel();
                    foreach (var other in pending) _ = ObserveAsync(other);
                    return [result];
                }
                results.Add(result);
            }
            catch (Exception ex) { failure = ex; }
        }
        token.ThrowIfCancellationRequested();
        if (results.Count == 0 && failure != null) throw failure;
        return results;
    }

    private async Task<LyricsSearchResultModel?> FetchNeteaseLyricsAsync(
        NeteaseSongCandidate candidate,
        CancellationToken cancellationToken)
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
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var root = document.RootElement;
        string? ReadLyric(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Object
            ? ReadString(value, "lyric") : null;
        var lyric = ReadLyric("yrc");
        var parsed = LyricsParser.Parse(lyric ?? "", candidate.DurationSeconds, OnlineSource, "netease-yrc");
        var provider = "netease-yrc";
        if (parsed.IsEmpty || !parsed.HasTimedSegments)
        {
            lyric = ReadLyric("lrc");
            provider = "netease";
            parsed = LyricsParser.Parse(lyric ?? "", candidate.DurationSeconds, OnlineSource, provider);
        }
        if (parsed.IsEmpty) return null;

        return new LyricsSearchResultModel(
            candidate.Id,
            candidate.Title,
            candidate.Artist,
            candidate.Album,
            candidate.DurationSeconds,
            lyric,
            null,
            provider);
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
        var parameters = new Dictionary<string, string>
        {
            ["track_name"] = track.Title,
            ["artist_name"] = track.Artist
        };
        if (!string.IsNullOrWhiteSpace(track.Album))
        {
            parameters["album_name"] = track.Album;
        }

        if (track.DurationSeconds > 0)
        {
            parameters["duration"] = Math.Round(track.DurationSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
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
            .Where(c => !exactOnly || (IsExactIdentity(track.Title, c.Title) && IsMatchingArtist(track.Artist, c.Artist)))
            .OrderByDescending(candidate =>
                MatchScore(track.Title, candidate.Title, 50, 24)
                + MatchScore(track.Artist, candidate.Artist, 35, 16))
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
        return new[] { suggestionsTask, searchTask }.Where(task => task.IsCompletedSuccessfully)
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
            || !document.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("song", out var song)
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
        using var document = await RequestJsonAsync(
            "c.y.qq.com",
            "/soso/fcgi-bin/client_search_cp",
            new Dictionary<string, string>
            {
                ["w"] = query,
                ["format"] = "json",
                ["p"] = "1",
                ["n"] = "12",
                ["cr"] = "1",
                ["new_json"] = "1"
            },
            cancellationToken);
        if (document is null
            || !document.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("song", out var song)
            || !song.TryGetProperty("list", out var items)
            || items.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<QqSongCandidate>();
        }

        var candidates = new List<QqSongCandidate>();
        foreach (var item in items.EnumerateArray())
        {
            var id = ReadString(item, "songid") ?? ReadString(item, "id") ?? string.Empty;
            if (id.Length == 0 && item.TryGetProperty("songid", out var numericId))
            {
                id = numericId.ToString();
            }

            var mid = ReadString(item, "songmid") ?? ReadString(item, "mid") ?? string.Empty;
            var title = ReadString(item, "songname") ?? ReadString(item, "title") ?? string.Empty;
            var artists = new List<string>();
            if (item.TryGetProperty("singer", out var singers) && singers.ValueKind == JsonValueKind.Array)
            {
                artists.AddRange(singers.EnumerateArray()
                    .Select(singer => ReadString(singer, "name") ?? string.Empty)
                    .Where(name => name.Length > 0));
            }

            if (id.Length > 0 && mid.Length > 0 && title.Length > 0)
            {
                candidates.Add(new QqSongCandidate(id, mid, title, string.Join(" / ", artists)));
            }
        }

        return candidates;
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
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TimeoutException)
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
            || !document.RootElement.TryGetProperty("req", out var requestResult)
            || !requestResult.TryGetProperty("data", out var data))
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
            : LyricsParser.Parse(resolved, provider: "qqmusic-qrc");
        if (parsed.IsEmpty || !parsed.HasTimedSegments)
        {
            return null;
        }

        return new LyricsSearchResultModel(
            candidate.Id,
            candidate.Title,
            candidate.Artist,
            string.Empty,
            0,
            resolved,
            null,
            "qqmusic-qrc");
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
        var resolved = content.Length % 16 == 0 && HexLyricsPattern.IsMatch(content)
            ? QqQrcDecoder.Decrypt(content)
            : content;
        if (string.IsNullOrWhiteSpace(resolved)
            || LyricsParser.Parse(resolved, provider: "qqmusic").IsEmpty)
        {
            return null;
        }

        return new LyricsSearchResultModel(
            candidate.Id,
            candidate.Title,
            candidate.Artist,
            string.Empty,
            0,
            resolved,
            null,
            "qqmusic");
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
                ["g_tk"] = "5381",
                ["loginUin"] = "0",
                ["hostUin"] = "0",
                ["inCharset"] = "utf8",
                ["outCharset"] = "utf-8",
                ["notice"] = "0",
                ["platform"] = "yqq.json",
                ["needNewCode"] = "0"
            },
            cancellationToken);
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var lyric = ReadString(document.RootElement, "lyric");
        if (string.IsNullOrWhiteSpace(lyric)
            || LyricsParser.Parse(lyric, provider: "qqmusic").IsEmpty)
        {
            return null;
        }

        return new LyricsSearchResultModel(
            candidate.Id,
            candidate.Title,
            candidate.Artist,
            string.Empty,
            0,
            lyric,
            null,
            "qqmusic");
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
        request.Headers.Accept.ParseAdd("application/json");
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
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DefaultRequestTimeout);

        try
        {
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            return await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException();
        }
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

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            return await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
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

            return await response.Content.ReadAsStringAsync(timeout.Token);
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
        score += MatchScore(track.Title, result.TrackName, 50, 24);
        score += MatchScore(track.Artist, result.ArtistName, 35, 16);
        score += MatchScore(track.Album, result.AlbumName, 12, 0);
        score += MatchScore(query, result.TrackName, 12, 6);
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
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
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
        return string.Join(" ", new[] { AmllLyricsClient.Title(track), track.Artist }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private static string NormalizeSearchText(string value)
    {
        return new string(value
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
            JsonValueKind.String when double.TryParse(value.GetString(), out var number) => number,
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

    private sealed record QqSongCandidate(string Id, string Mid, string Title, string Artist);
    private sealed record NeteaseSongCandidate(
        string Id,
        string Title,
        string Artist,
        string Album,
        double DurationSeconds);
}
