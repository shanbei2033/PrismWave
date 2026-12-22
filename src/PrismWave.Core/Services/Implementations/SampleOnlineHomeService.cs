using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed partial class OnlineHomeService : IOnlineHomeService, IDailyAlbumSource
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(7)
    };

    private static readonly Uri[] CdnHomeUris =
    {
        new("https://cdn.jsdelivr.net/gh/shanbei2033/prismwave-hits@main/home/latest_home.json"),
        new("https://fastly.jsdelivr.net/gh/shanbei2033/prismwave-hits@main/home/latest_home.json")
    };

    private static readonly Uri OriginHomeUri =
        new("https://raw.githubusercontent.com/shanbei2033/prismwave-hits/main/home/latest_home.json");

    private static readonly TimeSpan OriginStaggerDelay = TimeSpan.FromMilliseconds(300);

    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly IUiDispatcher _uiDispatcher;
    private readonly HttpClient _homeHttp;
    private readonly string _cacheDirectory;
    private readonly string _bundledPath;

    public OnlineHomeService(IUiDispatcher uiDispatcher)
        : this(uiDispatcher, Http, CacheDirectory(), BundledHomePath()) { }

    internal OnlineHomeService(IUiDispatcher uiDispatcher, HttpClient homeHttp, string cacheDirectory, string bundledPath)
    {
        _uiDispatcher = uiDispatcher;
        _homeHttp = homeHttp;
        _cacheDirectory = cacheDirectory;
        _bundledPath = bundledPath;
        var today = BeijingDate();
        foreach (var candidate in CandidateHomeFiles(today))
        {
            if (!TryLoadDocument(candidate, today, out var snapshot)) continue;
            if (snapshot.Edition < _edition || (snapshot.Edition == _edition && snapshot.Generated <= GeneratedAt)) continue;
            Apply(snapshot, candidate, candidate == _bundledPath ? "Bundled fallback" :
                snapshot.Edition == today ? "Today's cache" : "Previous cache");
            if (snapshot.Edition == today || candidate == _bundledPath) break;
        }
        if (SourcePath is null) SetUnavailable("No valid schema 8 home data is available.");
        InitialRefresh = RefreshAsync();
    }

    internal Task InitialRefresh { get; }

    public HomeSectionModel TopPlaylist { get; private set; } = EmptyTopPlaylist();
    public IReadOnlyList<HomeSectionModel> Sections { get; private set; } = Array.Empty<HomeSectionModel>();
    public IReadOnlyList<AlbumModel> Albums { get; private set; } = Array.Empty<AlbumModel>();
    public DateTimeOffset GeneratedAt { get; private set; } = DateTimeOffset.UtcNow;
    public bool RecommendationsUnavailable { get; private set; }
    public bool RecommendationsPendingGeneration { get; private set; }
    public bool IsRefreshing { get; private set; }
    public string? Error { get; private set; }
    public string? SourcePath { get; private set; }
    public string? SourceDescription { get; private set; }
    public event EventHandler? HomeChanged;

    private DateOnly _edition;
    private sealed record Snapshot(DateOnly Edition, DateTimeOffset Generated, HomeSectionModel Top,
        IReadOnlyList<HomeSectionModel> Sections, IReadOnlyList<AlbumModel> Albums);
    private sealed record Response(Uri Uri, Snapshot Snapshot, byte[] Json);
    private static DateOnly BeijingDate() => DateOnly.FromDateTime(BeijingNow().Date);

    public async Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            var today = BeijingDate();
            if (!force && _edition == today && SourcePath != _bundledPath) return;
            IsRefreshing = true;
            RecommendationsPendingGeneration = _edition != today && !RecommendationsUnavailable;
            Error = null;
            Notify();
            if (!force && TryLoadDocument(CacheFileForDate(today), today, out var cached) && cached.Edition == today)
            {
                Apply(cached, CacheFileForDate(today), "Today's cache");
                return;
            }

            var result = await FetchHomeAsync(today, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (result is null)
            {
                Error = "No reachable source returned a usable home edition.";
                return;
            }
            var next = result.Snapshot;
            if (next.Edition < _edition || (next.Edition == _edition && next.Generated <= GeneratedAt && SourcePath != _bundledPath)) return;
            Apply(next, result.Uri.AbsoluteUri, "Remote daily home");
            try { await WriteCacheAsync(result.Json, next.Edition, cancellationToken); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                StartupLog.Write($"online.home.cache.failed: {error.Message}");
            }
        }
        finally
        {
            var notify = IsRefreshing;
            IsRefreshing = false;
            _refreshGate.Release();
            if (notify) Notify();
        }
    }

    // Race both jsDelivr CDNs at 0ms and stagger the GitHub raw origin by 300ms.
    // A fresher today edition from either CDN wins immediately and cancels the origin before it starts;
    // a stale CDN or same-day forced refresh preserves the origin check for newer revisions.
    private async Task<Response?> FetchHomeAsync(DateOnly today, CancellationToken cancellationToken)
    {
        using var race = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        race.CancelAfter(TimeSpan.FromSeconds(7));
        using var originStagger = CancellationTokenSource.CreateLinkedTokenSource(race.Token);

        var originTask = ReadOriginAfterDelayAsync(today, originStagger.Token, race.Token);
        var pending = new List<Task<Response?>>(CdnHomeUris.Length + 1);
        foreach (var uri in CdnHomeUris)
        {
            pending.Add(ReadRemoteAsync(uri, today, race.Token));
        }

        pending.Add(originTask);

        Response? best = null;
        var sameDayGraceArmed = false;
        var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending).WaitAsync(race.Token).ConfigureAwait(false);
                pending.Remove(completed);
                if (await completed.ConfigureAwait(false) is { } response)
                {
                    var data = response.Snapshot;
                    if (best is null || (data.Edition, data.Generated).CompareTo((best.Snapshot.Edition, best.Snapshot.Generated)) > 0)
                        best = response;
                    if (data.Edition == today && (_edition != today || data.Generated > GeneratedAt)) break;
                    // A CDN hit matching the displayed edition gives the origin a short
                    // opportunity to return a same-day revision on manual refresh.
                    if (data.Edition == today && data.Generated == GeneratedAt && pending.Count != 0 && !sameDayGraceArmed)
                    {
                        sameDayGraceArmed = true;
                        var remainingStagger = pending.Contains(originTask) && pending.Count > 1
                            ? OriginStaggerDelay - System.Diagnostics.Stopwatch.GetElapsedTime(startedAt)
                            : TimeSpan.Zero;
                        if (remainingStagger < TimeSpan.Zero) remainingStagger = TimeSpan.Zero;
                        race.CancelAfter(remainingStagger + TimeSpan.FromMilliseconds(500));
                    }
                }

                // If both CDNs finished without delivering a fresher today edition, wake the origin immediately.
                if (pending.Count == 1 && ReferenceEquals(pending[0], originTask) && !originStagger.IsCancellationRequested)
                {
                    var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(startedAt);
                    originStagger.Cancel();
                    if (sameDayGraceArmed && elapsed < OriginStaggerDelay)
                    {
                        race.CancelAfter(TimeSpan.FromMilliseconds(500));
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        finally { race.Cancel(); }
        return best;
    }

    private async Task<Response?> ReadOriginAfterDelayAsync(
        DateOnly today,
        CancellationToken staggerToken,
        CancellationToken raceToken)
    {
        try
        {
            await Task.Delay(OriginStaggerDelay, staggerToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!raceToken.IsCancellationRequested)
        {
            // Both CDNs completed early without a fresher today edition; proceed straight to origin.
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        if (raceToken.IsCancellationRequested)
        {
            return null;
        }

        return await ReadRemoteAsync(OriginHomeUri, today, raceToken).ConfigureAwait(false);
    }

    private const int MaxHomeBytes = 4 * 1024 * 1024;
    private async Task<Response?> ReadRemoteAsync(Uri uri, DateOnly today, CancellationToken token)
    {
        try
        {
            using var response = await _homeHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(MaxHomeBytes, token).ConfigureAwait(false);
            var json = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            using var document = JsonDocument.Parse(json);
            return ParseSnapshot(document.RootElement, today) is { } data ? new Response(uri, data, json) : null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or TimeoutException)
        {
            StartupLog.Write($"online.home.remote.failed: {uri.Host}: {error.Message}");
            return null;
        }
    }

    public async Task<IReadOnlyList<HomeTrackModel>> LoadAlbumTracksAsync(
        string albumId,
        CancellationToken cancellationToken = default)
    {
        if (!long.TryParse(albumId, out var id) || id <= 0)
        {
            return Array.Empty<HomeTrackModel>();
        }

        try
        {
            var uri = new Uri($"https://music.163.com/api/v1/album/{id}");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 PrismWave/1.0.0");
            request.Headers.Referrer = new Uri("https://music.163.com/");
            using var response = await Http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (!document.RootElement.TryGetProperty("songs", out var songs)
                || songs.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<HomeTrackModel>();
            }

            var tracks = songs.EnumerateArray()
                .Select(ParseNeteaseAlbumTrack)
                .Where(track => track is not null)
                .Select(track => track!)
                .ToList();
            if (tracks.Count != songs.GetArrayLength() ||
                (document.RootElement.TryGetProperty("album", out var metadata) && ReadNumber(metadata, "size") > tracks.Count))
                return [];
            StartupLog.Write($"online.album.loaded: albumId={id}, tracks={tracks.Count}");
            return tracks;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            StartupLog.Write($"online.album.failed: albumId={id}", exception);
            return Array.Empty<HomeTrackModel>();
        }
    }

    private static HomeTrackModel? ParseNeteaseAlbumTrack(JsonElement song)
    {
        var id = ReadLong(song, "id");
        var title = ReadString(song, "name");
        if (id <= 0 || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var artistsElement = song.TryGetProperty("ar", out var compactArtists)
            ? compactArtists
            : song.TryGetProperty("artists", out var legacyArtists) ? legacyArtists : default;
        var artist = artistsElement.ValueKind == JsonValueKind.Array
            ? string.Join(", ", artistsElement.EnumerateArray()
                .Select(item => ReadString(item, "name"))
                .Where(value => !string.IsNullOrWhiteSpace(value)))
            : string.Empty;
        if (string.IsNullOrWhiteSpace(artist))
        {
            artist = "Unknown Artist";
        }

        var albumElement = song.TryGetProperty("al", out var compactAlbum)
            ? compactAlbum
            : song.TryGetProperty("album", out var legacyAlbum) ? legacyAlbum : default;
        var album = ReadString(albumElement, "name") ?? string.Empty;
        var cover = UpgradeCoverUrl(ReadString(albumElement, "picUrl"));
        var durationMs = ReadNumber(song, "dt");
        if (durationMs <= 0)
        {
            durationMs = ReadNumber(song, "duration");
        }

        return new HomeTrackModel(
            title,
            artist,
            album,
            FormatDurationMs(durationMs),
            "netease",
            cover,
            ProviderTrackId: id.ToString());
    }

    private IEnumerable<string> CandidateHomeFiles(DateOnly now)
    {
        yield return CacheFileForDate(now);
        yield return Path.Combine(_cacheDirectory, "home.json");
        yield return CacheFileForDate(now.AddDays(-1));
        if (SourcePath is not null) yield break;
        yield return _bundledPath;
        yield return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "app", "assets", "home", "latest_home.json"));
        yield return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "prismwave-hits", "home", "latest_home.json"));
    }

    private void Apply(Snapshot data, string source, string description)
    {
        _edition = data.Edition;
        GeneratedAt = data.Generated;
        RecommendationsPendingGeneration = data.Edition != BeijingDate();
        TopPlaylist = data.Top;
        Sections = data.Sections;
        Albums = data.Albums;
        RecommendationsUnavailable = false;
        SourcePath = source;
        SourceDescription = description;
        Error = null;
    }

    private void SetUnavailable(string error)
    {
        TopPlaylist = EmptyTopPlaylist();
        Sections = Array.Empty<HomeSectionModel>();
        Albums = Array.Empty<AlbumModel>();
        RecommendationsUnavailable = true;
        RecommendationsPendingGeneration = false;
        Error = error;
        SourceDescription = null;
    }

    private static HomeSectionModel EmptyTopPlaylist()
    {
        return new HomeSectionModel(
            "daily-top-100",
            "Trending",
            "Top 100 from multi-platform trend signals",
            Array.Empty<HomeTrackModel>());
    }

    private static bool TryLoadDocument(string path, DateOnly today, out Snapshot snapshot)
    {
        snapshot = null!;
        try
        {
            if (!File.Exists(path)) return false;
            using var stream = File.OpenRead(path);
            if (stream.Length > MaxHomeBytes) return false;
            using var document = JsonDocument.Parse(stream);
            if (ParseSnapshot(document.RootElement, today) is not { } data) return false;
            snapshot = data;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    private static Snapshot? ParseSnapshot(JsonElement root, DateOnly today)
    {
        if (ReadNumber(root, "schemaVersion") < 8 ||
            !DateOnly.TryParseExact(ReadString(root, "editionDate"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var edition) || edition > today) return null;
        var top = root.TryGetProperty("topPlaylist", out var rawTop) ? ParseSection(rawTop, "Trending") : EmptyTopPlaylist();
        var sections = ParseSections(root);
        if (top.Tracks.Count == 0 && sections.Count == 0) return null;
        return new Snapshot(edition, ParseDate(root, "generatedAt") ?? DateTimeOffset.MinValue,
            top.Tracks.Count > 0 ? top : sections[0], sections, ParseAlbums(root));
    }

    private async Task WriteCacheAsync(byte[] json, DateOnly editionDate, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_cacheDirectory);
        await WriteAtomicAsync(CacheFileForDate(editionDate), json, cancellationToken).ConfigureAwait(false);
        await WriteAtomicAsync(Path.Combine(_cacheDirectory, "home.json"), json, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAtomicAsync(string path, byte[] content, CancellationToken cancellationToken)
    {
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, content, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static string CacheDirectory()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PrismWave",
            "online_home_cache");
    }

    private string CacheFileForDate(DateOnly date)
    {
        return Path.Combine(_cacheDirectory, FormattableString.Invariant($"home-{date:yyyy-MM-dd}.json"));
    }

    private static string BundledHomePath()
    {
        return Path.Combine(AppContext.BaseDirectory, "Assets", "HomeFallback", "latest_home.json");
    }

    private static DateTimeOffset BeijingNow()
    {
        try
        {
            return TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("China Standard Time"));
        }
        catch
        {
            return DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        }
    }

    private void Notify()
    {
        _uiDispatcher.Enqueue(() => HomeChanged?.Invoke(this, EventArgs.Empty));
    }

    private static IReadOnlyList<HomeSectionModel> ParseSections(JsonElement root)
    {
        if (!root.TryGetProperty("sections", out var rawSections) || rawSections.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<HomeSectionModel>();
        }

        return rawSections.EnumerateArray()
            .Select(section => ParseSection(section, "Section"))
            .Where(section => section.Tracks.Count > 0)
            .ToList();
    }

    private static HomeSectionModel ParseSection(JsonElement section, string fallbackTitle)
    {
        if (section.ValueKind != JsonValueKind.Object)
        {
            return new HomeSectionModel("empty", fallbackTitle, string.Empty, Array.Empty<HomeTrackModel>());
        }

        var id = ReadString(section, "id") ?? fallbackTitle;
        var title = ReadLocalizedTitle(section, fallbackTitle);
        var subtitle = ReadString(section, "subtitle") ?? string.Empty;
        var tracks = new List<HomeTrackModel>();
        if (section.TryGetProperty("tracks", out var rawTracks) && rawTracks.ValueKind == JsonValueKind.Array)
        {
            foreach (var track in rawTracks.EnumerateArray())
            {
                var parsed = ParseTrack(track);
                if (parsed is not null)
                {
                    tracks.Add(id.StartsWith("style-", StringComparison.OrdinalIgnoreCase)
                        ? parsed with { Genre = id[6..] }
                        : parsed);
                }
            }
        }

        return new HomeSectionModel(id, title, subtitle, tracks);
    }

    private static HomeTrackModel? ParseTrack(JsonElement track)
    {
        if (track.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var title = ReadString(track, "title");
        var artist = ReadString(track, "artist");
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(artist))
        {
            return null;
        }

        var durationMs = ReadNumber(track, "durationMs");
        var provider = ReadString(track, "audioProvider") ?? ReadString(track, "provider") ?? "Online";
        return new HomeTrackModel(
            title,
            artist,
            ReadString(track, "album") ?? string.Empty,
            FormatDurationMs(durationMs),
            provider,
            ReadString(track, "coverUrl"),
            ReadString(track, "audioUrl"),
            ReadString(track, "providerTrackId"),
            ReadString(track, "genre"));
    }

    private static IReadOnlyList<AlbumModel> ParseAlbums(JsonElement root)
    {
        if (!root.TryGetProperty("albumRecommendations", out var rawAlbums) || rawAlbums.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<AlbumModel>();
        }

        return rawAlbums.EnumerateArray()
            .Where(album => album.ValueKind == JsonValueKind.Object)
            .Select(album =>
            {
                var id = ReadLong(album, "albumId").ToString();
                return new AlbumModel(
                    id,
                    ReadString(album, "name") ?? "Unknown Album",
                    ReadString(album, "artist") ?? "Unknown Artist",
                    ReadNumber(album, "size"),
                    UpgradeCoverUrl(ReadString(album, "coverUrl")));
            })
            .ToList();
    }

    private static string ReadLocalizedTitle(JsonElement section, string fallback)
    {
        if (!section.TryGetProperty("title", out var title))
        {
            return fallback;
        }

        if (title.ValueKind == JsonValueKind.String)
        {
            return title.GetString() ?? fallback;
        }

        if (title.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "zh-Hans", "zh-Hant", "en-US" })
            {
                if (title.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString() ?? fallback;
                }
            }
        }

        return fallback;
    }

    private static string? ReadString(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim()
            : null;
    }

    private static int ReadNumber(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
            ? number
            : 0;
    }

    private static long ReadLong(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var number)
            ? number
            : 0;
    }

    private static string? UpgradeCoverUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var value = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? $"https://{url[7..]}"
            : url;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Host.EndsWith("music.126.net", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith("music.163.com", StringComparison.OrdinalIgnoreCase))
            && !uri.Query.Contains("param=", StringComparison.OrdinalIgnoreCase))
        {
            return $"{value}{(string.IsNullOrEmpty(uri.Query) ? "?" : "&")}param=512y512";
        }

        return value;
    }

    private static DateTimeOffset? ParseDate(JsonElement element, string property)
    {
        var value = ReadString(element, property);
        return DateTimeOffset.TryParse(value, out var parsed) ? parsed : null;
    }

    private static string FormatDurationMs(int durationMs)
    {
        if (durationMs <= 0)
        {
            return "--:--";
        }

        var duration = TimeSpan.FromMilliseconds(durationMs);
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }
}
