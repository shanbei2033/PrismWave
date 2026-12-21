using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.ViewModels.Hits;

public sealed partial class HitsStatusViewModel : ObservableObject
{
    private const string AudiusHost = "api.audius.co";
    private readonly IHitsService _hitsService;
    private readonly IHitsPlaybackSession _playbackSession;
    private readonly IOnlineProviderService? _providers;
    private readonly IOnlineAudioCache? _audioCache;
    private readonly HostCooldownGuard _audiusCooldown;
    private readonly TimeProvider _timeProvider;
    private readonly object _ctsGate = new();
    private CancellationTokenSource? _fallback;
    private CancellationTokenSource? _nextTrackPrewarm;
    private string? _prewarmedNextTrackId;
    private IReadOnlyList<HitsScheduleItemModel>? _publishedTracks;
    private HitsStatusKind _status;
    private string _statusLabel = "Idle";
    private string _description = "HITS has not been loaded.";
    private string _editionDate = string.Empty;
    private bool _isAvailable;
    private bool _isRefreshing;
    private bool _usingCache;
    private bool _isSessionActive;
    private bool _isPaused;
    private bool _isResynchronizing;
    private HitsScheduleItemModel? _currentTrack;
    private HitsScheduleItemModel? _nextTrack;
    private double _playbackOffsetSeconds;
    private DateTimeOffset _snapshotUtcTime;
    private double? _pendingSeekSeconds;
    private string? _pendingSeekTrackId;
    private int _pendingSeekAttempts;
    private DateTimeOffset _lastPendingSeekAttemptAt = DateTimeOffset.MinValue;
    private bool _isApplyingPendingSeek;

    public HitsStatusViewModel(
        IHitsService hitsService,
        IHitsPlaybackSession playbackSession,
        IOnlineProviderService? providers = null,
        IOnlineAudioCache? audioCache = null,
        HostCooldownGuard? audiusCooldown = null,
        TimeProvider? timeProvider = null)
    {
        _hitsService = hitsService;
        _playbackSession = playbackSession;
        _providers = providers;
        _audioCache = audioCache;
        _audiusCooldown = audiusCooldown ?? new HostCooldownGuard();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _hitsService.StateChanged += (_, _) => RefreshState();
        _playbackSession.StateChanged += (_, _) => HandlePlaybackStateChanged();
        RefreshState();
    }

    public ObservableCollection<HitsScheduleItemModel> Tracks { get; } = new();

