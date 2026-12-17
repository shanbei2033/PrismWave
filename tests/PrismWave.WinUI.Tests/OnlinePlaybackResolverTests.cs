using System.Diagnostics;
using System.Net;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit;
using Xunit.Abstractions;

namespace PrismWave_WinUI.Tests;

public sealed class OnlinePlaybackResolverTests(ITestOutputHelper output)
{
    private static readonly TrackModel Track = new("id", "online://test/pinned", "Song", "Artist", "Album",
        "03:00", null, true, "test", DurationSeconds: 180);

    [Fact]
    public async Task ExhaustedSourcesUseOnlyExistingSameRecordingAndRespectExclusions()
    {
        var file = Path.GetTempFileName();
        try
        {
            var local = Track with { Path = file, Id = "local", IsRemote = false, DurationSeconds = 181 };
            var library = new List<TrackModel> { local with { Title = "Song (Live)" }, local with { Artist = "Cover" },
                local with { DurationSeconds = 189 }, local with { Path = file + ".missing" } };
            var resolver = new OnlinePlaybackResolver(new OnlineProviderService(adapters: []), () => library);
            Assert.Null(await resolver.ResolveAsync(Track));
            library.Add(local);
            var resolved = await resolver.ResolveAsync(Track);
            Assert.NotNull(resolved);
            Assert.Equal(file, new Uri(resolved.PlaybackUrl).LocalPath);
            Assert.Null(await resolver.ResolveNextAsync(Track, new HashSet<string> { resolved.CandidateKey! }, 2));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task CompatibilityOutageDoesNotRepeatAcrossProvidersOrBlockOfficialStreams()
    {
        var handler = new OutageHandler();
        using var http = new HttpClient(handler);
        var providers = new OnlineProviderService(http);
        Assert.Null(await providers.ResolveAsync("netease", "65355"));
        Assert.Null(await providers.ResolveAsync("kugou", "missing"));
        Assert.Equal(1, handler.CompatibilityRequests);
        Assert.NotNull(await providers.ResolveAsync("netease", "available"));
    }

    private sealed class OutageHandler : HttpMessageHandler
    {
        public int CompatibilityRequests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "music-api.gdstudio.xyz")
            {
                CompatibilityRequests++;
                throw new HttpRequestException("offline");
            }
            var json = uri.Query.Contains("id=available") ? """{"data":[{"url":"https://audio.test/song.mp3"}]}"""
                : """{"data":[{"url":null,"code":-110,"fee":1}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Fact]
    public async Task SlowFailedPinOverlapsFallbackWithoutResolvingThePinTwice()
    {
        var adapter = new SlowAdapter { SearchDelay = 1000, PinnedDelay = 1200 };
        var resolver = new OnlinePlaybackResolver(new OnlineProviderService(adapters: [adapter]));
        var timer = Stopwatch.StartNew();
        var result = await resolver.ResolveAsync(Track);
        output.WriteLine($"pin 1200 ms + search 1000 ms: {timer.ElapsedMilliseconds} ms");
        Assert.Equal("test:other", result?.CandidateKey);
        Assert.Equal(1, adapter.PinnedCalls);
        Assert.True(adapter.SearchOverlapped);
    }

    [Fact]
    public async Task StalledAnonymousPinDoesNotHoldReadyAlternativeUntilTimeout()
    {
        var adapter = new SlowAdapter { PinnedDelay = 10000 };
        var resolver = new OnlinePlaybackResolver(new OnlineProviderService(adapters: [adapter]));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Assert.Equal("test:other", (await resolver.ResolveAsync(Track, timeout.Token))?.CandidateKey);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(900, 1)]
    public async Task PlayablePinKeepsPriority(int delay, int searches)
    {
        var adapter = new SlowAdapter { PinnedDelay = delay, PinnedPlayable = true };
        var resolver = new OnlinePlaybackResolver(new OnlineProviderService(adapters: [adapter]));
        var result = await resolver.ResolveAsync(Track);
        Assert.Equal("test:pinned", result?.CandidateKey);
        Assert.Equal(searches, adapter.SearchCalls);
    }

    [Fact]
    public async Task CachedSearchResolutionRespectsQualityChanges()
    {
        var quality = OnlineQualityPreference.Standard;
        var adapter = new SlowAdapter();
        var service = new OnlineProviderService(adapters: [adapter], qualityPreference: () => quality);
        Assert.Equal(quality, (await service.SearchAndResolveAsync(Track))?.Quality);
        quality = OnlineQualityPreference.Lossless;
        Assert.Equal(quality, (await service.SearchAndResolveAsync(Track))?.Quality);
        Assert.Equal(1, adapter.SearchCalls);
    }

    [Fact]
    public async Task PlaybackSkipsCoverRequestsButRegularSearchStillEnrichesCachedRows()
    {
        var handler = new CoverHandler();
        using var client = new HttpClient(handler);
        var service = new OnlineProviderService(client);
        var result = await service.SearchAndResolveAsync(Track);
        Assert.Equal("kuwo", result?.Provider);
        Assert.Equal(0, handler.CoverCalls);
        var rows = await service.SearchProviderAsync("Song Artist", "kuwo");
        Assert.Equal(10, rows.Count);
        Assert.All(rows, row => Assert.Equal("https://cover.test/image.jpg", row.CoverUrl));
        Assert.Equal(10, handler.CoverCalls);
        Assert.Equal(1, handler.SearchCalls);
    }

    private sealed class CoverHandler : HttpMessageHandler
    {
        public int CoverCalls { get; private set; }
        public int SearchCalls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            string json;
            if (uri.Query.Contains("types=search&source=kuwo"))
            {
                SearchCalls++;
                json = System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(1, 10)
                    .Select(id => new { id, name = "Song", artist = new[] { "Artist" } }));
            }
            else if (uri.Query.Contains("types=pic"))
            {
                CoverCalls++;
                json = """{"url":"https://cover.test/image.jpg"}""";
            }
            else if (uri.AbsolutePath.EndsWith("/music/playUrl"))
            {
                json = """{"data":{"url":"https://audio.test/song.mp3"}}""";
            }
            else return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    private sealed class SlowAdapter : IOnlineMusicProviderAdapter
    {
        public string ProviderKey => "test";
        public int PinnedDelay { get; init; }
        public bool PinnedPlayable { get; init; }
        public int SearchDelay { get; init; }
        public int SearchCalls { get; private set; }
        public int PinnedCalls { get; private set; }
        public bool SearchOverlapped { get; private set; }
        private volatile bool _pending;

        public async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(string query, CancellationToken cancellationToken)
        {
            SearchCalls++;
            SearchOverlapped = _pending;
            await Task.Delay(SearchDelay, cancellationToken);
            return [new("test", "pinned", "Song", "Artist", "Album", 180), new("test", "other", "Song", "Artist", "Album", 180)];
        }

        public async Task<OnlinePlaybackResolution?> ResolveAsync(OnlineProviderResolveContext context, CancellationToken cancellationToken)
        {
            if (context.ProviderTrackId == "pinned")
            {
                PinnedCalls++;
                _pending = true;
                try { await Task.Delay(PinnedDelay, cancellationToken); }
                finally { _pending = false; }
                if (!PinnedPlayable) return null;
            }
            return new($"https://audio.test/{context.ProviderTrackId}.mp3", ProviderKey, context.ProviderTrackId,
                Quality: context.QualityPreference);
        }
    }
}
