using System.Net;
using System.Text;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Hits;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class HitsServiceTests : IDisposable
{
    private readonly string _cacheDirectory = Path.Combine(Path.GetTempPath(), $"PrismWaveHitsTests-{Guid.NewGuid():N}");

    [Fact]
    public async Task DailySchedule_RejectsBrokenFastestResponseAndReusesOnlySameUtcEdition()
    {
        var handler = new DailyHandler(CreateSchedule());
        using var client = new HttpClient(handler);
        var manifest = new Uri("https://raw.githubusercontent.com/shanbei2033/prismwave-hits/main/latest.json");
        var service = new HitsService(client, manifest, _cacheDirectory);
        var now = DateTimeOffset.Parse("2026-07-10T10:01:00Z");
        await service.RefreshAsync(now);
        Assert.True(service.Current.IsAvailable);
        Assert.All(handler.Requests, uri => Assert.EndsWith("/schedules/2026-07-10.json", uri.AbsolutePath));
        var count = handler.Requests.Count;
        Assert.True(count > 0);
        await service.RefreshAsync(now.AddSeconds(10));
        Assert.Equal(70, service.Current.PlaybackOffsetSeconds);
        var warm = new HitsService(client, manifest, _cacheDirectory);
        await warm.RefreshAsync(now.AddSeconds(15));
        Assert.Equal(75, warm.Current.PlaybackOffsetSeconds);
        Assert.True(warm.Current.UsingCache);
        Assert.Equal(count, handler.Requests.Count);
        await warm.RefreshAsync(now.AddDays(1));
        Assert.Equal("2026-07-11", warm.Current.EditionDate);
        Assert.False(warm.Current.UsingCache);
    }

    private sealed class DailyHandler(string schedule) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri);
            var text = uri.Host switch
            {
                "raw.githubusercontent.com" => "<html>offline</html>",
                "cdn.jsdelivr.net" => schedule.Replace("2026-07-10", "2026-07-09"),
                _ => schedule.Replace("2026-07-10", Path.GetFileNameWithoutExtension(uri.AbsolutePath))
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) });
        }
    }

    [Fact]
    public async Task SlowAudius_RequiresExactDomesticRecordingAndKeepsLiveIdentity()
    {
        var item = CreateScheduleItem("fast", "Current title", 75);
        item = item with { Track = item.Track with { Provider = "audius" } };
        var hits = new FakeHitsService(CreateReadySnapshot(item, 75));
        var playback = new FakeHitsPlaybackService { FailAudius = true };
        var viewModel = new HitsStatusViewModel(hits, playback, new FallbackProviders());
        await viewModel.PrepareHitsSessionCommand.ExecuteAsync(null);
        Assert.Equal(2, playback.PlayCallCount);
        Assert.Equal("migu", playback.PlayedTrack!.Provider);
        Assert.Equal(item.Track.Id, playback.PlayedTrack.Id);
        Assert.InRange(playback.PositionSeconds, 75, 78);
    }

    private sealed class FallbackProviders : IOnlineProviderService
    {
        public IReadOnlyList<string> SearchProviders => ["netease", "migu"];
        public void InvalidatePlaybackUrl(string playbackUrl) { }
        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>([
                new("netease", "a", "Current title", "Artist", "Album", 175),
                new("netease", "b", "Current title", "Different artist", "Album", 240),
                new("migu", "c", "Current title", "Artist", "Album", 240)
            ]);
        public Task<OnlinePlaybackResolution?> ResolveAsync(string provider, string providerTrackId,
            string? coverUrl = null, double durationSeconds = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult<OnlinePlaybackResolution?>(new("https://audio.test/resolved", provider, providerTrackId));
        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(TrackModel track, string? preferredProvider = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task RefreshAsync_ParsesScheduleAndResolvesCurrentTrack()
    {
        var handler = new HitsHttpMessageHandler(CreateManifest(), CreateSchedule());
        var service = new HitsService(
            new HttpClient(handler),
            new Uri("https://hits.test/latest.json"),
            _cacheDirectory);
        var now = DateTimeOffset.Parse("2026-07-10T10:01:00Z");

        await service.RefreshAsync(now);

        Assert.Equal(HitsStatusKind.Ready, service.Current.Status);
        Assert.Equal("Current song", service.Current.CurrentTrack!.Track.Title);
        Assert.Equal("Next song", service.Current.NextTrack!.Track.Title);
        Assert.Equal(60, service.Current.PlaybackOffsetSeconds);
        Assert.Equal("https://audio.test/current.flac", service.Current.CurrentTrack.Track.PlaybackUrl);
        Assert.False(service.Current.UsingCache);
    }

    [Theory]
    [InlineData("2026-07-10T10:05:30Z", HitsStatusKind.OffAir)]
    [InlineData("2026-07-10T12:00:00Z", HitsStatusKind.Standby)]
    public async Task UpdatePosition_MapsOffAirAndStandby(string timestamp, HitsStatusKind expected)
    {
        var service = new HitsService(
            new HttpClient(new HitsHttpMessageHandler(CreateManifest(), CreateSchedule())),
            new Uri("https://hits.test/latest.json"),
            _cacheDirectory);
        await service.RefreshAsync(DateTimeOffset.Parse("2026-07-10T10:01:00Z"));

        service.UpdatePosition(DateTimeOffset.Parse(timestamp));

        Assert.Equal(expected, service.Current.Status);
        Assert.Null(service.Current.CurrentTrack);
    }

    [Fact]
    public async Task RefreshAsync_UsesCachedBundleWhenRemoteFails()
    {
        var now = DateTimeOffset.Parse("2026-07-10T10:01:00Z");
        var warm = new HitsService(
            new HttpClient(new HitsHttpMessageHandler(CreateManifest(), CreateSchedule())),
            new Uri("https://hits.test/latest.json"),
            _cacheDirectory);
        await warm.RefreshAsync(now);
        var offline = new HitsService(
            new HttpClient(new FailingHttpMessageHandler()),
            new Uri("https://hits.test/latest.json"),
            _cacheDirectory);

        await offline.RefreshAsync(now);

        Assert.True(offline.Current.UsingCache);
        Assert.Equal(HitsStatusKind.Ready, offline.Current.Status);
        Assert.Equal("Current song", offline.Current.CurrentTrack!.Track.Title);
    }

    [Fact]
    public async Task RefreshAsync_UsesJsDelivrMirrorWhenRawGithubFails()
    {
        var manifest = CreateManifest().Replace(
            "https://hits.test/2026-07-10.json",
            "https://raw.githubusercontent.com/owner/repo/main/schedules/2026-07-10.json",
            StringComparison.Ordinal);
        var handler = new GithubMirrorHttpMessageHandler(manifest, CreateSchedule());
        var service = new HitsService(
            new HttpClient(handler),
            new Uri("https://raw.githubusercontent.com/owner/repo/main/latest.json"),
            _cacheDirectory);

        await service.RefreshAsync(DateTimeOffset.Parse("2026-07-10T10:01:00Z"));

        Assert.Equal(HitsStatusKind.Ready, service.Current.Status);
        Assert.Contains(handler.Hosts, host => host == "cdn.jsdelivr.net");
    }

    [Fact]
    public async Task PrepareSession_BeginsTransientPlaybackAndStopsWhenOffAir()
    {
        var item = new HitsScheduleItemModel(
            1,
            "current",
            "Morning",
            DateTimeOffset.Parse("2026-07-10T10:00:00Z"),
            DateTimeOffset.Parse("2026-07-10T10:04:00Z"),
            new TrackModel(
                "current",
                "hits://direct/current",
                "Current song",
                "Artist",
                "Album",
                "04:00",
                null,
                true,
                "direct",
                "https://audio.test/current.flac",
                DurationSeconds: 240));
        var hits = new FakeHitsService(new HitsStateSnapshot(
            HitsStatusKind.Ready,
            "On air",
            "2026-07-10",
            DateTimeOffset.Parse("2026-07-10T10:01:00Z"),
            new[] { item },
            item,
            null,
            60,
            false,
            false));
        var playback = new FakeHitsPlaybackService();
        var viewModel = new HitsStatusViewModel(hits, playback);

        await viewModel.PrepareHitsSessionCommand.ExecuteAsync(null);

        Assert.Equal(1, playback.BeginCount);
        Assert.Equal(item.Track, playback.PlayedTrack);
        Assert.Equal(60, playback.SeekSeconds);

        hits.SetState(hits.Current with
        {
            Status = HitsStatusKind.OffAir,
            CurrentTrack = null,
            PlaybackOffsetSeconds = 0
        });

        Assert.True(playback.StopCalled);
    }

    [Fact]
    public async Task PrepareSession_RetriesLiveSeekUntilPlaybackAcceptsIt()
    {
        var item = new HitsScheduleItemModel(
            1,
            "current",
            "Morning",
            DateTimeOffset.UtcNow.AddMinutes(-2),
            DateTimeOffset.UtcNow.AddMinutes(2),
            new TrackModel(
                "current",
                "hits://audius/current",
                "Current song",
                "Artist",
                "Album",
                "04:00",
                null,
                true,
                "audius",
                "https://audio.test/current.flac",
                DurationSeconds: 240));
        var hits = new FakeHitsService(new HitsStateSnapshot(
            HitsStatusKind.Ready,
            "On air",
            "2026-07-10",
            DateTimeOffset.UtcNow,
            new[] { item },
            item,
            null,
            120,
            false,
            false));
        var playback = new FakeHitsPlaybackService { IgnoreSeekAttempts = 1 };
        var viewModel = new HitsStatusViewModel(hits, playback);

        await viewModel.PrepareHitsSessionCommand.ExecuteAsync(null);
        await Task.Delay(350);
        playback.RaiseStateChanged();

        Assert.True(playback.SeekCallCount >= 2);
        Assert.Equal(120, playback.PositionSeconds);
    }

    [Fact]
    public async Task PauseAndResume_ResynchronizesUsingLatestScheduleTrackAndOffset()
    {
        var first = CreateScheduleItem("first", "First song", 40);
        var second = CreateScheduleItem("second", "Second song", 75);
        var hits = new FakeHitsService(CreateReadySnapshot(first, 40));
        var playback = new FakeHitsPlaybackService();
        var viewModel = new HitsStatusViewModel(hits, playback);

        await viewModel.PrepareHitsSessionCommand.ExecuteAsync(null);
        viewModel.ToggleLivePlaybackCommand.Execute(null);
        hits.ResumeSnapshot = CreateReadySnapshot(second, 75);
        viewModel.ToggleLivePlaybackCommand.Execute(null);

        Assert.False(viewModel.IsPaused);
        Assert.Equal(1, playback.PauseCallCount);
        Assert.Equal(1, playback.ResumeCallCount);
        Assert.Equal(second.Track, playback.PlayedTrack);
        Assert.Equal(75, playback.SeekSeconds);
        Assert.True(hits.UpdatePositionCallCount >= 1);
    }

    [Fact]
    public async Task PausedScheduleAdvance_UpdatesCurrentTrackWithoutRestartingPlayback()
    {
        var first = CreateScheduleItem("first", "First song", 40);
        var second = CreateScheduleItem("second", "Second song", 75);
        var hits = new FakeHitsService(CreateReadySnapshot(first, 40));
        var playback = new FakeHitsPlaybackService();
        var viewModel = new HitsStatusViewModel(hits, playback);

        await viewModel.PrepareHitsSessionCommand.ExecuteAsync(null);
        viewModel.ToggleLivePlaybackCommand.Execute(null);
        var playCountBeforeScheduleAdvance = playback.PlayCallCount;
        hits.SetState(CreateReadySnapshot(second, 75));

        Assert.True(viewModel.IsPaused);
        Assert.Equal(second, viewModel.CurrentTrack);
        Assert.Equal(playCountBeforeScheduleAdvance, playback.PlayCallCount);
    }

    public void Dispose()
    {
        if (Directory.Exists(_cacheDirectory))
        {
            Directory.Delete(_cacheDirectory, recursive: true);
        }
    }

    private static HitsScheduleItemModel CreateScheduleItem(string id, string title, double offset)
    {
        var start = DateTimeOffset.UtcNow.AddSeconds(-offset);
        return new HitsScheduleItemModel(
            1,
            id,
            "HITS",
            start,
            start.AddMinutes(4),
            new TrackModel(
                id,
                $"hits://direct/{id}",
                title,
                "Artist",
                "Album",
                "04:00",
                null,
                true,
                "direct",
                $"https://audio.test/{id}.flac",
                DurationSeconds: 240));
    }

    private static HitsStateSnapshot CreateReadySnapshot(HitsScheduleItemModel item, double offset) => new(
        HitsStatusKind.Ready,
        "On air",
        "2026-07-10",
        DateTimeOffset.UtcNow,
        new[] { item },
        item,
        null,
        offset,
        false,
        false);

    private static string CreateManifest()
    {
        return """
            {
              "schema_version": 1,
              "station_id": "prismwave-hits",
              "timezone": "UTC",
              "generated_at": "2026-07-10T09:50:00Z",
              "active_edition_date": "2026-07-10",
              "schedule_url": "https://hits.test/2026-07-10.json"
            }
            """;
    }

    private static string CreateSchedule()
    {
        return """
            {
              "schema_version": 1,
              "station_id": "prismwave-hits",
              "edition_date": "2026-07-10",
              "timezone": "UTC",
              "generated_at": "2026-07-10T09:50:00Z",
              "service_windows": [
                {"label":"Morning","start_at":"2026-07-10T10:00:00Z","end_at":"2026-07-10T10:10:00Z"}
              ],
              "off_air_windows": [
                {"label":"Break","start_at":"2026-07-10T10:05:00Z","end_at":"2026-07-10T10:06:00Z"}
              ],
              "tracks": [
                {
                  "slot":1,
                  "station_track_id":"current",
                  "window":"Morning",
                  "start_at":"2026-07-10T10:00:00Z",
                  "end_at":"2026-07-10T10:04:00Z",
                  "duration_ms":240000,
                  "title":"Current song",
                  "artist":"Current artist",
                  "album":"Current album",
                  "audio_url":"https://audio.test/current.flac",
                  "audio_provider":"direct",
                  "provider_track_id":"current",
                  "cover_url":"https://image.test/current.jpg"
                },
                {
                  "slot":2,
                  "station_track_id":"next",
                  "window":"Morning",
                  "start_at":"2026-07-10T10:06:00Z",
                  "end_at":"2026-07-10T10:09:00Z",
                  "duration_ms":180000,
                  "title":"Next song",
                  "artist":"Next artist",
                  "album":"Next album",
                  "audio_url":"https://audio.test/next.flac",
                  "audio_provider":"direct",
                  "provider_track_id":"next"
                }
              ]
            }
            """;
    }

    private sealed class HitsHttpMessageHandler(string manifest, string schedule) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri!.AbsolutePath.EndsWith("latest.json", StringComparison.Ordinal)
                ? manifest
                : schedule;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class FailingHttpMessageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            throw new HttpRequestException("offline");
        }
    }

    private sealed class GithubMirrorHttpMessageHandler(string manifest, string schedule) : HttpMessageHandler
    {
        public List<string> Hosts { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Hosts.Add(uri.Host);
            if (uri.Host == "raw.githubusercontent.com")
            {
                throw new HttpRequestException("raw unavailable");
            }

            var body = uri.AbsolutePath.EndsWith("latest.json", StringComparison.Ordinal) ? manifest : schedule;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class FakeHitsService(HitsStateSnapshot current) : IHitsService
    {
        public HitsStateSnapshot Current { get; private set; } = current;
        public HitsStateSnapshot? ResumeSnapshot { get; set; }
        public int UpdatePositionCallCount { get; private set; }
        public event EventHandler? StateChanged;
        public Task RefreshAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void UpdatePosition(DateTimeOffset nowUtc)
        {
            UpdatePositionCallCount++;
            if (ResumeSnapshot is not null)
            {
                SetState(ResumeSnapshot);
                ResumeSnapshot = null;
            }
        }

        public void SetState(HitsStateSnapshot snapshot)
        {
            Current = snapshot;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakeHitsPlaybackService : IHitsPlaybackSession
    {
        private double _positionSeconds;
        private bool _isPaused;
        public TrackModel? PlayedTrack { get; private set; }
        public int PlayCallCount { get; private set; }
        public int BeginCount { get; private set; }
        public int PauseCallCount { get; private set; }
        public int ResumeCallCount { get; private set; }
        public int EndCount { get; private set; }
        public double SeekSeconds { get; private set; }
        public int SeekCallCount { get; private set; }
        public int IgnoreSeekAttempts { get; set; }
        public bool StopCalled { get; private set; }
        public TrackModel? CurrentTrack => PlayedTrack;
        public bool IsActive { get; private set; }
        public double PositionSeconds => _positionSeconds;
        public double DurationSeconds => PlayedTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool FailAudius { get; init; }
        public bool IsPlaying => PlayedTrack is not null && !StopCalled && !_isPaused && Error is null;
        public string? Error => FailAudius && PlayedTrack?.Provider == "audius" ? "Failed" : null;
        public event EventHandler? StateChanged;
        public void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
        public long Begin() { BeginCount++; IsActive = true; return BeginCount; }
        public void Play(TrackModel track) { PlayedTrack = track; PlayCallCount++; StopCalled = false; _isPaused = false; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Stop() { StopCalled = true; }
        public void Pause() { PauseCallCount++; _isPaused = true; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Resume() { ResumeCallCount++; _isPaused = false; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Seek(double seconds)
        {
            SeekSeconds = seconds;
            SeekCallCount++;
            if (SeekCallCount > IgnoreSeekAttempts)
            {
                _positionSeconds = seconds;
            }
        }
        public void End() { EndCount++; IsActive = false; PlayedTrack = null; _isPaused = false; StateChanged?.Invoke(this, EventArgs.Empty); }
    }
}
