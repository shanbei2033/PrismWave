using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.Models;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class MpvPlaybackEngineHostTests
{
    [Fact]
    public void DeferredHost_DisposeNeverCreatesEngineAndPreventsResurrection()
    {
        var factory = new FakePlaybackEngineFactory();
        var host = new MpvPlaybackEngineHost(factory, AudioOutputPolicy.WasapiSharedId, "auto", deferInitialization: true);
        host.Dispose();
        host.Dispose();
        Assert.Empty(factory.Created);
        Assert.Null(host.EngineIfCreated);
        Assert.Throws<ObjectDisposedException>(() => host.Engine);
    }

    [Fact]
    public void DeferredHost_FirstLoadKeepsVolumeSourceAndEvents()
    {
        var factory = new FakePlaybackEngineFactory();
        using var host = new MpvPlaybackEngineHost(factory, AudioOutputPolicy.WasapiSharedId, "auto", deferInitialization: true);
        host.ResetPreference(AudioOutputPolicy.WasapiExclusiveId, "device-2");
        var starts = 0;
        host.PlaybackStarted += (_, _) => starts++;
        var track = new TrackModel("test", "test.wav", "Test", "Artist", "Album", "03:00", null);
        Assert.True(host.Load(track, 0.42, true, 17, "source-17", out var error));
        Assert.Null(error);
        var created = Assert.Single(factory.Created);
        Assert.Equal(AudioOutputRoute.WasapiExclusive, created.Route);
        Assert.Equal("device-2", created.OutputDevice);
        Assert.Equal((0.42, true, 17L, "source-17"), created.Engine.LastLoad);
        created.Engine.RaisePlaybackStarted(17, "source-17");
        Assert.Equal(1, starts);
    }

    [Fact]
    public void DeferredHost_InitializationFailureIsReportedInsteadOfEscapingFirstPlay()
    {
        var factory = new FakePlaybackEngineFactory { FailAll = true };
        using var host = new MpvPlaybackEngineHost(factory, AudioOutputPolicy.WasapiExclusiveId, "auto", deferInitialization: true);
        var track = new TrackModel("test", "test.wav", "Test", "Artist", "Album", "03:00", null);
        Assert.False(host.Load(track, 0.5, true, 1, "source", out var error));
        Assert.Equal("native unavailable", error);
        Assert.Equal(3, factory.Attempts);
        Assert.Null(host.EngineIfCreated);
    }

    [Fact]
    public void DeferredHost_DoesNotCreateNativeEngineUntilFirstUse()
    {
        var factory = new FakePlaybackEngineFactory();
        using var host = new MpvPlaybackEngineHost(
            factory,
            AudioOutputPolicy.WasapiSharedId,
            "auto",
            deferInitialization: true);

        Assert.Empty(factory.Created);
        Assert.Null(host.EngineIfCreated);

        var engine = host.Engine;

        Assert.Single(factory.Created);
        Assert.Same(factory.Created[0].Engine, engine);
    }

    [Fact]
    public void DeferredHost_SettingsChangesDoNotCreateEngine()
    {
        var factory = new FakePlaybackEngineFactory();
        using var host = new MpvPlaybackEngineHost(
            factory,
            AudioOutputPolicy.WasapiSharedId,
            "auto",
            deferInitialization: true);

        Assert.True(host.ResetPreference(AudioOutputPolicy.WasapiExclusiveId, "device-1"));
        Assert.True(host.TryFallback("exclusive output failed"));

        Assert.Empty(factory.Created);
        Assert.Null(host.EngineIfCreated);
        Assert.Equal(AudioOutputRoute.WasapiShared, host.ActiveRoute);
    }

    [Fact]
    public void Exclusive_AdvancesToSharedThenMpvAndStops()
    {
        var state = new AudioOutputFailoverState(AudioOutputPolicy.WasapiExclusiveId);

        Assert.Equal(AudioOutputRoute.WasapiExclusive, state.ActiveRoute);
        Assert.True(state.TryAdvance("exclusive failed"));
        Assert.Equal(AudioOutputRoute.WasapiShared, state.ActiveRoute);
        Assert.True(state.TryAdvance("shared failed"));
        Assert.Equal(AudioOutputRoute.Mpv, state.ActiveRoute);
        Assert.False(state.TryAdvance("mpv failed"));
        Assert.Equal("shared failed", state.FallbackReason);
    }

    [Fact]
    public void ResetPreference_RestoresTheRequestedFirstRoute()
    {
        var state = new AudioOutputFailoverState(AudioOutputPolicy.WasapiExclusiveId);
        state.TryAdvance("exclusive failed");

        state.Reset(AudioOutputPolicy.WasapiSharedId);

        Assert.Equal(AudioOutputRoute.WasapiShared, state.ActiveRoute);
        Assert.Null(state.FallbackReason);
    }

    [Fact]
    public void TryFallback_DisposesOldEngineAndCreatesNextRoute()
    {
        var factory = new FakePlaybackEngineFactory();
        using var host = new MpvPlaybackEngineHost(
            factory,
            AudioOutputPolicy.WasapiExclusiveId,
            "auto");
        var oldEngine = factory.Created[0].Engine;

        Assert.True(host.TryFallback("exclusive device rejected"));

        Assert.True(oldEngine.IsDisposed);
        Assert.Equal(1, oldEngine.StopCount);
        Assert.Equal(AudioOutputRoute.WasapiShared, host.ActiveRoute);
        Assert.Equal(2, factory.Created.Count);
        Assert.Equal("exclusive device rejected", host.FallbackReason);
    }

    [Fact]
    public void RetiredEngineEvents_AreIgnored()
    {
        var factory = new FakePlaybackEngineFactory();
        using var host = new MpvPlaybackEngineHost(
            factory,
            AudioOutputPolicy.WasapiSharedId,
            "auto");
        var starts = 0;
        host.PlaybackStarted += (_, _) => starts++;
        var retired = factory.Created[0].Engine;

        host.TryFallback("shared failed");
        retired.RaisePlaybackStarted(1, "old");
        factory.Created[1].Engine.RaisePlaybackStarted(2, "new");

        Assert.Equal(1, starts);
    }

    [Fact]
    public void ResetSamePreferenceWhileFallbackActive_RecreatesPreferredRoute()
    {
        var factory = new FakePlaybackEngineFactory();
        using var host = new MpvPlaybackEngineHost(
            factory,
            AudioOutputPolicy.WasapiSharedId,
            "auto");
        host.TryFallback("shared failed");

        var replaced = host.ResetPreference(AudioOutputPolicy.WasapiSharedId, "auto");

        Assert.True(replaced);
        Assert.Equal(AudioOutputRoute.WasapiShared, host.ActiveRoute);
        Assert.Null(host.FallbackReason);
        Assert.Equal(3, factory.Created.Count);
    }

    [Fact]
    public void ForcedResetSamePreference_RetiresEngineAtSessionBoundary()
    {
        var factory = new FakePlaybackEngineFactory();
        using var host = new MpvPlaybackEngineHost(
            factory,
            AudioOutputPolicy.WasapiSharedId,
            "auto");
        var retired = factory.Created[0].Engine;
        var ended = 0;
        host.PlaybackEnded += (_, _) => ended++;

        var replaced = host.ResetPreference(
            AudioOutputPolicy.WasapiSharedId,
            "auto",
            forceRestart: true);
        retired.RaisePlaybackEnded();

        Assert.True(replaced);
        Assert.True(retired.IsDisposed);
        Assert.Equal(2, factory.Created.Count);
        Assert.Equal(0, ended);
    }

    [Fact]
    public async Task PlaybackServiceSeparatesNaturalEndsManualSkipsSingleLoopAndHits()
    {
        using var library = new TestSupport.TemporaryMusicLibrary();
        var settings = new TestSettings(library.Root);
        var factory = new FakePlaybackEngineFactory();
        var dispatcher = new PlaybackDispatcher();
        var clock = new ListeningClock();
        var history = new ListeningHistoryService(library.Root, clock);
        using var cache = new OnlineAudioCache(settings);
        using var player = new PlaybackService(settings, new OnlinePlaybackResolver(), cache, dispatcher, factory, history);
        var a = ListeningHistoryTests.Song(1);
        var b = ListeningHistoryTests.Song(2);
        void PlaySeconds(int seconds)
        {
            var engine = factory.Created.Last().Engine;
            var (_, _, sequence, key) = engine.LastLoad!.Value;
            engine.IsPlaying = true;
            engine.PositionSeconds = 0;
            engine.DurationSeconds = 100;
            engine.RaisePlaybackStarted(sequence, key);
            dispatcher.Sample();
            for (var i = 1; i <= seconds; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                engine.PositionSeconds = i;
                dispatcher.Sample();
            }
        }
        player.Play(a, [a, b]);
        PlaySeconds(6);
        factory.Created.Last().Engine.RaisePlaybackEnded();
        Assert.Same(b, player.CurrentTrack);
        Assert.Empty(await history.ReadAsync());
        PlaySeconds(8);
        player.Previous();
        Assert.True(Assert.Single(await history.ReadAsync()).Skipped);
        PlaySeconds(82);
        player.CycleMode();
        Assert.Equal(PlaybackMode.Single, player.Mode);
        factory.Created.Last().Engine.RaisePlaybackEnded();
        PlaySeconds(82);
        Assert.Equal(3, (await history.ReadAsync()).Sum(e => e.Points));
        var hits = (IHitsPlaybackSession)player;
        hits.Begin();
        hits.Play(b);
        PlaySeconds(82);
        hits.End();
        Assert.Equal(3, (await history.ReadAsync()).Sum(e => e.Points));
        player.PlayQueueItemAt(1);
        player.Next(); // Still buffering, no listening sample for this load.
        Assert.Single(await history.ReadAsync(), e => e.Skipped);
    }

    private sealed class TestSettings(string directory) : ISettingsService
    {
        public SettingsSnapshot Current { get; } = new("zh-CN", true, true, "wasapi_shared", "auto", true, 220,
            [], [], [], [], [], [], new("", false, 0, DateTimeOffset.MinValue, new Dictionary<string, object?>()),
            OnlineCacheDirectory: directory);
        public event EventHandler? SettingsChanged { add { } remove { } }
        public Task SaveAsync(SettingsSnapshot snapshot) => Task.CompletedTask;
    }

    private sealed class PlaybackDispatcher : IUiDispatcher, IUiDispatcherTimer
    {
        public bool HasThreadAccess => true;
        public void Enqueue(Action action) => action();
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => this;
        public event EventHandler? Tick;
        public void Sample() => Tick?.Invoke(this, EventArgs.Empty);
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class FakePlaybackEngineFactory : IPlaybackEngineFactory
    {
        public List<CreatedEngine> Created { get; } = [];
        public bool FailAll { get; init; }
        public int Attempts { get; private set; }

        public IPlaybackEngine Create(AudioOutputRoute route, string outputDevice)
        {
            Attempts++;
            if (FailAll) throw new InvalidOperationException("native unavailable");
            var engine = new FakePlaybackEngine();
            Created.Add(new CreatedEngine(route, outputDevice, engine));
            return engine;
        }
    }

    private sealed record CreatedEngine(
        AudioOutputRoute Route,
        string OutputDevice,
        FakePlaybackEngine Engine);

    private sealed class FakePlaybackEngine : IPlaybackEngine
    {
        public double PositionSeconds { get; set; }
        public double DurationSeconds { get; set; }
        public bool IsPlaying { get; set; }
        public string? Error { get; set; }
        public bool IsDisposed { get; private set; }
        public int StopCount { get; private set; }
        public (double, bool, long, string)? LastLoad { get; private set; }
        public event EventHandler? PlaybackEnded;
        public event EventHandler<PlaybackLoadEventArgs>? PlaybackStarted;
        public event EventHandler<PlaybackFailedEventArgs>? PlaybackFailed;
        public event EventHandler? StateChanged;

        public bool Load(TrackModel track, double volume, bool autoplay, out string? error) =>
            Load(track, volume, autoplay, 0, track.Id, out error);

        public bool Load(
            TrackModel track,
            double volume,
            bool autoplay,
            long loadSequence,
            string sourceKey,
            out string? error)
        {
            LastLoad = (volume, autoplay, loadSequence, sourceKey);
            error = null;
            return true;
        }

        public void Play() => IsPlaying = true;
        public void Pause() => IsPlaying = false;

        public void Stop()
        {
            StopCount++;
            IsPlaying = false;
        }

        public void Seek(double seconds) => PositionSeconds = seconds;
        public void SetVolume(double volume) { }
        public void Dispose() => IsDisposed = true;

        public void RaisePlaybackStarted(long sequence, string sourceKey) =>
            PlaybackStarted?.Invoke(this, new PlaybackLoadEventArgs(sequence, sourceKey));

        public void RaisePlaybackFailed(string message, long sequence, string sourceKey) =>
            PlaybackFailed?.Invoke(this, new PlaybackFailedEventArgs(message, sequence, sourceKey));

        public void RaisePlaybackEnded() => PlaybackEnded?.Invoke(this, EventArgs.Empty);
        public void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