    public HitsStatusKind Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                NotifyPresentationStateChanged();
            }
        }
    }

    public string StatusLabel
    {
        get => _statusLabel;
        private set => SetProperty(ref _statusLabel, value);
    }

    public string Description
    {
        get => _description;
        private set => SetProperty(ref _description, value);
    }

    public string EditionDate
    {
        get => _editionDate;
        private set => SetProperty(ref _editionDate, value);
    }

    public bool IsAvailable
    {
        get => _isAvailable;
        private set
        {
            if (SetProperty(ref _isAvailable, value))
            {
                NotifyPresentationStateChanged();
            }
        }
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetProperty(ref _isRefreshing, value))
            {
                NotifyPresentationStateChanged();
            }
        }
    }

    public bool UsingCache
    {
        get => _usingCache;
        private set
        {
            if (SetProperty(ref _usingCache, value))
            {
                OnPropertyChanged(nameof(CacheLabel));
            }
        }
    }

    public bool IsSessionActive
    {
        get => _isSessionActive;
        private set
        {
            if (SetProperty(ref _isSessionActive, value))
            {
                NotifyPresentationStateChanged();
            }
        }
    }

    public bool IsPaused
    {
        get => _isPaused;
        private set
        {
            if (SetProperty(ref _isPaused, value))
            {
                NotifyPresentationStateChanged();
            }
        }
    }

    public HitsScheduleItemModel? CurrentTrack
    {
        get => _currentTrack;
        private set
        {
            if (SetProperty(ref _currentTrack, value))
            {
                OnPropertyChanged(nameof(HasCurrentTrack));
                OnPropertyChanged(nameof(CurrentTrackTitle));
                OnPropertyChanged(nameof(DisplayTitle));
                OnPropertyChanged(nameof(DisplayArtist));
                OnPropertyChanged(nameof(DisplayAlbum));
                OnPropertyChanged(nameof(CurrentCoverPath));
                NotifyPresentationStateChanged();
            }
        }
    }

    public HitsScheduleItemModel? NextTrack
    {
        get => _nextTrack;
        private set
        {
            if (SetProperty(ref _nextTrack, value))
            {
                OnPropertyChanged(nameof(NextTrackLabel));
            }
        }
    }

    public double PlaybackOffsetSeconds
    {
        get => _playbackOffsetSeconds;
        private set
        {
            if (SetProperty(ref _playbackOffsetSeconds, value))
            {
                OnPropertyChanged(nameof(PlaybackOffsetLabel));
            }
        }
    }

    public bool HasCurrentTrack => CurrentTrack is not null;
    public string CurrentTrackTitle => CurrentTrack?.Track.Title ?? "No programme on air";
    public string NextTrackLabel => NextTrack is null
        ? "No upcoming track"
        : $"Next · {NextTrack.Track.Title} · {NextTrack.StartAt:HH:mm} UTC";
    public string PlaybackOffsetLabel => $"Live +{TimeSpan.FromSeconds(Math.Max(0, PlaybackOffsetSeconds)):mm\\:ss}";
    public string CacheLabel => UsingCache ? "Cached schedule" : "Live schedule";
    public double AudioLevel => _playbackSession.AudioLevel;
    public bool IsLive => IsSessionActive && IsAvailable && !IsPaused && CurrentTrack is not null;
    public bool ShowLiveDot => IsLive && !_playbackSession.IsLoading;
    public bool IsConnecting => IsRefreshing || _isResynchronizing;
    public bool IsSessionBuffering => IsSessionActive && _playbackSession.IsLoading;
    public string? SessionError => IsSessionActive ? _playbackSession.Error : null;
    public bool HasSessionError => !string.IsNullOrWhiteSpace(SessionError);
    public bool ShowConnectingIndicator => IsConnecting || IsSessionBuffering;
    public bool CanToggleLivePlayback => IsSessionActive && IsAvailable && CurrentTrack is not null && !IsConnecting;
    public string BroadcastStateLabel => IsPaused
        ? "PAUSED"
        : IsLive ? "LIVE" : IsConnecting ? "CONNECTING" : StatusLabel.ToUpperInvariant();
    public string CoverHintGlyph => IsPaused ? "\uE768" : "\uE769";
    public string CoverAutomationName => IsPaused ? "Resume HITS live radio" : "Pause HITS live radio";
    public string DisplayTitle => CurrentTrack?.Track.Title ?? "HITS is off air";
    public string DisplayArtist => CurrentTrack?.Track.Artist ?? Description;
    public string DisplayAlbum => CurrentTrack?.Track.Album ?? string.Empty;
    public string? CurrentCoverPath => CurrentTrack?.Track.CoverPath;

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        return _hitsService.RefreshAsync(cancellationToken: cancellationToken);
    }

    public void Tick()
    {
        _hitsService.UpdatePosition(DateTimeOffset.UtcNow);
    }

    [RelayCommand]
    private Task RefreshAsync()
    {
        return _hitsService.RefreshAsync();
    }

    [RelayCommand]
    private Task PrepareHitsSessionAsync()
    {
        if (!IsAvailable || CurrentTrack is null)
        {
            return Task.CompletedTask;
        }

        _playbackSession.Begin();
        IsSessionActive = true;
        IsPaused = false;
        SyncPlayback(forceReload: true);
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void EndHitsSession()
    {
        CancelFallback();
        CancelNextTrackPrewarm();
        ClearPendingSeek();
        _playbackSession.End();
        IsSessionActive = false;
        IsPaused = false;
        _isResynchronizing = false;
        NotifyPresentationStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanToggleLivePlayback))]
    private void ToggleLivePlayback()
    {
        if (IsPaused)
        {
            _isResynchronizing = true;
            IsPaused = false;
            _playbackSession.Resume();
            _hitsService.UpdatePosition(_timeProvider.GetUtcNow());
            _isResynchronizing = false;
            NotifyPresentationStateChanged();
            SyncPlayback(forceReload: true);
            return;
        }

        IsPaused = true;
        CancelFallback();
        CancelNextTrackPrewarm();
        ClearPendingSeek();
        _playbackSession.Pause();
    }

    [RelayCommand]
    private Task PlayTrackAsync(HitsScheduleItemModel item)
    {
        CancelFallback();
        _playbackSession.Begin();
        IsSessionActive = true;
        IsPaused = false;
        SetPendingSeek(
            item.Track.Id,
            item.Contains(DateTimeOffset.UtcNow)
                ? Math.Max(0, (DateTimeOffset.UtcNow - item.StartAt).TotalSeconds)
                : 0);
        _playbackSession.Play(item.Track);
        return Task.CompletedTask;
    }

    private void RefreshState()
    {
        var state = _hitsService.Current;
        Status = state.Status;
        StatusLabel = state.StatusLabel;
        Description = state.Description;
        EditionDate = state.EditionDate;
        IsAvailable = state.IsAvailable;
        IsRefreshing = state.IsRefreshing;
        UsingCache = state.UsingCache;
        CurrentTrack = state.CurrentTrack;
        NextTrack = state.NextTrack;
        PlaybackOffsetSeconds = state.PlaybackOffsetSeconds;
        _snapshotUtcTime = state.CurrentUtcTime;

        if (!ReferenceEquals(_publishedTracks, state.Tracks))
        {
            _publishedTracks = state.Tracks;
            Tracks.Clear();
            foreach (var track in state.Tracks)
            {
                Tracks.Add(track);
            }
        }

        SyncPlayback(forceReload: false);
    }

    private void SyncPlayback(bool forceReload)
    {
        if (!IsSessionActive || IsPaused || _isResynchronizing)
        {
            return;
        }

        if (Status != HitsStatusKind.Ready || CurrentTrack is null)
        {
            CancelFallback();
            CancelNextTrackPrewarm();
            ClearPendingSeek();
            _playbackSession.Stop();
            return;
        }

        ScheduleNextTrackPrewarmIfNeeded();

        var playbackTrack = _playbackSession.CurrentTrack;
        if (forceReload || playbackTrack?.Id != CurrentTrack.Track.Id)
        {
            CancelFallback();
            var item = CurrentTrack;

            // 1. Cache-first local-disk rollover (<50ms) before any network resolution.
            if (_audioCache is not null)
            {
                var cachedTrack = _audioCache.TryGetCachedTrack(CreateCanonicalCacheTrack(item));
                if (cachedTrack is not null)
                {
                    var localTrack = item.Track with
                    {
                        PlaybackUrl = cachedTrack.PlaybackUrl,
                        PlaybackHeaders = null,
                        BackupSourceName = null,
                        OnlineCandidateKey = cachedTrack.OnlineCandidateKey
                    };
                    if (TryComputeSyncLiveOffset(item, localTrack.DurationSeconds, out var cachedOffset))
                    {
                        SetPendingSeek(item.Track.Id, cachedOffset);
                        _playbackSession.PlayLive(localTrack, cachedOffset);
                    }
                    return;
                }
            }

            // 2. China-first bypass: skip direct Audius immediately once api.audius.co is degraded.
            if (IsAudiusTrack(item.Track) && _providers is not null && _audiusCooldown.IsDegraded(AudiusHost))
            {
                StartChinaBypass(item);
                return;
            }

            if (!TryComputeSyncLiveOffset(item, item.Track.DurationSeconds, out var liveOffset))
            {
                return;
            }

            SetPendingSeek(item.Track.Id, liveOffset);
            _playbackSession.PlayLive(item.Track, liveOffset);
            if (_providers is not null && IsAudiusTrack(item.Track))
            {
                if (HasSessionError)
                {
                    _audiusCooldown.RecordTransportFailure(AudiusHost);
                }

                if (!HasActiveFallback() && (_playbackSession.IsLoading || HasSessionError))
                {
                    StartFallback(item);
                }
            }
            return;
        }

        if (_pendingSeekTrackId == CurrentTrack.Track.Id && _playbackSession.IsLoading)
            _pendingSeekSeconds = ClampLiveOffset(PlaybackOffsetSeconds, playbackTrack?.DurationSeconds ?? CurrentTrack.Track.DurationSeconds);

        if (!_playbackSession.IsLoading
            && Math.Abs(_playbackSession.PositionSeconds - PlaybackOffsetSeconds) >= 1.4)
        {
            _playbackSession.Seek(ClampLiveOffset(PlaybackOffsetSeconds, playbackTrack?.DurationSeconds ?? CurrentTrack.Track.DurationSeconds));
        }
    }

    private void HandlePlaybackStateChanged()
    {
        if (_playbackSession.IsPlaying && !_playbackSession.IsLoading)
        {
            if (IsAudiusTrack(_playbackSession.CurrentTrack))
            {
                _audiusCooldown.RecordSuccess(AudiusHost);
            }

            CancelFallback();
        }
        else if (IsSessionActive
            && !IsPaused
            && HasSessionError
            && IsAudiusTrack(_playbackSession.CurrentTrack))
        {
            _audiusCooldown.RecordTransportFailure(AudiusHost);
            if (!HasActiveFallback()
                && _providers is not null
                && CurrentTrack is { } activeItem
                && string.Equals(activeItem.Track.Id, _playbackSession.CurrentTrack?.Id, StringComparison.Ordinal))
            {
                StartFallback(activeItem);
            }
        }
        ApplyPendingSeek();
        OnPropertyChanged(nameof(IsSessionActive));
        OnPropertyChanged(nameof(IsSessionBuffering));
        OnPropertyChanged(nameof(SessionError));
        OnPropertyChanged(nameof(HasSessionError));
        OnPropertyChanged(nameof(ShowConnectingIndicator));
        NotifyPresentationStateChanged();
    }

    private void ApplyPendingSeek()
    {
        if (_isApplyingPendingSeek)
        {
            return;
        }

        if (_pendingSeekSeconds is not double target
            || _playbackSession.IsLoading
            || _playbackSession.CurrentTrack is not { } playbackTrack
            || !string.Equals(playbackTrack.Id, _pendingSeekTrackId, StringComparison.Ordinal))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (_pendingSeekAttempts > 0
            && now - _lastPendingSeekAttemptAt < TimeSpan.FromMilliseconds(300))
        {
            return;
        }

        if (Math.Abs(_playbackSession.PositionSeconds - target) < 1.4)
        {
            ClearPendingSeek();
            return;
        }

        if (_pendingSeekAttempts >= 12)
        {
            ClearPendingSeek();
            return;
        }

        _pendingSeekAttempts++;
        _lastPendingSeekAttemptAt = now;
        _isApplyingPendingSeek = true;
        try
        {
            _playbackSession.Seek(target);
        }
        finally
        {
            _isApplyingPendingSeek = false;
        }
    }

    private void SetPendingSeek(string trackId, double seconds)
    {
        _pendingSeekTrackId = trackId;
        _pendingSeekSeconds = Math.Max(0, seconds);
        _pendingSeekAttempts = 0;
        _lastPendingSeekAttemptAt = DateTimeOffset.MinValue;
    }

    private void ClearPendingSeek()
    {
        _pendingSeekTrackId = null;
        _pendingSeekSeconds = null;
        _pendingSeekAttempts = 0;
        _lastPendingSeekAttemptAt = DateTimeOffset.MinValue;
    }

    private void NotifyPresentationStateChanged()
    {
        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(ShowLiveDot));
        OnPropertyChanged(nameof(IsConnecting));
        OnPropertyChanged(nameof(CanToggleLivePlayback));
        OnPropertyChanged(nameof(BroadcastStateLabel));
        OnPropertyChanged(nameof(CoverHintGlyph));
        OnPropertyChanged(nameof(CoverAutomationName));
        ToggleLivePlaybackCommand.NotifyCanExecuteChanged();
    }
}
