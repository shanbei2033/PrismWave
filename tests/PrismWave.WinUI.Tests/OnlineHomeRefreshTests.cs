using System.Collections.Concurrent;
using Xunit;
using System.Diagnostics;
using System.Text.Json;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit.Abstractions;

namespace PrismWave.WinUI.Tests;

public sealed class OnlineHomeRefreshTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("PrismWave-Home-").FullName;
    private string Bundle => Path.Combine(_root, "bundle.json");
    private string Latest => Path.Combine(_root, "home.json");
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date);
    private string Dated(DateOnly date) => Path.Combine(_root, FormattableString.Invariant($"home-{date:yyyy-MM-dd}.json"));
    private static string Feed(DateOnly date, string title = "Top", int count = 1) => JsonSerializer.Serialize(new
    {
        schemaVersion = 8, editionDate = date, generatedAt = date.ToDateTime(new TimeOnly(8, 0), DateTimeKind.Utc),
        topPlaylist = new { tracks = Enumerable.Range(1, count).Select(i => new { title, artist = "Artist", durationMs = 123000, providerTrackId = i.ToString() }) },
        sections = new[] { new { id = "style-rock", tracks = new[] { new { title = "B", artist = "J" } } } },
        albumRecommendations = new[] { new { albumId = 1, name = "Album", artist = "J", size = 8 } }
    });

    [Fact]
    public async Task TodayCacheUsesSingleSnapshot()
    {
        var path = Dated(Today);
        File.WriteAllText(path, Feed(Today, count: 100));
        using var client = new HttpClient(new Handler((_, _) => throw new HttpRequestException()));
        OnlineHomeService Create() => new(new Dispatcher(), client, _root, Bundle);
        var service = Create();
        await service.InitialRefresh;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) service = Create();
        var startup = (GC.GetAllocatedBytesForCurrentThread() - before) / 20;
        var top = service.TopPlaylist;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) await service.RefreshAsync();
        var refresh = (GC.GetAllocatedBytesForCurrentThread() - before) / 20;
        output.WriteLine($"100 tracks, bytes/op: startup={startup}, warm refresh={refresh}");
        Assert.Same(top, service.TopPlaylist);
        Assert.Equal(100, top.Tracks.Count);
        Assert.Equal("rock", service.Sections.Single().Tracks.Single().Genre);
        Assert.Single(service.Albums);
    }

    private void SeedStaleBundle() => File.WriteAllText(Bundle, Feed(Today.AddDays(-2), "bundle"));

    [Fact]
    public async Task FastCdnWinsAgainstBlockedRaw()
    {
        SeedStaleBundle();
        var json = Feed(Today);
        using var client = new HttpClient(new Handler(async (uri, token) =>
        {
            if (uri.Host == "raw.githubusercontent.com")
            {
                await Task.Delay(1200, token);
                throw new HttpRequestException();
            }
            await Task.Delay(25, token);
            return Reply(json);
        }));
        var watch = Stopwatch.StartNew();
        var service = new OnlineHomeService(new Dispatcher(), client, _root, Bundle);
        await service.InitialRefresh;
        output.WriteLine($"raw 1200ms failure, CDN 25ms success: {watch.ElapsedMilliseconds} ms");
        Assert.Contains("jsdelivr.net", service.SourcePath);
        Assert.True(watch.ElapsedMilliseconds < 900, $"Expected CDN race to beat blocked raw, took {watch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task DualJsDelivrCdnsRaceAtZeroMsAheadOfStaggeredOrigin()
    {
        SeedStaleBundle();
        var json = Feed(Today, "fastly-win");
        var hosts = new ConcurrentQueue<string>();
        using var client = new HttpClient(new Handler(async (uri, token) =>
        {
            hosts.Enqueue(uri.Host);
            if (uri.Host == "fastly.jsdelivr.net")
            {
                await Task.Delay(15, token);
                return Reply(json);
            }

            if (uri.Host == "cdn.jsdelivr.net")
            {
                await Task.Delay(160, token);
                return Reply(Feed(Today, "cdn-slower"));
            }

            await Task.Delay(20, token);
            return Reply(Feed(Today, "origin"));
        }));

        var service = new OnlineHomeService(new Dispatcher(), client, _root, Bundle);
        await service.InitialRefresh;

        Assert.Contains("fastly.jsdelivr.net", service.SourcePath);
        Assert.Equal("fastly-win", service.TopPlaylist.Tracks.Single().Title);
        var seen = hosts.ToArray();
        Assert.Contains("fastly.jsdelivr.net", seen);
        Assert.Contains("cdn.jsdelivr.net", seen);
        Assert.DoesNotContain("raw.githubusercontent.com", seen);
    }

    [Fact]
    public async Task BothJsDelivrCdnsFailingEarlyWakesOriginImmediately()
    {
        SeedStaleBundle();
        var json = Feed(Today, "origin-rescue");
        var hosts = new ConcurrentQueue<string>();
        using var client = new HttpClient(new Handler((uri, _) =>
        {
            hosts.Enqueue(uri.Host);
            if (uri.Host.EndsWith("jsdelivr.net", StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpRequestException("CDN unavailable");
            }

            return Task.FromResult(Reply(json));
        }));

        var watch = Stopwatch.StartNew();
        var service = new OnlineHomeService(new Dispatcher(), client, _root, Bundle);
        await service.InitialRefresh;
        watch.Stop();

        Assert.Contains("raw.githubusercontent.com", service.SourcePath);
        Assert.Equal("origin-rescue", service.TopPlaylist.Tracks.Single().Title);
        Assert.Contains("cdn.jsdelivr.net", hosts);
        Assert.Contains("fastly.jsdelivr.net", hosts);
        Assert.Contains("raw.githubusercontent.com", hosts);
        Assert.True(watch.ElapsedMilliseconds < 260, $"Expected origin wakeup before 300ms stagger, took {watch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task OfflinePrefersNewestValidCacheDespiteCorruptTodayAndStaleAlias()
    {
        File.WriteAllText(Dated(Today), "{");
        File.WriteAllText(Latest, Feed(Today.AddDays(-3), "stale"));
        File.WriteAllText(Dated(Today.AddDays(-1)), Feed(Today.AddDays(-1), "yesterday"));
        using var client = new HttpClient(new Handler((_, _) => throw new HttpRequestException()));
        var service = new OnlineHomeService(new Dispatcher(), client, _root, Bundle);
        await service.InitialRefresh;
        Assert.Equal("yesterday", service.TopPlaylist.Tracks.Single().Title);
        Assert.True(service.RecommendationsPendingGeneration);
        Assert.False(service.IsRefreshing);
    }

    [Fact]
    public async Task StaleCdnDoesNotMaskNewerOriginOrOverwriteTodayOnForcedRefresh()
    {
        SeedStaleBundle();
        var stale = Feed(Today.AddDays(-1));
        var origin = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new Handler((uri, _) => uri.Host.EndsWith("jsdelivr.net", StringComparison.OrdinalIgnoreCase)
            ? Task.FromResult(Reply(stale)) : origin.Task));
        var service = new OnlineHomeService(new Dispatcher(), client, _root, Bundle);
        Assert.False(service.InitialRefresh.IsCompleted);
        origin.SetResult(Reply(Feed(Today, "current")));
        await service.InitialRefresh;
        var top = service.TopPlaylist;
        origin = new();
        origin.SetResult(Reply(stale));
        await service.RefreshAsync(force: true);
        Assert.Same(top, service.TopPlaylist);
        Assert.Equal("current", top.Tracks.Single().Title);
        Assert.Contains("current", File.ReadAllText(Latest));
    }

    [Fact]
    public async Task CancellationStopsBothTransportsAndReleasesRefreshGate()
    {
        File.WriteAllText(Latest, Feed(Today));
        var stopped = 0;
        using var client = new HttpClient(new Handler(async (_, token) =>
        {
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { Interlocked.Increment(ref stopped); }
            return Reply("{}");
        }));
        var service = new OnlineHomeService(new Dispatcher(), client, _root, Bundle);
        using var cancel = new CancellationTokenSource();
        var refresh = service.RefreshAsync(true, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        await service.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref stopped) == 2, 2000));
        Assert.False(service.IsRefreshing);
    }

    [Fact]
    public async Task CacheWriteFailureStillDisplaysFreshData()
    {
        SeedStaleBundle();
        File.WriteAllText(Latest, "not a directory");
        using var client = new HttpClient(new Handler((_, _) => Task.FromResult(Reply(Feed(Today)))));
        var service = new OnlineHomeService(new Dispatcher(), client, Latest, Bundle);
        await service.InitialRefresh;
        Assert.Null(service.Error);
        Assert.Single(service.TopPlaylist.Tracks);
    }

    [Fact]
    public async Task TimeoutAndInvalidEditionPreserveBundledFallback()
    {
        File.WriteAllText(Bundle, Feed(Today.AddDays(-1), "bundle"));
        using var client = new HttpClient(new Handler((uri, _) => uri.Host == "cdn.jsdelivr.net"
            ? Task.FromResult(Reply(Feed(Today.AddDays(1)))) : throw new TaskCanceledException()));
        var service = new OnlineHomeService(new Dispatcher(), client, _root, Bundle);
        await service.InitialRefresh;
        Assert.Equal("bundle", service.TopPlaylist.Tracks.Single().Title);
        Assert.False(File.Exists(Latest));
    }

    private static HttpResponseMessage Reply(string json) => new() { Content = new StringContent(json) };
    private sealed class Handler(Func<Uri, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request.RequestUri!, token);
    }
    private sealed class Dispatcher : IUiDispatcher
    {
        public bool HasThreadAccess => true;
        public void Enqueue(Action action) => action();
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => throw new NotSupportedException();
    }
    public void Dispose() => Directory.Delete(_root, recursive: true);
}
