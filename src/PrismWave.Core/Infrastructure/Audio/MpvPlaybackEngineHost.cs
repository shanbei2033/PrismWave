using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Infrastructure.Audio;

public sealed class MpvPlaybackEngineHost : IDisposable
{
    private readonly IPlaybackEngineFactory _factory;
    private readonly AudioOutputFailoverState _failover;
    private IPlaybackEngine? _engine;
    private bool _disposed;

    public MpvPlaybackEngineHost(
        IPlaybackEngineFactory factory,
        string preferredModeId,
        string outputDevice,
        bool deferInitialization = false)
    {
        _factory = factory;
        _failover = new AudioOutputFailoverState(preferredModeId);
        OutputDevice = NormalizeDevice(outputDevice);
        if (!deferInitialization)
        {
            _engine = CreateAvailableEngine();
            Attach(_engine);
        }
    }

    public IPlaybackEngine Engine
    {
        get
        {
            ThrowIfDisposed();
            if (_engine is null)
            {
                _engine = CreateAvailableEngine();
                Attach(_engine);
            }
            return _engine;
        }
    }

    // Inspecting or stopping an idle player must not initialize native decoders.
    public IPlaybackEngine? EngineIfCreated => _engine;
    public AudioStreamQualityInfo? ReadAudioQuality() => _disposed ? null : EngineIfCreated?.ReadAudioQuality();
    public long Generation { get; private set; }
    public AudioOutputRoute ActiveRoute => _failover.ActiveRoute;
    public string ActiveRouteLabel => AudioOutputPolicy.GetRouteDisplayName(ActiveRoute);
    public string? FallbackReason => _engine?.IsUsingSilentOutput == true
        ? "音频输出不可用，正在静音播放。"
        : _failover.FallbackReason;
    public string PreferredModeId => _failover.PreferredModeId;
    public string OutputDevice { get; private set; }

    public event EventHandler<PlaybackLoadEventArgs>? PlaybackStarted;
    public event EventHandler<PlaybackFailedEventArgs>? PlaybackFailed;
    public event EventHandler<PlaybackLoadEventArgs>? PlaybackEnded;
    public event EventHandler? StateChanged;

    internal bool MatchesPreference(string modeId, string outputDevice) =>
        string.Equals(AudioOutputPolicy.NormalizeModeId(modeId), PreferredModeId, StringComparison.Ordinal)
        && string.Equals(NormalizeDevice(outputDevice), OutputDevice, StringComparison.OrdinalIgnoreCase);

    public bool ResetPreference(
        string modeId,
        string outputDevice,
        bool forceRestart = false)
    {
        ThrowIfDisposed();
        var normalizedMode = AudioOutputPolicy.NormalizeModeId(modeId);
        var preferredRoute = AudioOutputPolicy.BuildFallbackChain(normalizedMode)[0];
        if (!forceRestart && MatchesPreference(modeId, outputDevice) && ActiveRoute == preferredRoute)
        {
            return false;
        }

        _failover.Reset(normalizedMode);
        OutputDevice = NormalizeDevice(outputDevice);
        ReplaceEngine(forceRestart ? "session boundary" : "preference changed");
        return true;
    }

    public bool TryFallback(string reason)
    {
        ThrowIfDisposed();
        if (!_failover.TryAdvance(reason))
        {
            return false;
        }

        ReplaceEngine(reason);
        return true;
    }

    public bool Load(
        TrackModel track,
        double volume,
        bool autoplay,
        long loadSequence,
        string sourceKey,
        out string? error,
        bool hitsMeter = false)
    {
        ThrowIfDisposed();
        // Native initialization now occurs on first play. Report an exhausted
        // output chain through the same load-failure path as decoder failures.
        IPlaybackEngine engine;
        try { engine = Engine; }
        catch (Exception exception)
        {
            error = exception.Message;
            return false;
        }
        if (engine is MpvPlaybackEngine mpv) mpv.SetHitsMeter(hitsMeter);
        return engine.Load(track, volume, autoplay, loadSequence, sourceKey, out error);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var retired = _engine;
        _engine = null;
        if (retired is not null) RetireEngine(retired);
    }

    private void ReplaceEngine(string reason)
    {
        var retired = _engine;
        if (retired is null)
        {
            Generation++;
            return;
        }
        _engine = null;
        Detach(retired);
        RetireEngine(retired, alreadyDetached: true);
        Generation++;
        try { _engine = CreateAvailableEngine(); }
        catch (Exception exception)
        {
            // Leave the host uninitialized. Load reports initialization failures
            // to the player, including when a device disappears during a switch.
            StartupLog.Write($"mpv host replacement unavailable: {exception.Message}");
            return;
        }
        Attach(_engine);
        StartupLog.Write(
            $"mpv host replaced: generation={Generation}, preferred={PreferredModeId}, active={ActiveRoute}, device={OutputDevice}, reason={reason}");
    }

    private IPlaybackEngine CreateAvailableEngine()
    {
        while (true)
        {
            try
            {
                return _factory.Create(ActiveRoute, OutputDevice);
            }
            catch (Exception exception)
            {
                StartupLog.Write(
                    $"mpv host create failed: active={ActiveRoute}, device={OutputDevice}, error={exception.Message}");
                if (!_failover.TryAdvance($"{ActiveRoute} initialization failed: {exception.Message}"))
                {
                    throw;
                }
            }
        }
    }

    private void Attach(IPlaybackEngine engine)
    {
        engine.PlaybackStarted += Engine_PlaybackStarted;
        engine.PlaybackFailed += Engine_PlaybackFailed;
        engine.PlaybackEnded += Engine_PlaybackEnded;
        engine.StateChanged += Engine_StateChanged;
    }

    private void Detach(IPlaybackEngine engine)
    {
        engine.PlaybackStarted -= Engine_PlaybackStarted;
        engine.PlaybackFailed -= Engine_PlaybackFailed;
        engine.PlaybackEnded -= Engine_PlaybackEnded;
        engine.StateChanged -= Engine_StateChanged;
    }

    private void RetireEngine(IPlaybackEngine engine, bool alreadyDetached = false)
    {
        if (!alreadyDetached)
        {
            Detach(engine);
        }

        try
        {
            engine.Stop();
        }
        catch (Exception exception)
        {
            StartupLog.Write($"mpv host stop failed: {exception.Message}");
        }

        try
        {
            engine.Dispose();
        }
        catch (Exception exception)
        {
            StartupLog.Write($"mpv host dispose failed: {exception.Message}");
        }
    }

    private void Engine_PlaybackStarted(object? sender, PlaybackLoadEventArgs args)
    {
        if (ReferenceEquals(sender, _engine))
        {
            PlaybackStarted?.Invoke(this, args);
        }
    }

    private void Engine_PlaybackFailed(object? sender, PlaybackFailedEventArgs args)
    {
        if (ReferenceEquals(sender, _engine))
        {
            PlaybackFailed?.Invoke(this, args);
        }
    }

    private void Engine_PlaybackEnded(object? sender, PlaybackLoadEventArgs args)
    {
        if (ReferenceEquals(sender, _engine))
        {
            PlaybackEnded?.Invoke(this, args);
        }
    }

    private void Engine_StateChanged(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _engine))
        {
            StateChanged?.Invoke(this, args);
        }
    }

    private static string NormalizeDevice(string? outputDevice) =>
        string.IsNullOrWhiteSpace(outputDevice) ? "auto" : outputDevice.Trim();

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
