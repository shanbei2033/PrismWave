using System.Net;
using System.Text;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit;
using static PrismWave_WinUI.Tests.ListeningHistoryTests;

namespace PrismWave_WinUI.Tests;

public sealed class MusicRecommendationTests : IDisposable
{
    private readonly TestSupport.TemporaryMusicLibrary _library = new();
    private string _dir => _library.Root;
    public void Dispose() => _library.Dispose();
    private readonly ListeningClock _clock = new();
    private static readonly DateOnly Today = new(2026, 12, 13);
    private readonly MusicPreferenceService _prefs = new();
    private static HomeTrackModel Candidate(int i) => new($"歌曲 {i}", $"艺人 {i}", "", "02:00", "Online", null);
    private static HomeSectionModel Section(string id, params HomeTrackModel[] songs) => new(id, id, "", songs);
    private static RecommendationRequest Request(params TrackModel[] favorites) => new(
        Section("top", Enumerable.Range(0, 100).Select(Candidate).ToArray()),
        [Section("global-hot", Enumerable.Range(0, 10).Select(Candidate).ToArray()),
         Section("style-rock", Enumerable.Range(90, 55).Select(Candidate).ToArray()),
         Section("style-pop", Enumerable.Range(145, 45).Select(Candidate).ToArray())], favorites, [], true);

    [Fact]
    public void CrossPlatformDuplicatesChartAndSkippedSongsExcludedEvenWhenScarce()
    {
        var track = Candidate(12) with { Artist = "艺人12 feat. ABC", Title = "歌曲 — 12", Provider = "qq", ProviderTrackId = "123" };
        var remix = track with { Title = "歌曲 12 (Live)", ProviderTrackId = "124" };
        var request = Request() with { Sections = [Section("style-rock", track, remix, remix with { Provider = "netease" },
            Candidate(104) with { Artist = "艺人 12" }, Candidate(105) with { Artist = "艺人 12" },
            Candidate(107), Candidate(108) with { Provider = "bilibili" }, Candidate(109) with { AudioUrl = "https://preview.example/clip" })] };
        var skip = new ListeningEntry(new("歌曲 107", "艺人 107", null, null, 0), Today, 0, true);
        var batch = RecommendationMixer.Mix(request, _prefs.Calculate(request, [skip, skip], Today), [], [], 3);
        Assert.Equal(3, batch.Tracks.Count);
        Assert.Equal(3, batch.Tracks.Select(RecommendationIdentity.Key).Distinct().Count());
        Assert.DoesNotContain(batch.Tracks, t => t.Title is "歌曲 — 12" or "歌曲 107" or "歌曲 108");
        Assert.All(batch.Tracks, t => Assert.Null(t.AudioUrl));
        Assert.NotEqual(RecommendationIdentity.Key(remix), RecommendationIdentity.Key(track));
    }

    [Fact]
    public void ProviderAliasesRespectTheChartBatchAndRecentExclusions()
    {
        var song = Candidate(102) with { Provider = "netease", ProviderTrackId = "17" };
        var alias = Candidate(103) with { Provider = "NetEase Cloud Music", ProviderTrackId = "17" };
        var other = Candidate(104) with { Provider = "migu", ProviderTrackId = "17" };
        var request = Request() with { Sections = [Section("only", song, alias, other)] };
        var prefs = _prefs.Calculate(request, [], Today);
        var batch = RecommendationMixer.Mix(request, prefs, [], [], 10);
        Assert.Equal(2, batch.Tracks.Count);
        Assert.Contains(other, batch.Tracks);
        var chart = request with { Top = Section("top", song) };
        Assert.Equal(other, Assert.Single(RecommendationMixer.Mix(chart, prefs, [], [], 7).Tracks));
        var more = request with { Sections = [Section("more", [alias, .. Enumerable.Range(200, 10).Select(Candidate)])] };
        var next = RecommendationMixer.Mix(more, prefs, [], [RecommendationIdentity.Keys(song).ToArray()], 3);
        Assert.DoesNotContain(alias, next.Tracks);
        Assert.Equal(10, next.Tracks.Count);
    }

    [Fact]
    public void FallbackSongsDoNotClaimToBeBasedOnUnmatchedFavorites()
    {
        var request = Request(Song(1) with { Genre = null });
        var prefs = _prefs.Calculate(request, [], Today);
        var batch = RecommendationMixer.Mix(request, prefs, [], [], 5);
        Assert.Equal(10, batch.Tracks.Count);
        Assert.Equal(RecommendationReason.Explore, batch.Reason);
        Assert.Null(batch.Detail);
    }

