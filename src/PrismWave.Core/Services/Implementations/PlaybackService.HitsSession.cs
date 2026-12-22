using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed partial class PlaybackService
{
    private readonly TransientPlaybackSessionGuard _hitsSessionGuard = new();
    private EventHandler? _hitsStateChanged;
    private TrackModel? _hitsTrack;
    private long _hitsRevision;
    private bool _hitsIsLoading;
    private bool _hitsIsPlaying;
    private double _hitsPositionSeconds;
    private double _hitsDurationSeconds;
    private string? _hitsError;
    private string _primaryAudioOutputModeLabelDuringHits = string.Empty;
    private string? _primaryAudioOutputFallbackReasonDuringHits;

    private bool IsHitsSessionActive => _hitsSessionGuard.IsCurrent(_hitsRevision);

    bool IHitsPlaybackSession.IsActive => IsHitsSessionActive;
    TrackModel? IHitsPlaybackSession.CurrentTrack => _hitsTrack;
    double IHitsPlaybackSession.PositionSeconds => _hitsPositionSeconds;
    double IHitsPlaybackSession.DurationSeconds => _hitsDurationSeconds;
    bool IHitsPlaybackSession.IsLoading => _hitsIsLoading;
    bool IHitsPlaybackSession.IsPlaying => _hitsIsPlaying;
    double IHitsPlaybackSession.AudioLevel => IsHitsSessionActive && _hitsIsPlaying && _mpvHost.EngineIfCreated is MpvPlaybackEngine engine
        ? engine.ReadHitsLevel() : 0;
    string? IHitsPlaybackSession.Error => _hitsError;

    event EventHandler? IHitsPlaybackSession.StateChanged
    {
        add => _hitsStateChanged += value;
        remove => _hitsStateChanged -= value;
    }

    long IHitsPlaybackSession.Begin() => BeginHitsSession();
    void IHitsPlaybackSession.Play(TrackModel track) => PlayHitsTrack(track);
    void IHitsPlaybackSession.PlayLive(TrackModel track, double offset) =>
        PlayHitsTrack(track with { LiveStartSeconds = offset });
    void IHitsPlaybackSession.Pause() => PauseHitsPlayback();
    void IHitsPlaybackSession.Resume() => ResumeHitsPlayback();
    void IHitsPlaybackSession.Seek(double seconds) => SeekHitsPlayback(seconds);
    void IHitsPlaybackSession.Stop() => StopHitsPlayback(clearTrack: true);
    void IHitsPlaybackSession.End() => EndHitsSession();

    private long BeginHitsSession()
    {
        if (IsHitsSessionActive)
        {
            return _hitsRevision;
        }

        _history?.ResetPosition();
        CapturePrimaryOutputPresentation();
        var snapshot = CapturePrimaryPlaybackSession();
        var revision = _hitsSessionGuard.Begin(snapshot);
        _hitsRevision = revision;
        _mpvLoadEventGuard.Invalidate();
        ResetHitsPlaybackState();

        CancelPendingLoad();
        _mpvHost.EngineIfCreated?.Stop();

        var settings = _settingsService.Current;
        _mpvHost.ResetPreference(
            "wasapi_shared",
            settings.AudioOutputDevice,
            forceRestart: true);
        NotifyHits(revision);
        return revision;
    }

    private void PlayHitsTrack(TrackModel track)
    {
        var revision = _hitsRevision;
        if (!_hitsSessionGuard.IsCurrent(revision))
        {
            return;
        }

        _mpvLoadEventGuard.Invalidate();
        _hitsTrack = null;
        _hitsIsLoading = false;
        _hitsIsPlaying = false;
        CurrentAudioQuality = null;
        _mpvHost.EngineIfCreated?.Stop();

        _hitsTrack = track;
        _hitsIsLoading = true;
        _hitsIsPlaying = false;
        _hitsPositionSeconds = 0;
        _hitsDurationSeconds = Math.Max(0, track.DurationSeconds);
        _hitsError = null;

        var sourceKey = OnlinePlaybackCandidateKey.Create(track);
        var loadContext = _mpvLoadEventGuard.BeginLoad(
            checked((int)revision),
            sourceKey,
            autoplay: true);
        if (!_mpvHost.Load(
            track,
            Volume,
            autoplay: true,
            loadContext.Sequence,
            loadContext.SourceKey,
            out var error, hitsMeter: true))
        {
            SetHitsPlaybackFailed(
                revision,
                error ?? _mpvHost.EngineIfCreated?.Error ?? "The audio source could not be opened.");
            return;
        }

        NotifyHits(revision);
    }

    private void PauseHitsPlayback()
    {
        var revision = _hitsRevision;
        if (!_hitsSessionGuard.IsCurrent(revision) || _hitsTrack is null)
        {
            return;
        }

        _mpvHost.EngineIfCreated?.Pause();
        _hitsIsPlaying = false;
        NotifyHits(revision);
    }

    private void ResumeHitsPlayback()
    {
        var revision = _hitsRevision;
        if (!_hitsSessionGuard.IsCurrent(revision) || _hitsTrack is null)
        {
            return;
        }

        _mpvHost.EngineIfCreated?.Play();
        _hitsIsPlaying = (_mpvHost.EngineIfCreated?.IsPlaying ?? false);
        _hitsError = _mpvHost.EngineIfCreated?.Error;
        if (!string.IsNullOrWhiteSpace(_hitsError))
        {
            CurrentAudioQuality = null;
        }
        else if (!_hitsIsLoading && _hitsIsPlaying)
        {
            RefreshAudioQuality();
        }
        NotifyHits(revision);
    }

    private void SeekHitsPlayback(double seconds)
    {
        var revision = _hitsRevision;
        if (!_hitsSessionGuard.IsCurrent(revision) || _hitsTrack is null)
        {
            return;
        }

        var duration = _hitsDurationSeconds > 0
            ? _hitsDurationSeconds
            : (_mpvHost.EngineIfCreated?.DurationSeconds ?? 0);
        var clamped = duration > 0
            ? Math.Clamp(seconds, 0, duration)
            : Math.Max(0, seconds);
        _mpvHost.EngineIfCreated?.Seek(clamped);
        _hitsPositionSeconds = clamped;
        NotifyHits(revision);
    }

    private void StopHitsPlayback(bool clearTrack)
    {
        var revision = _hitsRevision;
        if (!_hitsSessionGuard.IsCurrent(revision))
        {
            return;
        }

        _mpvLoadEventGuard.Invalidate();
        if (clearTrack)
        {
            _hitsTrack = null;
        }

        _hitsIsLoading = false;
        _hitsIsPlaying = false;
        _hitsPositionSeconds = 0;
        _hitsDurationSeconds = clearTrack ? 0 : _hitsDurationSeconds;
        _hitsError = null;
        CurrentAudioQuality = null;
        _mpvHost.EngineIfCreated?.Stop();
        NotifyHits(revision);
    }

    private void EndHitsSession()
    {
        var revision = _hitsRevision;
        if (!_hitsSessionGuard.IsCurrent(revision)) return;
        StartupLog.Write($"hits.session.end.start: revision={revision}");
        StopHitsPlayback(clearTrack: true);
        StartupLog.Write($"hits.session.end.stopped: revision={revision}");
        if (!_hitsSessionGuard.TryEnd(revision, out var snapshot) || snapshot is null) return;
        var settings = _settingsService.Current;
        StartupLog.Write($"hits.session.end.route-reset: revision={revision}, mode={settings.AudioOutputMode}");
        _mpvHost.ResetPreference(
            settings.AudioOutputMode,
            settings.AudioOutputDevice,
            forceRestart: true);
        StartupLog.Write($"hits.session.end.route-ready: revision={revision}");
        RestorePrimaryPlaybackSession(snapshot);
        StartupLog.Write($"hits.session.end.restored: revision={revision}, title=\"{snapshot.Track?.Title}\"");
    }

    private PlaybackSessionSnapshot CapturePrimaryPlaybackSession()
    {
        var position = PositionSeconds;
        var duration = DurationSeconds;
        if (CurrentTrack is not null)
        {
            position = Math.Max(position, (_mpvHost.EngineIfCreated?.PositionSeconds ?? 0));
            duration = Math.Max(duration, (_mpvHost.EngineIfCreated?.DurationSeconds ?? 0));
        }

        return new PlaybackSessionSnapshot(
            CurrentTrack,
            _queue.ToArray(),
            Mode,
            Math.Max(0, position),
            Math.Max(0, duration),
            IsPlaying || Status is PlaybackStatus.Resolving or PlaybackStatus.Buffering);
    }

    private void CapturePrimaryOutputPresentation()
    {
        _primaryAudioOutputModeLabelDuringHits = _mpvHost.ActiveRouteLabel;
        _primaryAudioOutputFallbackReasonDuringHits = _mpvHost.FallbackReason;
    }

    private void RestorePrimaryPlaybackSession(PlaybackSessionSnapshot snapshot)
    {
        CurrentTrack = snapshot.Track;
        _queue.Clear();
        _queue.AddRange(snapshot.Queue);
        Mode = snapshot.Mode;
        PositionSeconds = Math.Max(0, snapshot.PositionSeconds);
        DurationSeconds = Math.Max(0, snapshot.DurationSeconds);
        Error = null;
        CurrentAudioQuality = null;

        if (CurrentTrack is null)
        {
            CancelPendingLoad();
            _mpvHost.EngineIfCreated?.Stop();
            IsLoading = false;
            IsPlaying = false;
            Status = PlaybackStatus.Idle;
            Notify();
            return;
        }

        _remoteRecoveryPolicy.BeginTrack(CurrentTrack.Id);
        _pendingRecoverySeekSeconds = snapshot.PositionSeconds > 0
            ? snapshot.PositionSeconds
            : null;
        LoadCurrentTrack(
            snapshot.ShouldResume,
            preserveRecoverySeek: true);
        Notify();
    }

    private long CaptureHitsCallbackRevision() =>
        IsHitsSessionActive ? _hitsRevision : 0;

    private bool TryHandleHitsPlaybackStarted(
        PlaybackLoadEventArgs args,
        long revision)
    {
        if (!_hitsSessionGuard.IsCurrent(revision) || _hitsTrack is null)
        {
            return false;
        }

        var sourceKey = OnlinePlaybackCandidateKey.Create(_hitsTrack);
        if (!_mpvLoadEventGuard.TryAccept(
            args.LoadSequence,
            args.SourceKey,
            checked((int)revision),
            sourceKey,
            out _))
        {
            return false;
        }

        _hitsIsLoading = false;
        _hitsIsPlaying = (_mpvHost.EngineIfCreated?.IsPlaying ?? false);
        _hitsError = null;
        _hitsPositionSeconds = Math.Max(0, (_mpvHost.EngineIfCreated?.PositionSeconds ?? 0));
        if ((_mpvHost.EngineIfCreated?.DurationSeconds ?? 0) > 0)
        {
            _hitsDurationSeconds = (_mpvHost.EngineIfCreated?.DurationSeconds ?? 0);
        }

        RefreshAudioQuality();
        NotifyHits(revision);
        return true;
    }

    private bool TryHandleHitsPlaybackFailed(
        string message,
        long loadSequence,
        string sourceKey,
        long revision)
    {
        if (!_hitsSessionGuard.IsCurrent(revision) || _hitsTrack is null)
        {
            return false;
        }

        var currentSourceKey = OnlinePlaybackCandidateKey.Create(_hitsTrack);
        if (!_mpvLoadEventGuard.TryAccept(
            loadSequence,
            sourceKey,
            checked((int)revision),
            currentSourceKey,
            out _))
        {
            return false;
        }

        SetHitsPlaybackFailed(
            revision,
            string.IsNullOrWhiteSpace(message)
                ? "The audio source could not be opened."
                : message);
        return true;
    }

    private bool TryHandleHitsPlaybackEnded(long revision)
    {
        if (!_hitsSessionGuard.IsCurrent(revision) || _hitsTrack is null)
        {
            return false;
        }

        _mpvLoadEventGuard.Invalidate();
        _hitsIsLoading = false;
        _hitsIsPlaying = false;
        _hitsPositionSeconds = _hitsDurationSeconds > 0
            ? _hitsDurationSeconds
            : Math.Max(0, (_mpvHost.EngineIfCreated?.PositionSeconds ?? 0));
        CurrentAudioQuality = null;
        NotifyHits(revision);
        return true;
    }

    private bool TryRefreshHitsPosition(long revision)
    {
        if (!_hitsSessionGuard.IsCurrent(revision) || _hitsTrack is null)
        {
            return false;
        }

        _hitsPositionSeconds = Math.Max(0, (_mpvHost.EngineIfCreated?.PositionSeconds ?? 0));
        if ((_mpvHost.EngineIfCreated?.DurationSeconds ?? 0) > 0)
        {
            _hitsDurationSeconds = (_mpvHost.EngineIfCreated?.DurationSeconds ?? 0);
        }

        if (!_hitsIsLoading)
        {
            _hitsIsPlaying = (_mpvHost.EngineIfCreated?.IsPlaying ?? false);
        }

        if (!string.IsNullOrWhiteSpace(_mpvHost.EngineIfCreated?.Error))
        {
            _hitsIsLoading = false;
            _hitsIsPlaying = false;
            _hitsError = _mpvHost.EngineIfCreated?.Error;
            CurrentAudioQuality = null;
        }
        else if (!_hitsIsLoading && _hitsIsPlaying && string.IsNullOrWhiteSpace(_hitsError))
        {
            RefreshAudioQuality();
        }

        NotifyHits(revision);
        return true;
    }

    private void SetHitsPlaybackFailed(long revision, string message)
    {
        if (!_hitsSessionGuard.IsCurrent(revision))
        {
            return;
        }

        _hitsIsLoading = false;
        _hitsIsPlaying = false;
        _hitsError = message;
        CurrentAudioQuality = null;
        NotifyHits(revision);
    }

    private void ResetHitsPlaybackState()
    {
        _hitsTrack = null;
        _hitsIsLoading = false;
        _hitsIsPlaying = false;
        _hitsPositionSeconds = 0;
        _hitsDurationSeconds = 0;
        _hitsError = null;
        CurrentAudioQuality = null;
    }

    private void NotifyHits(long revision)
    {
        Dispatch(() =>
        {
            if (_hitsSessionGuard.IsCurrent(revision))
            {
                _hitsStateChanged?.Invoke(this, EventArgs.Empty);
            }
        });
    }
}
