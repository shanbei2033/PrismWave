using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using static PrismWave_WinUI.Infrastructure.RecommendationIdentity;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class MusicRecommendationService : IMusicRecommendationService
{
    private sealed record Cache(string Profile, string Sources, DateOnly Date, RecommendationBatch Batch,
        string[][] Recent, OnlineSuggestion[] Suggestions, DateTimeOffset RetryAt);

    private readonly IListeningHistoryService _history;
    private readonly IMusicPreferenceService _preferences;
    private readonly IRecommendationSource _source;
    private readonly TimeProvider _clock;
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly SemaphoreSlim _queries = new(3);
    private long _revision;
    private Cache? _cache;
    private RecommendationBatch? _next;
    internal TimeSpan NetworkBudget { get; init; } = TimeSpan.FromSeconds(5);

    public MusicRecommendationService(IListeningHistoryService history, IMusicPreferenceService preferences,
        IRecommendationSource source, string? directory = null, TimeProvider? clock = null)
    {
        _history = history;
        _preferences = preferences;
        _source = source;
        _clock = clock ?? TimeProvider.System;
        _path = Path.Combine(directory ?? RecommendationFile.DirectoryPath, "home.json");
    }

    public async IAsyncEnumerable<RecommendationBatch> RecommendAsync(RecommendationRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Even an entirely cached pass can involve a large playlist. Keep it off the dispatcher.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        Cache preview;
        string[][] recent;
        MusicPreferences prefs;
        WeightedSong[] seeds, artists;
        long revision;
        bool lookup;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            revision = ++_revision;
            var date = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
            var history = await _history.ReadAsync().ConfigureAwait(false);
            prefs = _preferences.Calculate(request, history, date);
            cancellationToken.ThrowIfCancellationRequested();
            _cache ??= await RecommendationFile.ReadAsync<Cache>(_path).ConfigureAwait(false);
            if (!IsValid(_cache)) _cache = null;
            recent = _cache?.Recent ?? [];
            seeds = prefs.Personalized ? prefs.Seeds.Take(4).ToArray() : [];
            artists = prefs.Seeds.Where(s => prefs.Artists.GetValueOrDefault(Artist(s.Song.Artist)) > 0)
                .DistinctBy(s => Artist(s.Song.Artist)).OrderByDescending(s => prefs.Artists[Artist(s.Song.Artist)])
                .Take(3).ToArray();
            var sources = Hash(seeds.Concat(artists).Select(s => $"{Key(s.Song)}:{s.Song.NeteaseId}"));
            var profile = Fingerprint(request, prefs, sources);
            var same = _cache?.Profile == profile && _cache.Date == date;
            var reusable = _cache?.Sources == sources;
            var suggestions = reusable ? _cache!.Suggestions : [];
            // A new day's offline preview may reuse older songs, but must not postpone today's online refresh.
            var retryAt = reusable && _cache!.Date == date ? _cache.RetryAt : DateTimeOffset.MinValue;
            lookup = request.Online && seeds.Length > 0 && (request.Refresh || _clock.GetUtcNow() >= retryAt);
            if (same && !request.NextBatch && !request.Refresh && !lookup)
            {
                preview = _cache!;
            }
            else
            {
                var batch = same && !request.NextBatch ? _cache!.Batch
                    : same && _next is not null ? _next
                    : RecommendationMixer.Mix(request, prefs, suggestions, recent, Random.Shared.Next());
                preview = new Cache(profile, sources, date, batch, Remember(recent, batch), suggestions, retryAt);
                cancellationToken.ThrowIfCancellationRequested();
                if (lookup)
                {
                    // A second click must skip this preview even if the first lookup is still in flight.
                    _cache = preview;
                    _next = null;
                }
                else await SaveAsync(preview, request, prefs, cancellationToken).ConfigureAwait(false);
            }
        }
        finally { _gate.Release(); }

        // Never hold the cache gate across a yield or a provider request. Clearing history invalidates in-flight work.
        cancellationToken.ThrowIfCancellationRequested();
        if (!lookup || preview.Batch.Tracks.Count != 0) yield return preview.Batch;
        if (!lookup) yield break;
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        cancellationToken.ThrowIfCancellationRequested();
        if (revision != Volatile.Read(ref _revision)) yield break;
        var fetched = await FetchAsync(seeds, artists, cancellationToken).ConfigureAwait(false);
        var result = preview.Batch;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (revision != _revision) yield break;
            var updated = preview with { RetryAt = _clock.GetUtcNow().AddMinutes(10) };
            if (fetched.Length > 0)
            {
                result = RecommendationMixer.Mix(request, prefs, fetched, recent, Random.Shared.Next());
                updated = preview with { Batch = result, Recent = Remember(recent, result), Suggestions = fetched,
                    RetryAt = DateTimeOffset.MaxValue };
            }
            await SaveAsync(updated, request, prefs, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
        if (preview.Batch.Tracks.Count == 0 || !ReferenceEquals(preview.Batch, result)) yield return result;
    }

    private static string[][] Remember(string[][] recent, RecommendationBatch batch)
    {
        var shown = batch.Tracks.SelectMany(Keys).ToArray();
        return shown.Length == 0 || recent.Length > 0 && recent[^1].SequenceEqual(shown)
            ? recent : recent.Append(shown).TakeLast(3).ToArray();
    }

    private async Task SaveAsync(Cache cache, RecommendationRequest request, MusicPreferences prefs, CancellationToken token)
    {
        var next = RecommendationMixer.Mix(request, prefs, cache.Suggestions, cache.Recent, Random.Shared.Next());
        await RecommendationFile.WriteAsync(_path, cache, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        _cache = cache;
        _next = next;
    }

    private static bool IsValid(Cache? cache)
    {
        static bool ValidTrack(HomeTrackModel? track) => track is { Title.Length: > 0, Artist.Length: > 0,
                Provider.Length: > 0, Duration: not null, AudioUrl: null }
            && OnlineProviderService.NormalizeProvider(track.Provider) is not ("youtube" or "bilivideo" or "bilibili");
        var seen = new HashSet<string>();
        return cache is { Batch.Tracks.Count: > 0 and <= 10, Recent.Length: <= 3, Suggestions.Length: <= 70 }
            && Enum.IsDefined(cache.Batch.Reason)
            && cache.Recent.All(list => list is { Length: <= 20 } && list.All(k => k is not null))
            && cache.Batch.Tracks.All(t => ValidTrack(t) && Keys(t).All(seen.Add))
            && cache.Suggestions.All(s => s is { Seed.Length: > 0 } && ValidTrack(s.Track));
    }

    private static string Fingerprint(RecommendationRequest request, MusicPreferences prefs, string sources)
    {
        static string Track(HomeTrackModel song) => $"{Key(song)}:{song.Provider}:{song.ProviderTrackId}:{song.Genre}";
        return Hash(new[] { sources, prefs.Personalized.ToString(), prefs.HasSavedSongs.ToString() }
            .Concat(request.Top.Tracks.Select(Track)).Concat(request.Sections.SelectMany(s => s.Tracks.Select(t => s.Id + Track(t))))
            .Concat(prefs.Seeds.Select(s => $"{Key(s.Song)}:{s.Score:R}:{s.Song.Genre}"))
            .Concat(prefs.Familiar.Order()).Append("skipped").Concat(prefs.Skipped.Order()));
    }

    private static string Hash(IEnumerable<string> values) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', values))));

    private async Task<OnlineSuggestion[]> FetchAsync(WeightedSong[] seeds, WeightedSong[] artists, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(NetworkBudget);
        var deadline = budget.Token;
        async Task<OnlineSuggestion[]> Query(WeightedSong item, bool similar)
        {
            try
            {
                await _queries.WaitAsync(deadline).ConfigureAwait(false);
                try
                {
                    var artist = Primary(item.Song.Artist);
                    var songs = similar ? await _source.SimilarAsync(item.Song, deadline).ConfigureAwait(false)
                        : await _source.ByArtistAsync(artist, deadline).ConfigureAwait(false);
                    return songs.Where(t => !string.IsNullOrWhiteSpace(t.Artist) && !string.IsNullOrWhiteSpace(t.Title)
                            && !string.IsNullOrWhiteSpace(t.ProviderTrackId) && Key(t.Title, t.Artist) != Key(item.Song))
                        .Take(10).Select(t => new OnlineSuggestion(new HomeTrackModel(t.Title, t.Artist, t.Album,
                            FormatDuration(t.DurationSeconds), t.Provider, t.CoverUrl, ProviderTrackId: t.ProviderTrackId, Genre: t.Genre),
                            similar, artist, item.Score)).ToArray();
                }
                finally { _queries.Release(); }
            }
            catch (OperationCanceledException) { return []; }
            catch (Exception error)
            {
                StartupLog.Write($"recommendations.source.failed: {error.GetType().Name}");
                return [];
            }
        }
        var jobs = seeds.Take(2).Select(s => Query(s, true)).Concat(artists.Select(a => Query(a, false)))
            .Concat(seeds.Skip(2).Select(s => Query(s, true))).ToArray();
        try { await Task.WhenAll(jobs).WaitAsync(deadline).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        return jobs.Where(j => j.IsCompletedSuccessfully).SelectMany(j => j.Result).ToArray();
    }

    private static string FormatDuration(double seconds) => seconds > 0 && double.IsFinite(seconds)
        ? $"{(int)seconds / 60:00}:{(int)seconds % 60:00}" : "--:--";

    public async Task ClearAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ++_revision;
            _cache = null;
            _next = null;
            await _history.ClearAsync().ConfigureAwait(false);
            if (File.Exists(_path)) File.Delete(_path);
        }
        finally { _gate.Release(); }
    }
}