    [Fact]
    public void MixHonorsQuotasAndAvoidsSavedAndRepeatedArtists()
    {
        var request = Request(Song(1), Song(2), Song(3));
        var pool = Enumerable.Range(1, 8).Select(i => new OnlineSuggestion(Candidate(i + 200), true, "歌手 1", 10))
            .Concat(Enumerable.Range(1, 3).Select(i => new OnlineSuggestion(Candidate(i + 300) with { Artist = $"歌手 {i}" }, false, $"歌手 {i}", 10)))
            .Append(new OnlineSuggestion(Candidate(1) with { Title = "歌 1", Artist = "歌手 1" }, false, "歌手 1", 100)).ToArray();
        var batch = RecommendationMixer.Mix(request, _prefs.Calculate(request, [], Today), pool, [], 5);
        Assert.Equal(10, batch.Tracks.Count);
        Assert.Equal(5, batch.Tracks.Count(t => t.Title.StartsWith("歌曲 2")));
        Assert.Equal(3, batch.Tracks.Count(t => t.Title.StartsWith("歌曲 3")));
        Assert.Equal(2, batch.Tracks.Count(t => t.Genre == "rock"));
        Assert.Equal(RecommendationReason.Artist, batch.Reason);
        Assert.Equal("歌手 1", batch.Detail);
        Assert.True(batch.Tracks.Select(t => t.Artist).Distinct().Count() >= 6);
    }

    [Fact]
    public async Task FourFreshBatchesSurviveRestartAndExcludeAllTop100()
    {
        var source = new Source();
        var request = Request();
        var service = Service(source);
        var seen = new HashSet<string>();
        for (var i = 0; i < 4; i++)
        {
            if (i == 2) service = Service(source);
            var batch = Assert.Single(await Collect(service, request with { NextBatch = i > 0 }));
            Assert.Equal(RecommendationReason.Discover, batch.Reason);
            Assert.Equal(10, batch.Tracks.Count);
            Assert.Equal(2, batch.Tracks.Select(t => t.Genre).Distinct().Count());
            foreach (var t in batch.Tracks)
            {
                Assert.True(seen.Add(t.Title));
                Assert.DoesNotContain(request.Top.Tracks, top => top.Title == t.Title);
            }
            Assert.Equal(batch.Tracks.ToArray(), (await Collect(Service(source), request)).Single().Tracks.ToArray());
        }
        Assert.Equal(0, source.Calls);
        await service.ClearAsync();
    }

    [Fact]
    public async Task WarmCacheDoesNotFetchUntilNewDayAndClearResetsBothFiles()
    {
        var source = new Source();
        var service = Service(source);
        var request = Request(Song(1), Song(2), Song(3), Song(4));
        var batches = await Collect(service, request);
        Assert.Equal(2, batches.Count);
        Assert.Contains(batches.Last().Tracks, t => t.Provider == "netease");
        Assert.InRange(source.Peak, 1, 3);
        Assert.Equal(7, source.Calls);
        var fresh = Service(source);
        var cached = Assert.Single(await Collect(fresh, request));
        Assert.Equal(batches.Last().Tracks.ToArray(), cached.Tracks.ToArray());
        Assert.Equal(7, source.Calls);
        _clock.Advance(TimeSpan.FromDays(1));
        await Collect(fresh, request);
        Assert.Equal(14, source.Calls);
        var json = await File.ReadAllTextAsync(Path.Combine(_dir, "home.json"));
        Assert.DoesNotContain("private-song", json);
        Assert.DoesNotContain("audio.test", json);
        await fresh.ClearAsync();
        Assert.Empty(Directory.EnumerateFiles(_dir));
        var offline = Assert.Single(await Collect(fresh, request with { Online = false }));
        Assert.Equal(10, offline.Tracks.Count);
        Assert.Equal(14, source.Calls);
        await fresh.ClearAsync();
    }

    [Fact]
    public async Task OfflineDayChangeRefreshesSuggestionsOnceWhenBackOnline()
    {
        var source = new Source();
        var service = Service(source);
        var request = Request(Song(1));
        await Collect(service, request);
        Assert.Equal(2, source.Calls);
        _clock.Advance(TimeSpan.FromDays(1));
        var offline = Assert.Single(await Collect(service, request with { Online = false }));
        Assert.Equal(10, offline.Tracks.Count);
        Assert.Equal(2, source.Calls);
        var fresh = Service(source);
        await Collect(fresh, request);
        Assert.Equal(4, source.Calls);
        Assert.Single(await Collect(fresh, request));
        Assert.Equal(4, source.Calls);
        await fresh.ClearAsync();
    }

