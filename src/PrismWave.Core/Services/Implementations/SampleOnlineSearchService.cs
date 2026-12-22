using System.Runtime.CompilerServices;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class OnlineSearchService : IOnlineSearchService
{
    private const int ResultLimit = 80;
    private readonly ILibraryService _libraryService;
    private readonly IOnlineProviderService _providerService;
    private readonly INavidromeService? _navidromeService;

    public OnlineSearchService(
        ILibraryService libraryService,
        IOnlineProviderService providerService,
        INavidromeService? navidromeService = null)
    {
        _libraryService = libraryService;
        _providerService = providerService;
        _navidromeService = navidromeService;
    }

    public async Task<IReadOnlyList<SearchResultModel>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var trimmed = query.Trim();
        if (trimmed.Length == 0)
        {
            return Array.Empty<SearchResultModel>();
        }

        var local = SearchLocal(trimmed);
        var onlineTracks = await _providerService.SearchAsync(trimmed, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var online = RankOnline(onlineTracks, trimmed);
        var results = BuildSnapshot(online, local);
        StartupLog.Write(
            $"online.search.complete: query=\"{trimmed}\", local={local.Count}, online={online.Count}, total={results.Count}");
        return results;
    }

    public async IAsyncEnumerable<IReadOnlyList<SearchResultModel>> SearchOnlineBatchesAsync(
        string query,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var trimmed = query.Trim();
        if (trimmed.Length == 0)
        {
            yield break;
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var searches = _providerService.SearchProviders
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select((provider, index) => SearchBatchAsync(trimmed, provider, index, lifetime.Token))
            .ToArray();
        // Restore configured source order for ties, even when requests finish in reverse.
        var completed = new SortedDictionary<int, List<RankedResult>>();
        IReadOnlyList<SearchResultModel> previous = Array.Empty<SearchResultModel>();
        try
        {
            await foreach (var search in Task.WhenEach(searches).WithCancellation(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (index, batch) = await search;
                if (batch.Count == 0)
                {
                    continue;
                }

                completed.Add(index, batch);
                var snapshot = BuildSnapshot(completed.Values.SelectMany(items => items));
                if (!snapshot.SequenceEqual(previous))
                {
                    previous = snapshot;
                    yield return snapshot;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            lifetime.Cancel();
        }
    }

    private async Task<(int Index, List<RankedResult> Results)> SearchBatchAsync(
        string query, string provider, int index, CancellationToken cancellationToken)
    {
        try
        {
            var tracks = await _providerService.SearchProviderAsync(query, provider, cancellationToken);
            return (index, RankOnline(tracks, query));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            StartupLog.Write($"online.search.batch.failed: provider={provider}, {OnlineProviderLogSanitizer.Describe(exception)}");
            return (index, []);
        }
    }

    private static List<RankedResult> RankOnline(IEnumerable<OnlineProviderTrackModel> tracks, string query) =>
        tracks.Where(track => !string.IsNullOrWhiteSpace(track.ProviderTrackId))
            .Select(track => new RankedResult(MapOnline(track), ScoreOnline(track, query)))
            .ToList();

    private static List<SearchResultModel> BuildSnapshot(
        IEnumerable<RankedResult> online, IEnumerable<RankedResult>? local = null)
    {
        var unique = online.DistinctBy(
            item => $"{item.Result.ProviderKey}:{item.Result.ProviderTrackId}",
            StringComparer.OrdinalIgnoreCase);
        var results = (local ?? []).Concat(unique)
            .OrderByDescending(item => item.IsFromLibrary || item.Result.IsLocal)
            .ThenByDescending(item => item.Result.IsLocal)
            .ThenBy(item => string.Equals(item.Result.ProviderKey, "audius", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(item => item.Score)
            .ThenBy(item => item.Result.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(ResultLimit)
            .Select(item => item.Result)
            .ToList();
        // Revisit missing artwork as each provider arrives, without delaying the first
        // batch, changing an earlier snapshot or making extra provider requests.
        for (var i = 0; i < results.Count; i++)
        {
            var song = results[i];
            if (!string.Equals(song.ProviderKey, "migu", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(song.CoverPath) || string.IsNullOrWhiteSpace(song.Artist))
                continue;

            var match = results.FirstOrDefault(candidate => CanShareArtwork(song, candidate));
            if (match is not null) results[i] = song with { CoverPath = match.CoverPath };
        }
        return results;
    }

    private static bool CanShareArtwork(SearchResultModel song, SearchResultModel candidate)
    {
        if (candidate.IsLocal || string.Equals(candidate.ProviderKey, song.ProviderKey, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(candidate.Title, song.Title, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(candidate.Artist, song.Artist, StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(candidate.CoverPath, UriKind.Absolute, out var cover)
            || cover.Scheme is not ("http" or "https"))
            return false;

        var knownAlbums = !string.IsNullOrWhiteSpace(song.Album) && !string.IsNullOrWhiteSpace(candidate.Album);
        if (knownAlbums && !string.Equals(song.Album, candidate.Album, StringComparison.OrdinalIgnoreCase))
            return false;
        var duration = TrackDuration.ParseSeconds(song.Duration);
        var otherDuration = TrackDuration.ParseSeconds(candidate.Duration);
        return duration > 0 && otherDuration > 0 ? Math.Abs(duration - otherDuration) <= 8 : knownAlbums;
    }

    public Task<IReadOnlyList<SearchResultModel>> SearchLocalAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var trimmed = query.Trim();
        return Task.FromResult<IReadOnlyList<SearchResultModel>>(
            trimmed.Length == 0
                ? Array.Empty<SearchResultModel>()
                : SearchLocal(trimmed)
                    .Take(ResultLimit)
                    .Select(item => item.Result)
                    .ToList());
    }

    public async Task<IReadOnlyList<SearchResultModel>> SearchProviderAsync(
        string query,
        string provider,
        CancellationToken cancellationToken = default)
    {
        var trimmed = query.Trim();
        if (trimmed.Length == 0)
        {
            return Array.Empty<SearchResultModel>();
        }

        return (await _providerService.SearchProviderAsync(trimmed, provider, cancellationToken))
            .Select(track => new RankedResult(MapOnline(track), ScoreOnline(track, trimmed)))
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Result.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(ResultLimit)
            .Select(item => item.Result)
            .ToList();
    }

    private List<RankedResult> SearchLocal(string query)
    {
        return _libraryService.Tracks
            .Select(track => new { Track = track, Score = ScoreLocal(track, query) })
            .Where(item => item.Score > 0)
            .OrderByDescending(item => item.Score)
            .Take(ResultLimit)
            .Select(item => new RankedResult(MapLibraryTrack(item.Track), item.Score, IsFromLibrary: true))
            .ToList();
    }

    private SearchResultModel MapLibraryTrack(TrackModel track)
    {
        if (NavidromeTrackIdentity.IsNavidromeTrack(track))
        {
            string? serverName = null;
            var providerTrackId = track.OnlineProviderTrackId;
            if (NavidromeTrackIdentity.TryParseTrackPath(track.Path, out var serverId, out var songId))
            {
                serverName = _navidromeService?.GetServerDisplayName(serverId);
                if (string.IsNullOrWhiteSpace(providerTrackId))
                {
                    providerTrackId = $"{serverId}:{songId}";
                }
            }

            return new SearchResultModel(
                track.Title,
                track.Artist,
                track.Album,
                string.IsNullOrWhiteSpace(serverName) ? "Navidrome" : serverName,
                track.Duration,
                IsLocal: false,
                Source: track.Path,
                CoverPath: track.CoverPath,
                ProviderKey: NavidromeTrackIdentity.ProviderKey,
                ProviderTrackId: providerTrackId,
                PlaybackUrl: null,
                IsFavorite: track.IsFavorite,
                Genre: track.Genre);
        }

        return new SearchResultModel(
            track.Title,
            track.Artist,
            track.Album,
            "Local",
            track.Duration,
            true,
            track.Path,
            track.CoverPath,
            "local",
            IsFavorite: track.IsFavorite,
            Genre: track.Genre);
    }

    private static SearchResultModel MapOnline(OnlineProviderTrackModel track) => new(
        track.Title,
        track.Artist,
        track.Album,
        track.ProviderLabel,
        FormatDuration(track.DurationSeconds),
        false,
        track.Descriptor,
        track.CoverUrl,
        track.Provider,
        track.ProviderTrackId,
        track.DirectAudioUrl,
        Genre: track.Genre);

    private static double ScoreLocal(TrackModel track, string query)
    {
        var title = track.Title.Trim();
        var artist = track.Artist.Trim();
        var album = track.Album.Trim();
        if (title.Equals(query, StringComparison.OrdinalIgnoreCase)) return 1.0;
        if (artist.Equals(query, StringComparison.OrdinalIgnoreCase)) return 0.95;
        if (title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 0.85;
        if (artist.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 0.80;
        if (title.Contains(query, StringComparison.OrdinalIgnoreCase)) return 0.70;
        if (artist.Contains(query, StringComparison.OrdinalIgnoreCase)) return 0.60;
        if (album.Contains(query, StringComparison.OrdinalIgnoreCase)) return 0.45;
        return 0;
    }

    private static double ScoreOnline(OnlineProviderTrackModel track, string query)
    {
        var score = track.Title.Equals(query, StringComparison.OrdinalIgnoreCase)
            ? 0.90
            : track.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase)
                ? 0.70
                : track.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                    ? 0.55
                    : track.Artist.Contains(query, StringComparison.OrdinalIgnoreCase)
                        ? 0.40
                        : track.Album.Contains(query, StringComparison.OrdinalIgnoreCase)
                            ? 0.35
                            : 0.25;
        if (!string.IsNullOrWhiteSpace(track.DirectAudioUrl))
        {
            score += 0.05;
        }

        return score;
    }

    private static string FormatDuration(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
        {
            return "--:--";
        }

        var duration = TimeSpan.FromSeconds(seconds);
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    private sealed record RankedResult(SearchResultModel Result, double Score, bool IsFromLibrary = false);
}
