using System.Net;
using System.Net.Http.Headers;
using System.Text;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class GdStudioCircuitGuardTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        $"PrismWaveGdStudioTests-{Guid.NewGuid():N}");

    public GdStudioCircuitGuardTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    [Fact]
    public async Task AcquireSlotAsync_EnforcesMaxConcurrencyOfTwoAndDoubleDisposeIsIdempotent()
    {
        Assert.Equal(2, GdStudioCircuitGuard.DefaultMaxConcurrency);
        var guard = new GdStudioCircuitGuard();

        var lease1 = await guard.AcquireSlotAsync();
        var lease2 = await guard.AcquireSlotAsync();

        var thirdTask = guard.AcquireSlotAsync();
        await Task.Delay(30);
        Assert.False(thirdTask.IsCompleted);

        // Double-disposing lease1 must release only 1 slot, not 2.
        lease1.Dispose();
        lease1.Dispose();

        var lease3 = await thirdTask.WaitAsync(TimeSpan.FromSeconds(1));

        var fourthTask = guard.AcquireSlotAsync();
        await Task.Delay(30);
        Assert.False(fourthTask.IsCompleted);

        lease2.Dispose();
        var lease4 = await fourthTask.WaitAsync(TimeSpan.FromSeconds(1));

        lease3.Dispose();
        lease4.Dispose();
    }

    [Fact]
    public async Task RateLimit429_SharedAcrossOnlineProviderServiceAndLyricsService_IsolatesPlaybackLane()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero));
        var sharedGuard = new GdStudioCircuitGuard(timeProvider: clock);
        var handler = new GdStudioRateLimitHandler();
        using var httpClient = new HttpClient(handler);

        var providerService = new OnlineProviderService(
            httpClient,
            clock,
            gdStudioGuard: sharedGuard);

        var settings = new FakeSettingsService(CreateGdStudioOnlyLyricsSettings());
        var lyricsService = new LyricsService(
            settings,
            httpClient,
            _tempDirectory,
            itunesCatalog: null,
            communityTtml: null,
            cooldown: null,
            navidromeService: null,
            gdStudioGuard: sharedGuard);

        var track = new TrackModel(
            "gd-track-1",
            "online://kuwo/gd-track-1",
            "Test Song",
            "Test Artist",
            "Test Album",
            "04:00",
            null,
            IsRemote: true,
            Provider: "kuwo",
            DurationSeconds: 240);

        // 1. Metadata 429 (Retry-After: 45s) inside OnlineProviderService trips shared metadata/lyrics cooldown.
        handler.ThrottleMetadata = true;
        var searchResults = await providerService.SearchProviderAsync("Test Song Test Artist", "kuwo");
        Assert.Empty(searchResults);
        Assert.True(sharedGuard.IsDeferred(isPlayback: false));
        Assert.False(sharedGuard.IsDeferred(isPlayback: true));
        Assert.Equal(1, handler.MetadataCalls);

        // 2. LyricsService shares the exact same guard and immediately skips GDStudio HTTP calls during cooldown.
        var lyricSearchDuringCooldown = await lyricsService.SearchOnlineLyricsAsync(track, "Test Song Test Artist");
        Assert.Empty(lyricSearchDuringCooldown);
        Assert.Equal(1, handler.MetadataCalls);

        // 3. Active playback resolution (types=url) remains unblocked while metadata/lyrics are cooling down.
        var playbackResolved = await providerService.ResolveAsync("kuwo", "full-track", durationSeconds: 240);
        Assert.NotNull(playbackResolved);
        Assert.Equal("https://cdn.example.test/kuwo-full.mp3", playbackResolved.PlaybackUrl);
        Assert.Equal(1, handler.PlaybackCalls);

        // 4. After 45s Retry-After expires, LyricsService hitting 429 immediately defers OnlineProviderService metadata too.
        clock.Advance(TimeSpan.FromSeconds(46));
        Assert.False(sharedGuard.IsDeferred(isPlayback: false));

        var lyricAfterExpiry = await lyricsService.SearchOnlineLyricsAsync(track, "Test Song Test Artist");
        Assert.Empty(lyricAfterExpiry);
        Assert.True(sharedGuard.IsDeferred(isPlayback: false));
        var callsAfterLyrics429 = handler.MetadataCalls;
        Assert.True(callsAfterLyrics429 >= 2);

        // OnlineProviderService metadata search immediately short-circuits with zero new GDStudio HTTP requests.
        var searchBlockedByLyrics429 = await providerService.SearchProviderAsync("Another Song", "kuwo");
        Assert.Empty(searchBlockedByLyrics429);
        Assert.Equal(callsAfterLyrics429, handler.MetadataCalls);

        // 5. After cooldown expires again and server recovers, metadata search resumes cleanly.
        clock.Advance(TimeSpan.FromSeconds(46));
        handler.ThrottleMetadata = false;
        var recovered = await providerService.SearchProviderAsync("Recovered Song", "kuwo");
        Assert.NotEmpty(recovered);
        Assert.True(handler.MetadataCalls > callsAfterLyrics429);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private static SettingsSnapshot CreateGdStudioOnlyLyricsSettings() => new(
        "zh-CN",
        true,
        true,
        AudioOutputPolicy.WasapiSharedId,
        "auto",
        true,
        220,
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        new FlutterPreferencesMigrationResult(string.Empty, false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()),
        AmllLyricsEnabled: false,
        LunaBeatLyricsEnabled: false,
        ZennmnLyricsEnabled: false,
        NetEaseLyricsEnabled: false,
        QqLyricsEnabled: false,
        KugouLyricsEnabled: false,
        LrcLibLyricsEnabled: false,
        GdStudioLyricsEnabled: true);

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class FakeSettingsService(SettingsSnapshot current) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = current;
        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class GdStudioRateLimitHandler : HttpMessageHandler
    {
        private int _metadataCalls;
        private int _playbackCalls;

        public bool ThrottleMetadata { get; set; }
        public int MetadataCalls => Volatile.Read(ref _metadataCalls);
        public int PlaybackCalls => Volatile.Read(ref _playbackCalls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (!GdStudioCircuitGuard.IsGdStudioHost(uri))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            if (GdStudioCircuitGuard.IsPlaybackRequest(uri))
            {
                Interlocked.Increment(ref _playbackCalls);
                return Task.FromResult(JsonOk("""{"url":"https://cdn.example.test/kuwo-full.mp3","br":320,"size":9600}"""));
            }

            Interlocked.Increment(ref _metadataCalls);
            if (ThrottleMetadata)
            {
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(45));
                return Task.FromResult(response);
            }

            return Task.FromResult(JsonOk("""
                [
                  {
                    "id": "kw-101",
                    "name": "Recovered Song",
                    "artist": ["Test Artist"],
                    "album": "Test Album",
                    "pic_id": "pic-1",
                    "lyric_id": "kw-101",
                    "source": "kuwo"
                  }
                ]
                """));
        }

        private static HttpResponseMessage JsonOk(string json) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }
}