    [Fact]
    public async Task ChangingBatchOrClearingAfterPreviewInvalidatesPendingLookup()
    {
        var source = new Source();
        var service = Service(source);
        var request = Request(Song(1));
        await using var first = service.RecommendAsync(request, default).GetAsyncEnumerator();
        Assert.True(await first.MoveNextAsync());
        await using var second = service.RecommendAsync(request with { NextBatch = true }, default).GetAsyncEnumerator();
        Assert.True(await second.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.DoesNotContain(second.Current.Tracks, t => first.Current.Tracks.Contains(t));
        Assert.False(await first.MoveNextAsync());
        await service.ClearAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(await second.MoveNextAsync());
        Assert.Empty(Directory.EnumerateFiles(_dir));
        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public async Task EmptySimilarResponseKeepsArtistAndStyleCandidates()
    {
        var source = new Source { NoSimilar = true };
        var service = Service(source);
        var batch = (await Collect(service, Request(Song(1)))).Last();
        Assert.Contains(batch.Tracks, t => t.Artist == "歌手 1");
        Assert.Contains(batch.Tracks, t => t.Genre == "rock");
        Assert.All(batch.Tracks.GroupBy(t => t.Artist), g => Assert.True(g.Count() <= 2));
        await service.ClearAsync();
    }

    [Fact]
    public async Task TimeoutAndDamagedCacheStillReturnLocalTracksAndCancellationStopsUpdates()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "home.json"), "{malformed");
        await File.WriteAllTextAsync(Path.Combine(_dir, "listening.json"), "[null]");
        var source = new Source { Delay = TimeSpan.FromSeconds(15) };
        var service = new MusicRecommendationService(new ListeningHistoryService(_dir, _clock), _prefs, source, _dir, _clock)
            { NetworkBudget = TimeSpan.FromMilliseconds(100) };
        var request = Request(Song(1));
        var timeout = await Collect(service, request).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(10, timeout.Last().Tracks.Count);
        using var cancel = new CancellationTokenSource();
        await using (var e = service.RecommendAsync(request with { Refresh = true }, cancel.Token).GetAsyncEnumerator())
        {
            Assert.True(await e.MoveNextAsync());
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => e.MoveNextAsync().AsTask());
        }
        await service.ClearAsync();
    }

    [Theory]
    [InlineData("347230", true, 1)]
    [InlineData(null, true, 2)]
    [InlineData(null, false, 1)]
    public async Task NeteaseUsesKnownIdOrOnlyAnExactCrossProviderMatch(string? id, bool match, int calls)
    {
        var handler = new Handler(match);
        using var http = new HttpClient(handler);
        var provider = new OnlineProviderService(http);
        var output = await provider.SimilarAsync(new("晴天", "周杰伦", null, id, 200), CancellationToken.None);
        Assert.Equal(calls, handler.Paths.Count);
        if (!match) { Assert.Empty(output); return; }
        Assert.Contains("simiSong?songid=347230", handler.Paths.Last());
        var song = Assert.Single(output);
        Assert.Equal("林俊杰", song.Artist);
        Assert.Equal(222, song.DurationSeconds);
        Assert.Equal("100", song.ProviderTrackId);
        Assert.Null(song.DirectAudioUrl);
    }

    private sealed class Handler(bool match) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Paths.Add(uri.PathAndQuery);
            var payload = uri.AbsolutePath.EndsWith("simiSong")
                ? """{"songs":[{"id":100,"name":"江南","duration":222000,"artists":[{"name":"林俊杰"}],"album":{"name":"江南","picUrl":"https://example.test/a.jpg"}}]}"""
                : """{"result":{"songs":[{"id":347230,"name":"晴天","dt":200000,"ar":[{"name":"周杰伦"}]}]}}""".Replace("周杰伦", match ? "周杰伦" : "其他歌手");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") });
        }
    }

    private MusicRecommendationService Service(Source source) => new(new ListeningHistoryService(_dir, _clock), _prefs, source, _dir, _clock);
    private static async Task<List<RecommendationBatch>> Collect(MusicRecommendationService service, RecommendationRequest request)
    {
        var result = new List<RecommendationBatch>();
        await foreach (var batch in service.RecommendAsync(request, CancellationToken.None)) result.Add(batch);
        return result;
    }

    private sealed class Source : IRecommendationSource
    {
        public int Calls, Peak;
        private int _active;
        public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(15);
        public bool NoSimilar { get; init; }
        public Task<IReadOnlyList<OnlineProviderTrackModel>> SimilarAsync(MusicSeed seed, CancellationToken token) => Query(seed.Artist, true, token);
        public Task<IReadOnlyList<OnlineProviderTrackModel>> ByArtistAsync(string artist, CancellationToken token) => Query(artist, false, token);
        private async Task<IReadOnlyList<OnlineProviderTrackModel>> Query(string artist, bool similar, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            var active = Interlocked.Increment(ref _active);
            lock (this) Peak = Math.Max(Peak, active);
            try
            {
                await Task.Delay(Delay, token);
                if (similar && NoSimilar) return [];
                return Enumerable.Range(0, 6).Select(i => new OnlineProviderTrackModel("netease", $"{artist}-{similar}-{i}",
                    $"新歌 {artist} {similar} {i}", similar ? $"新歌手 {i}" : artist, "", 223, DirectAudioUrl: "https://audio.test/play")).ToArray();
            }
            finally { Interlocked.Decrement(ref _active); }
        }
    }
}
