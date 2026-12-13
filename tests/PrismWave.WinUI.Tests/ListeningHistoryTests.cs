using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

internal sealed class ListeningClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 13, 8, 0, 0, TimeSpan.Zero);
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    public override DateTimeOffset GetUtcNow() => _now;
    public override long GetTimestamp() => _now.Ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public void Advance(TimeSpan duration) => _now += duration;
}

public sealed class ListeningHistoryTests : IDisposable
{
    private readonly TestSupport.TemporaryMusicLibrary _library = new();
    private string _dir => _library.Root;
    public void Dispose() => _library.Dispose();
    private readonly ListeningClock _clock = new();
    private static readonly DateOnly Today = new(2026, 12, 13);
    private readonly MusicPreferenceService _prefs = new();

    internal static TrackModel Song(int i) => new($"track{i}", $"private-song{i}.flac", $"歌 {i}", $"歌手 {i}", "", "01:40", null,
        PlaybackUrl: "https://audio.test/play", DurationSeconds: 100, Genre: "R&B;Rock");
    private static RecommendationRequest Request(params TrackModel[] favorites) => new(new("top", "", "", []), [], favorites, [], false);

    private void Listen(ListeningHistoryService history, int seconds, int start = 0, int length = 100)
    {
        history.Sample(start, length, true);
        for (var i = 1; i <= seconds; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            history.Sample(start + i, length, true);
        }
    }

    [Fact]
    public async Task PlaybackOnlyAwardsActualTimeAndUpgradesInsteadOfStacking()
    {
        var history = new ListeningHistoryService(_dir, _clock);
        history.Select(Song(1), true);
        Listen(history, 10);
        history.ResetPosition();
        history.Sample(90, 100, true);
        history.Sample(99, 100, false);
        _clock.Advance(TimeSpan.FromMinutes(3));
        history.Sample(0, 100, false);
        history.Sample(0, 100, true);
        history.Sample(92, 100, true);
        history.ResetPosition();
        Listen(history, 19);
        Assert.Empty(await history.ReadAsync());
        Listen(history, 1, 19);
        Assert.Equal(1, (await history.ReadAsync()).Sum(x => x.Points));
        Listen(history, 50, 20);
        Assert.Equal(3, (await history.ReadAsync()).Sum(x => x.Points));
        var raw = await File.ReadAllTextAsync(Path.Combine(_dir, "listening.json"));
        Assert.DoesNotContain("private-song", raw);
        Assert.DoesNotContain("audio.test", raw);
        var restored = new ListeningHistoryService(_dir, _clock);
        Assert.Equal(3, (await restored.ReadAsync()).Sum(x => x.Points));
        await restored.ClearAsync();
        Assert.Empty(await restored.ReadAsync());
    }

    [Fact]
    public async Task ClearDuringPlaybackDiscardsPendingWritesAndRestartsTheListeningThreshold()
    {
        var history = new ListeningHistoryService(_dir, _clock);
        history.Select(Song(1), true);
        Listen(history, 50);
        var clearing = history.ClearAsync();
        Listen(history, 29, 50);
        await clearing;
        Assert.Empty(await history.ReadAsync());
        Assert.False(File.Exists(Path.Combine(_dir, "listening.json")));
        Listen(history, 1, 79);
        Assert.Equal(1, Assert.Single(await history.ReadAsync()).Points);
        await history.ClearAsync();
    }

    [Fact]
    public async Task StartupFailuresAndAutomaticTransitionsDoNotCountAsQuickSkips()
    {
        var history = new ListeningHistoryService(_dir, _clock);
        history.Select(Song(1), true);
        history.Select(Song(2), true);
        Listen(history, 5);
        history.Select(Song(3), false);
        Listen(history, 4);
        history.Select(null, false);
        Assert.Empty(await history.ReadAsync());
        for (var i = 0; i < 2; i++)
        {
            history.Select(Song(1), true);
            Listen(history, 8);
            history.Select(Song(2), true);
            var p = _prefs.Calculate(Request(Song(1)), await history.ReadAsync(), Today);
            Assert.Equal(i == 1, p.Skipped.Count == 1);
            Assert.Equal(i == 1 ? 6d : 10d, p.Artists["歌手1"]);
        }
        var stale = _prefs.Calculate(Request(Song(1)), await history.ReadAsync(), Today.AddDays(7));
        Assert.Empty(stale.Skipped);
        await history.ClearAsync();
    }

    [Fact]
    public async Task ReplayRequiresIntentAndListeningAndHasADailyCap()
    {
        var history = new ListeningHistoryService(_dir, _clock);
        history.Select(Song(1), true);
        Listen(history, 10, length: 20);
        history.Select(Song(1), false);
        Listen(history, 30);
        Assert.Equal(2, (await history.ReadAsync()).Sum(x => x.Points));
        history.Select(Song(1), true);
        Listen(history, 30);
        Assert.Equal(7, (await history.ReadAsync()).Sum(x => x.Points));
        Listen(history, 50, start: 30);
        history.Select(Song(1), true);
        Listen(history, 80);
        Assert.Equal(10, (await history.ReadAsync()).Sum(x => x.Points));
        _clock.Advance(TimeSpan.FromDays(90));
        Assert.Empty(await history.ReadAsync());
        Assert.Empty(await new ListeningHistoryService(_dir, _clock).ReadAsync());
        await history.ClearAsync();
    }

    [Fact]
    public void ScoresSavedSongsOnceAndUsesCurrentMembershipAndHalfLife()
    {
        var saved = Song(1);
        var duplicate = saved with { Title = " 歌1 ", Provider = "qq", Path = "online://qq/3" };
        var request = Request(saved) with { PlaylistTracks = [saved, duplicate] };
        var history = new ListeningEntry[] { new(MusicSeed.FromTrack(saved), Today.AddDays(-30), 3, false),
            new(MusicSeed.FromTrack(saved), Today.AddDays(-90), 8, false) };
        var p = _prefs.Calculate(request, history, Today);
        Assert.Equal(17.5, Assert.Single(p.Seeds).Score);
        Assert.Equal(17.5, p.Genres["rock"]);
        Assert.Equal(17.5, p.Genres["rnb"]);
        Assert.True(p.Personalized);
        var removed = _prefs.Calculate(Request(), history, Today);
        Assert.Equal(1.5, Assert.Single(removed.Seeds).Score);
        Assert.False(removed.Personalized);
        var tracks = Enumerable.Range(1, 3).Select(i => new ListeningEntry(MusicSeed.FromTrack(Song(i)), Today, 1, false));
        Assert.True(_prefs.Calculate(Request(), tracks.ToArray(), Today).Personalized);
        Assert.True(_prefs.Calculate(Request() with { PlaylistTracks = [saved] }, [], Today).Personalized);
    }
}
