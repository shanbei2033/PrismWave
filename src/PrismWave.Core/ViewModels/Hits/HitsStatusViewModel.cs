using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;

namespace PrismWave_WinUI.ViewModels.Hits;

public sealed class HitsChannelItemViewModel : ObservableObject
{
    private string _name;
    private string _tagline;
    private bool _isSelected;

    public HitsChannelItemViewModel(
        string id,
        string name,
        string tagline,
        bool isSelected,
        bool usesDayparts = false)
    {
        Id = id;
        _name = name;
        _tagline = tagline;
        _isSelected = isSelected;
        UsesDayparts = usesDayparts;
    }

    public string Id { get; }
    public bool UsesDayparts { get; }

    public string Name
    {
        get => _name;
        internal set => SetProperty(ref _name, value);
    }

    public string Tagline
    {
        get => _tagline;
        internal set => SetProperty(ref _tagline, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }
}

public sealed class HitsUpcomingItemViewModel : ObservableObject
{
    private string? _coverPath;

    public HitsUpcomingItemViewModel(
        int slot,
        string trackId,
        string airTimeLabel,
        string title,
        string artist,
        string album,
        string duration,
        string? coverPath,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        TrackModel track)
    {
        Slot = slot;
        TrackId = trackId;
        AirTimeLabel = airTimeLabel;
        Title = title;
        Artist = artist;
        Album = album;
        Duration = duration;
        _coverPath = coverPath;
        StartAt = startAt;
        EndAt = endAt;
        Track = track;
    }

    public int Slot { get; }
    public string TrackId { get; }
    public string AirTimeLabel { get; }
    public string Title { get; }
    public string Artist { get; }
    public string Album { get; }
    public string Duration { get; }
    public DateTimeOffset StartAt { get; }
    public DateTimeOffset EndAt { get; }
    public TrackModel Track { get; }

    public string? CoverPath
    {
        get => _coverPath;
        internal set => SetProperty(ref _coverPath, value);
    }
}

public sealed partial class HitsStatusViewModel : ObservableObject
{
    public const int MaxConsecutiveAutoSkips = 0;
    private const int MaxUpcomingTracks = 20;
    private const int MaxPrewarmTrackCount = 2;
    private const string AudiusHost = "api.audius.co";

    private readonly IHitsService _hitsService;
    private readonly IHitsPlaybackSession _playbackSession;
    private readonly IPlaybackService? _volumePlaybackService;
    private readonly IOnlineProviderService? _providers;
    private readonly IOnlineAudioCache? _audioCache;
    private readonly HostCooldownGuard _audiusCooldown;
    private readonly TimeProvider _timeProvider;
    private readonly ICoverService? _coverService;
    private readonly ILibraryService? _libraryService;
    private readonly ISettingsService? _settingsService;
    private readonly IUiDispatcher? _uiDispatcher;
    private readonly SynchronizationContext? _uiContext;
    private readonly object _ctsGate = new();
    private readonly object _coverGate = new();
    private readonly HashSet<string> _inFlightCoverTrackIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _coverMissCooldownUntilUtc = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _resolvedCoverByTrackId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _resolvedCoverBySongKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failedSlotTrackIds = new(StringComparer.Ordinal);

    private CancellationTokenSource? _fallback;
    private CancellationTokenSource? _nextTrackPrewarm;
    private CancellationTokenSource? _upcomingCovers;
    private string? _prewarmedSignature;
    private string? _resolvingTrackId;
    private bool _isResolvingPrismTrack;
    private string? _failedCurrentSlotTrackId;
    private string? _lastDispatchedTrackId;
    private string? _retriedNetworkAfterCacheFailureTrackId;
    private HitsScheduleItemModel? _hotSwapPinnedTrack;
    private string? _radioSessionError;
    private int _channelSwitchRevision;
    private string _displayLanguage = "zh-CN";
    private double _fallbackVolume = 0.78;
    private double _observedVolume = 0.78;

    private bool _hasAudioQualityBadge;
    private string _audioQualityBadgeLabel = string.Empty;
    private string _audioQualityDetailText = string.Empty;
    private string _audioQualityIconKind = string.Empty;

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
    private string _selectedChannelId = PrismRadioCatalogEngine.DefaultChannelId;
    private string _channelName = string.Empty;
    private string _channelTagline = string.Empty;
    private string? _daypartKey;
    private string _daypartLabel = string.Empty;
    private string _todayDateLabel = string.Empty;
    private double _elapsedSeconds;
    private double _totalDurationSeconds;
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
        TimeProvider? timeProvider = null,
        ICoverService? coverService = null,
        ILibraryService? libraryService = null,
        ISettingsService? settingsService = null,
        IUiDispatcher? uiDispatcher = null)
    {
        _hitsService = hitsService;
        _playbackSession = playbackSession;
        _volumePlaybackService = playbackSession as IPlaybackService;
        _providers = providers;
        _audioCache = audioCache;
        _audiusCooldown = audiusCooldown ?? new HostCooldownGuard();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _coverService = coverService;
        _libraryService = libraryService;
        _settingsService = settingsService;
        _uiDispatcher = uiDispatcher;
        if (_uiDispatcher is null)
        {
            var currentContext = SynchronizationContext.Current;
            if (currentContext is not null && IsUiSynchronizationContext(currentContext))
            {
                _uiContext = currentContext;
            }
        }

        _displayLanguage = ResolveLanguage();
        _observedVolume = _volumePlaybackService is not null
            ? Math.Clamp(_volumePlaybackService.Volume, 0d, 1d)
            : _fallbackVolume;

        _hitsService.StateChanged += (_, _) => InvokeOnUiContext(RefreshState);
        _playbackSession.StateChanged += (_, _) => HandlePlaybackStateChanged();
        if (_volumePlaybackService is not null)
        {
            _volumePlaybackService.StateChanged += (_, _) => HandleVolumeServiceStateChanged();
        }

        if (_libraryService is not null)
        {
            _libraryService.LibraryChanged += (_, _) => RefreshFavoriteState();
        }

        if (_coverService is not null)
        {
            _coverService.CoverChanged += HandleCoverServiceCoverChanged;
        }

        if (_settingsService is not null)
        {
            _settingsService.SettingsChanged += HandleSettingsChanged;
        }

        RefreshState();
    }

    public ObservableCollection<HitsScheduleItemModel> Tracks { get; } = new();
    public ObservableCollection<HitsChannelItemViewModel> Channels { get; } = new();
    public ObservableCollection<HitsUpcomingItemViewModel> UpcomingTracks { get; } = new();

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
        private set
        {
            if (SetProperty(ref _editionDate, value))
            {
                RefreshTodayDateLabel();
            }
        }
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
                RefreshAudioQuality();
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

    public string SelectedChannelId
    {
        get => _selectedChannelId;
        private set => SetProperty(ref _selectedChannelId, value);
    }

    public string ChannelName
    {
        get => _channelName;
        private set => SetProperty(ref _channelName, value);
    }

    public string ChannelTagline
    {
        get => _channelTagline;
        private set => SetProperty(ref _channelTagline, value);
    }

    public string DaypartLabel
    {
        get => _daypartLabel;
        private set
        {
            if (SetProperty(ref _daypartLabel, value))
            {
                OnPropertyChanged(nameof(HasDaypart));
            }
        }
    }

    public bool HasDaypart => !string.IsNullOrWhiteSpace(DaypartLabel);

    public string TodayDateLabel
    {
        get => _todayDateLabel;
        private set => SetProperty(ref _todayDateLabel, value);
    }

    public bool HasAudioQualityBadge
    {
        get => _hasAudioQualityBadge;
        private set => SetProperty(ref _hasAudioQualityBadge, value);
    }

    public string AudioQualityBadgeLabel
    {
        get => _audioQualityBadgeLabel;
        private set => SetProperty(ref _audioQualityBadgeLabel, value);
    }

    public string AudioQualityDetailText
    {
        get => _audioQualityDetailText;
        private set => SetProperty(ref _audioQualityDetailText, value);
    }

    public string AudioQualityIconKind
    {
        get => _audioQualityIconKind;
        private set => SetProperty(ref _audioQualityIconKind, value);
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
                RefreshFavoriteState();
                RefreshLiveProgress();
                RefreshAudioQuality();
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
                RefreshLiveProgress();
            }
        }
    }

    public double ElapsedSeconds
    {
        get => _elapsedSeconds;
        private set
        {
            if (SetProperty(ref _elapsedSeconds, value))
            {
                OnPropertyChanged(nameof(ElapsedLabel));
                OnPropertyChanged(nameof(LiveProgressRatio));
            }
        }
    }

    public double TotalDurationSeconds
    {
        get => _totalDurationSeconds;
        private set
        {
            if (SetProperty(ref _totalDurationSeconds, value))
            {
                OnPropertyChanged(nameof(TotalDurationLabel));
                OnPropertyChanged(nameof(LiveProgressRatio));
            }
        }
    }

    public string ElapsedLabel => FormatTime(ElapsedSeconds);

    public string TotalDurationLabel => TotalDurationSeconds > 0
        ? FormatTime(TotalDurationSeconds)
        : CurrentTrack?.Track.Duration ?? "--:--";

    public double LiveProgressRatio => TotalDurationSeconds > 0
        ? Math.Clamp(ElapsedSeconds / TotalDurationSeconds, 0d, 1d)
        : 0d;

    public double Volume
    {
        get => _volumePlaybackService is not null
            ? Math.Clamp(_volumePlaybackService.Volume, 0d, 1d)
            : _fallbackVolume;
        set
        {
            if (!double.IsFinite(value))
            {
                return;
            }

            var clamped = Math.Clamp(value, 0d, 1d);
            if (_volumePlaybackService is not null)
            {
                var changed = Math.Abs(_volumePlaybackService.Volume - clamped) > 0.0001;
                if (changed)
                {
                    _volumePlaybackService.SetVolume(clamped);
                }

                var updated = Math.Clamp(_volumePlaybackService.Volume, 0d, 1d);
                if (Math.Abs(_observedVolume - updated) > 0.0001 || changed)
                {
                    _observedVolume = updated;
                    OnPropertyChanged(nameof(Volume));
                    OnPropertyChanged(nameof(VolumeGlyph));
                }

                return;
            }

            if (Math.Abs(_fallbackVolume - clamped) > 0.0001)
            {
                _fallbackVolume = clamped;
                _observedVolume = clamped;
                OnPropertyChanged(nameof(Volume));
                OnPropertyChanged(nameof(VolumeGlyph));
            }
        }
    }

    public string VolumeGlyph => Volume switch
    {
        <= 0.001 => "\uE74F",
        <= 0.33 => "\uE993",
        <= 0.66 => "\uE994",
        _ => "\uE995"
    };

    public bool HasCurrentTrack => CurrentTrack is not null;
    public bool HasUpcomingTracks => UpcomingTracks.Count > 0;
    public string CurrentTrackTitle => CurrentTrack?.Track.Title ?? "No programme on air";
    public string NextTrackLabel => NextTrack is null
        ? "No upcoming track"
        : $"Next · {NextTrack.Track.Title} · {NextTrack.StartAt:HH:mm} UTC";
    public string PlaybackOffsetLabel => $"Live +{TimeSpan.FromSeconds(Math.Max(0, PlaybackOffsetSeconds)):mm\\:ss}";
    public string CacheLabel => UsingCache ? "Cached schedule" : "Live schedule";
    public double AudioLevel => _playbackSession.AudioLevel;
    public bool IsLive => IsSessionActive && IsAvailable && !IsPaused && CurrentTrack is not null;
    public bool IsLivePlaying => IsSessionActive && !IsPaused && IsAvailable && CurrentTrack is not null && !HasSessionError;
    public bool ShowLiveDot => IsLive && !_playbackSession.IsLoading && !_isResolvingPrismTrack && !HasSessionError;
    public bool IsConnecting => IsRefreshing || _isResynchronizing || _isResolvingPrismTrack;
    public bool IsSessionBuffering => IsSessionActive && (_playbackSession.IsLoading || _isResolvingPrismTrack);
    public string? SessionError => IsSessionActive
        ? _radioSessionError ?? (ShouldSuppressTransientPlaybackError() ? null : _playbackSession.Error)
        : null;
    public bool HasSessionError => !string.IsNullOrWhiteSpace(SessionError);
    public bool ShowConnectingIndicator => IsConnecting || IsSessionBuffering;
    public bool CanToggleLivePlayback => IsAvailable && CurrentTrack is not null && !IsRefreshing && !_isResynchronizing;
    public bool CanRetryCurrentTrack => IsSessionActive && IsAvailable && CurrentTrack is not null && !IsConnecting;
    public string BroadcastStateLabel => IsPaused
        ? "PAUSED"
        : IsLive && !_isResolvingPrismTrack ? "LIVE" : IsConnecting ? "CONNECTING" : StatusLabel.ToUpperInvariant();
    public string CoverHintGlyph => IsLivePlaying ? "\uE769" : "\uE768";
    public string CoverAutomationName => IsPaused ? "Resume HITS live radio" : "Pause HITS live radio";
    public string DisplayTitle => CurrentTrack?.Track.Title ?? "HITS is off air";
    public string DisplayArtist => CurrentTrack?.Track.Artist ?? Description;
    public string DisplayAlbum => CurrentTrack?.Track.Album ?? string.Empty;
    public string? CurrentCoverPath => CurrentTrack is null ? null : ResolveKnownCoverPath(CurrentTrack.Track);

    public bool CanFavoriteCurrentTrack => _libraryService is not null
        && CurrentTrack is not null
        && (CurrentTrack.Track.IsRemote || !string.IsNullOrWhiteSpace(CurrentTrack.Track.Path));

    public bool IsCurrentTrackFavorite => CurrentTrack is not null
        && _libraryService?.Favorites.Any(track =>
            string.Equals(track.Path, CurrentTrack.Track.Path, StringComparison.OrdinalIgnoreCase)) == true;

    public string CurrentFavoriteGlyph => IsCurrentTrackFavorite ? "\uEB52" : "\uEB51";

    public int ConsecutiveAutoSkipCount => 0;

    public void SetVolume(double value) => Volume = value;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _hitsService.RefreshAsync(cancellationToken: cancellationToken);
        var latest = _hitsService.Current;
        if (latest.Status != Status
            || !ReferenceEquals(_publishedTracks, latest.Tracks)
            || !string.Equals(CurrentTrack?.Track.Id, latest.CurrentTrack?.Track.Id, StringComparison.Ordinal))
        {
            RefreshState();
        }
    }

    public void Tick()
    {
        _hitsService.UpdatePosition(_timeProvider.GetUtcNow());
        RefreshLiveProgress();
        RefreshTodayDateLabel();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        ClearCoverMissCooldowns();
        if (!IsSessionActive || IsPaused || _failedCurrentSlotTrackId is not null || HasSessionError)
        {
            ResetSlotFailureState();
            ClearRadioSessionError();
        }

        var cloudUpdated = await _hitsService.RefreshCloudCatalogIfNeededAsync(force: true);
        if (!cloudUpdated || Status != HitsStatusKind.Ready || CurrentTrack is null)
        {
            await _hitsService.RefreshAsync();
        }

        ScheduleUpcomingCoversIfNeeded();
    }

    [RelayCommand(CanExecute = nameof(CanRetryCurrentTrack))]
    private void RetryCurrentTrack()
    {
        if (!CanRetryCurrentTrack || CurrentTrack is null)
        {
            return;
        }

        ClearCoverMissCooldowns();
        ResetSlotFailureState();
        ClearRadioSessionError();
        if (IsPaused)
        {
            IsPaused = false;
            _playbackSession.Resume();
        }

        EnsureCurrentTrackCover(CurrentTrack.Track);
        ScheduleUpcomingCoversIfNeeded();
        SyncPlayback(forceReload: true);
        NotifyPresentationStateChanged();
    }

    [RelayCommand]
    private async Task SelectChannelAsync(string? channelId)
    {
        var normalized = channelId?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }

        if (string.Equals(normalized, SelectedChannelId, StringComparison.Ordinal)
            && IsAvailable
            && string.IsNullOrWhiteSpace(_radioSessionError)
            && _failedCurrentSlotTrackId is null)
        {
            return;
        }

        var revision = Interlocked.Increment(ref _channelSwitchRevision);
        _hotSwapPinnedTrack = null;
        CancelFallback();
        CancelNextTrackPrewarm();
        CancelUpcomingCovers();
        ClearPendingSeek();
        ResetSlotFailureState();
        ClearRadioSessionError();

        var previousTrackId = CurrentTrack?.Track.Id;
        await _hitsService.SelectChannelAsync(normalized);
        if (revision != _channelSwitchRevision)
        {
            return;
        }

        RefreshState();

        if (IsSessionActive
            && !IsPaused
            && IsAvailable
            && CurrentTrack is not null
            && string.Equals(CurrentTrack.Track.Id, previousTrackId, StringComparison.Ordinal))
        {
            SyncPlayback(forceReload: true);
        }
    }

    [RelayCommand]
    private Task PrepareHitsSessionAsync()
    {
        if (!IsAvailable || CurrentTrack is null)
        {
            return Task.CompletedTask;
        }

        StartupLog.Write($"hits.session.begin: channel={SelectedChannelId}, track={CurrentTrack.Track.Id}");
        _hotSwapPinnedTrack = null;
        ResetSlotFailureState();
        ClearRadioSessionError();
        _playbackSession.Begin();
        IsSessionActive = true;
        IsPaused = false;
        SyncPlayback(forceReload: true);
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void EndHitsSession()
    {
        _hotSwapPinnedTrack = null;
        CancelFallback();
        CancelNextTrackPrewarm();
        CancelUpcomingCovers();
        ClearPendingSeek();
        ResetSlotFailureState();
        ClearRadioSessionError();
        _playbackSession.End();
        IsSessionActive = false;
        IsPaused = false;
        _isResynchronizing = false;
        RefreshAudioQuality();
        NotifyPresentationStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanToggleLivePlayback))]
    private void ToggleLivePlayback()
    {
        if (!IsSessionActive)
        {
            _ = PrepareHitsSessionAsync();
            return;
        }

        if (IsPaused)
        {
            _isResynchronizing = true;
            _hotSwapPinnedTrack = null;
            ResetSlotFailureState();
            ClearRadioSessionError();
            IsPaused = false;
            _playbackSession.Resume();
            _hitsService.UpdatePosition(_timeProvider.GetUtcNow());
            _isResynchronizing = false;
            NotifyPresentationStateChanged();
            SyncPlayback(forceReload: true);
            return;
        }

        IsPaused = true;
        _hotSwapPinnedTrack = null;
        CancelFallback();
        CancelNextTrackPrewarm();
        ClearPendingSeek();
        _playbackSession.Pause();
    }

    [RelayCommand(CanExecute = nameof(CanFavoriteCurrentTrack))]
    private async Task ToggleCurrentFavoriteAsync()
    {
        if (_libraryService is null || CurrentTrack is null || !CanFavoriteCurrentTrack)
        {
            return;
        }

        var cover = CurrentCoverPath;
        var trackToToggle = !string.IsNullOrWhiteSpace(cover) && string.IsNullOrWhiteSpace(CurrentTrack.Track.CoverPath)
            ? CurrentTrack.Track with { CoverPath = cover }
            : CurrentTrack.Track;
        await _libraryService.ToggleFavoriteAsync(trackToToggle);
        RefreshFavoriteState();
    }

    [RelayCommand]
    private Task PlayTrackAsync(HitsScheduleItemModel item)
    {
        _hotSwapPinnedTrack = null;
        CancelFallback();
        ResetSlotFailureState();
        ClearRadioSessionError();
        _playbackSession.Begin();
        IsSessionActive = true;
        IsPaused = false;
        if (IsPrismRadioTrack(item.Track) && _providers is not null)
        {
            CurrentTrack = item;
            _lastDispatchedTrackId = item.Track.Id;
            StartPrismRadioResolution(item);
            return Task.CompletedTask;
        }

        var nowUtc = GetEffectiveUtcNow();
        SetPendingSeek(
            item.Track.Id,
            item.Contains(nowUtc)
                ? Math.Max(0, (nowUtc - item.StartAt).TotalSeconds)
                : 0);
        _lastDispatchedTrackId = item.Track.Id;
        _playbackSession.Play(item.Track);
        return Task.CompletedTask;
    }

    private void RefreshState()
    {
        var state = _hitsService.Current;
        var previousChannelId = SelectedChannelId;
        var incomingChannelId = !string.IsNullOrWhiteSpace(state.ChannelId)
            ? state.ChannelId!
            : !string.IsNullOrWhiteSpace(_hitsService.CurrentChannelId)
                ? _hitsService.CurrentChannelId
                : PrismRadioCatalogEngine.DefaultChannelId;
        var channelChanged = !string.Equals(previousChannelId, incomingChannelId, StringComparison.Ordinal);

        if (channelChanged)
        {
            _hotSwapPinnedTrack = null;
            ResetSlotFailureState();
            ClearRadioSessionError();
        }

        Status = state.Status;
        StatusLabel = state.StatusLabel;
        Description = state.Description;
        EditionDate = state.EditionDate;
        IsAvailable = state.IsAvailable;
        IsRefreshing = state.IsRefreshing;
        UsingCache = state.UsingCache;
        _snapshotUtcTime = state.CurrentUtcTime;

        var effectiveNowUtc = GetEffectiveUtcNow();
        var scheduledId = state.CurrentTrack?.Track.Id;

        // When the live schedule naturally advances to a new slot, clear any failure from the previous slot.
        if (_failedCurrentSlotTrackId is not null
            && !string.Equals(scheduledId, _failedCurrentSlotTrackId, StringComparison.Ordinal))
        {
            ResetSlotFailureState();
            ClearRadioSessionError();
        }

        // Release any hot-swap pin once playback stops/pauses, goes off-air, fails,
        // converges with the incoming slot, or reaches the active track's natural EndAt.
        if (_hotSwapPinnedTrack is not null
            && (!IsSessionActive
                || IsPaused
                || _isResynchronizing
                || state.Status != HitsStatusKind.Ready
                || state.CurrentTrack is null
                || effectiveNowUtc >= _hotSwapPinnedTrack.EndAt
                || string.Equals(scheduledId, _hotSwapPinnedTrack.Track.Id, StringComparison.Ordinal)
                || _failedSlotTrackIds.Contains(_hotSwapPinnedTrack.Track.Id)))
        {
            _hotSwapPinnedTrack = null;
        }

        // Hot-swap protection: when a background cloud catalog refresh swaps the schedule
        // mid-song on the same channel while a track is actively playing before its EndAt,
        // keep that track playing undisturbed and switch UpcomingTracks/prewarm immediately.
        if (_hotSwapPinnedTrack is null
            && !channelChanged
            && IsSessionActive
            && !IsPaused
            && !_isResynchronizing
            && state.Status == HitsStatusKind.Ready
            && state.CurrentTrack is not null
            && CurrentTrack is { } activeBeforeRefresh
            && !string.Equals(scheduledId, activeBeforeRefresh.Track.Id, StringComparison.Ordinal)
            && effectiveNowUtc < activeBeforeRefresh.EndAt
            && !_failedSlotTrackIds.Contains(activeBeforeRefresh.Track.Id)
            && IsTrackActivelyBoundToSession(activeBeforeRefresh))
        {
            _hotSwapPinnedTrack = activeBeforeRefresh;
        }

        var hotSwapUpcoming = _hotSwapPinnedTrack is not null
            ? ProjectHotSwapUpcomingItems(state.Tracks, _hotSwapPinnedTrack, state.NextTrack, effectiveNowUtc, MaxUpcomingTracks)
            : null;
        var effectiveCurrent = _hotSwapPinnedTrack ?? state.CurrentTrack;
        CurrentTrack = effectiveCurrent;
        NextTrack = _hotSwapPinnedTrack is not null
            ? (hotSwapUpcoming!.Count > 0 ? hotSwapUpcoming[0] : state.NextTrack)
            : state.NextTrack;
        PlaybackOffsetSeconds = _hotSwapPinnedTrack is not null
            ? Math.Max(0d, (effectiveNowUtc - _hotSwapPinnedTrack.StartAt).TotalSeconds)
            : state.PlaybackOffsetSeconds;

        if (!ReferenceEquals(_publishedTracks, state.Tracks))
        {
            _publishedTracks = state.Tracks;
            Tracks.Clear();
            foreach (var track in state.Tracks)
            {
                Tracks.Add(track);
            }
        }

        _daypartKey = !string.IsNullOrWhiteSpace(state.DaypartKey)
            ? state.DaypartKey
            : string.Equals(incomingChannelId, PrismRadioCatalogEngine.DefaultChannelId, StringComparison.Ordinal)
              && IsDaypartKey(effectiveCurrent?.Window)
                ? effectiveCurrent!.Window
                : null;

        RefreshChannelPresentation(incomingChannelId, state.ChannelName, state.ChannelTagline);
        RefreshTodayDateLabel();
        RefreshUpcomingTracks(state.Tracks, effectiveCurrent, hotSwapUpcoming);
        RefreshLiveProgress();

        if (effectiveCurrent is not null)
        {
            EnsureCurrentTrackCover(effectiveCurrent.Track);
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
            _lastDispatchedTrackId = null;
            _playbackSession.Stop();
            return;
        }

        if (!IsPrismRadioTrack(CurrentTrack.Track) || !_isResolvingPrismTrack)
        {
            ScheduleNextTrackPrewarmIfNeeded();
        }

        var item = CurrentTrack;

        // Strict live slot: never spin-loop a failed current slot on 1s ticks.
        // Wait until the user clicks Retry or the live broadcast naturally rolls over to the next slot.
        if (!forceReload
            && (string.Equals(_failedCurrentSlotTrackId, item.Track.Id, StringComparison.Ordinal)
                || _failedSlotTrackIds.Contains(item.Track.Id)))
        {
            return;
        }

        var playbackTrack = _playbackSession.CurrentTrack;
        if (forceReload || playbackTrack?.Id != item.Track.Id)
        {
            if (!forceReload
                && string.Equals(_lastDispatchedTrackId, item.Track.Id, StringComparison.Ordinal))
            {
                return;
            }

            if (!forceReload
                && IsPrismRadioTrack(item.Track)
                && HasActiveFallback()
                && string.Equals(_resolvingTrackId, item.Track.Id, StringComparison.Ordinal))
            {
                return;
            }

            CancelFallback();

            // 1. Cache-first local-disk rollover (<50ms) before any network resolution.
            if (_audioCache is not null
                && !string.Equals(_retriedNetworkAfterCacheFailureTrackId, item.Track.Id, StringComparison.Ordinal))
            {
                var cachedTrack = _audioCache.TryGetCachedTrack(CreateCanonicalCacheTrack(item));
                if (cachedTrack is not null)
                {
                    var knownCover = ResolveKnownCoverPath(item.Track);
                    var localTrack = item.Track with
                    {
                        PlaybackUrl = cachedTrack.PlaybackUrl,
                        PlaybackHeaders = null,
                        BackupSourceName = null,
                        OnlineCandidateKey = cachedTrack.OnlineCandidateKey,
                        CoverPath = !string.IsNullOrWhiteSpace(knownCover) ? knownCover : item.Track.CoverPath
                    };
                    if (TryComputeSyncLiveOffset(item, localTrack.DurationSeconds, out var cachedOffset))
                    {
                        _lastDispatchedTrackId = item.Track.Id;
                        SetPendingSeek(item.Track.Id, cachedOffset);
                        _playbackSession.PlayLive(localTrack, cachedOffset);
                        HandleSynchronousPrismLoadErrorIfAny(item);
                    }

                    return;
                }
            }

            // 2. PRISM-FM virtual schedule tracks always resolve via China-first domestic + backup providers (never Audius).
            if (IsPrismRadioTrack(item.Track) && _providers is not null)
            {
                if (playbackTrack is not null && !string.Equals(playbackTrack.Id, item.Track.Id, StringComparison.Ordinal))
                {
                    _playbackSession.Stop();
                }

                _lastDispatchedTrackId = item.Track.Id;
                StartPrismRadioResolution(item);
                return;
            }

            // 3. China-first bypass for legacy Audius tracks once api.audius.co is degraded.
            if (IsAudiusTrack(item.Track) && _providers is not null && _audiusCooldown.IsDegraded(AudiusHost))
            {
                _lastDispatchedTrackId = item.Track.Id;
                StartChinaBypass(item);
                return;
            }

            if (!TryComputeSyncLiveOffset(item, item.Track.DurationSeconds, out var liveOffset))
            {
                return;
            }

            _lastDispatchedTrackId = item.Track.Id;
            SetPendingSeek(item.Track.Id, liveOffset);
            _playbackSession.PlayLive(item.Track, liveOffset);
            if (IsPrismRadioTrack(item.Track))
            {
                HandleSynchronousPrismLoadErrorIfAny(item);
            }
            else if (_providers is not null && IsAudiusTrack(item.Track))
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

        if (_hotSwapPinnedTrack is not null)
        {
            return;
        }

        if (_pendingSeekTrackId == item.Track.Id && _playbackSession.IsLoading)
        {
            _pendingSeekSeconds = ClampLiveOffset(
                PlaybackOffsetSeconds,
                playbackTrack?.DurationSeconds ?? item.Track.DurationSeconds);
        }

        if (!_playbackSession.IsLoading
            && Math.Abs(_playbackSession.PositionSeconds - PlaybackOffsetSeconds) >= 1.4)
        {
            _playbackSession.Seek(
                ClampLiveOffset(
                    PlaybackOffsetSeconds,
                    playbackTrack?.DurationSeconds ?? item.Track.DurationSeconds));
        }
    }

    private void HandlePlaybackStateChanged()
    {
        if (_playbackSession.IsPlaying
            && !_playbackSession.IsLoading
            && string.IsNullOrWhiteSpace(_playbackSession.Error))
        {
            if (IsAudiusTrack(_playbackSession.CurrentTrack))
            {
                _audiusCooldown.RecordSuccess(AudiusHost);
            }

            if (CurrentTrack is not null
                && string.Equals(_failedCurrentSlotTrackId, CurrentTrack.Track.Id, StringComparison.Ordinal))
            {
                _failedCurrentSlotTrackId = null;
                _failedSlotTrackIds.Remove(CurrentTrack.Track.Id);
            }

            ClearRadioSessionError();
            CancelFallback();
            ScheduleNextTrackPrewarmIfNeeded();
        }
        else if (IsSessionActive
            && !IsPaused
            && !_playbackSession.IsLoading
            && !string.IsNullOrWhiteSpace(_playbackSession.Error))
        {
            if (_hotSwapPinnedTrack is not null
                && string.Equals(_hotSwapPinnedTrack.Track.Id, _playbackSession.CurrentTrack?.Id, StringComparison.Ordinal))
            {
                ReportFailedPlaybackSource(_playbackSession.CurrentTrack);
                _failedSlotTrackIds.Add(_hotSwapPinnedTrack.Track.Id);
                _hotSwapPinnedTrack = null;
                _lastDispatchedTrackId = null;
                RefreshState();
                return;
            }

            if (CurrentTrack is { } activePrismItem
                && IsPrismRadioTrack(activePrismItem.Track)
                && string.Equals(activePrismItem.Track.Id, _playbackSession.CurrentTrack?.Id, StringComparison.Ordinal))
            {
                var failedTrack = _playbackSession.CurrentTrack!;
                ReportFailedPlaybackSource(failedTrack);

                // If a local cached file failed to open, attempt one fresh network resolution before marking the slot failed.
                if (IsFilePlaybackUrl(failedTrack.PlaybackUrl)
                    && _providers is not null
                    && !string.Equals(_retriedNetworkAfterCacheFailureTrackId, activePrismItem.Track.Id, StringComparison.Ordinal))
                {
                    _retriedNetworkAfterCacheFailureTrackId = activePrismItem.Track.Id;
                    StartPrismRadioResolution(activePrismItem);
                }
                else
                {
                    HandlePrismTrackFailure(activePrismItem);
                }
            }
            else if (IsAudiusTrack(_playbackSession.CurrentTrack))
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
        }
        else if (_hotSwapPinnedTrack is not null
            && IsSessionActive
            && !IsPaused
            && !_playbackSession.IsLoading
            && !_playbackSession.IsPlaying
            && string.IsNullOrWhiteSpace(_playbackSession.Error)
            && string.Equals(_playbackSession.CurrentTrack?.Id, _hotSwapPinnedTrack.Track.Id, StringComparison.Ordinal)
            && _playbackSession.DurationSeconds > 0
            && _playbackSession.PositionSeconds >= _playbackSession.DurationSeconds - 0.5)
        {
            // Pinned pre-hot-swap track reached natural playback EOF; transition seamlessly to the new catalog.
            _hotSwapPinnedTrack = null;
            _lastDispatchedTrackId = null;
            RefreshState();
            return;
        }

        ApplyPendingSeek();
        RefreshLiveProgress();
        SyncVolumeFromPlaybackService();
        RefreshAudioQuality();
        OnPropertyChanged(nameof(IsSessionActive));
        OnPropertyChanged(nameof(IsSessionBuffering));
        OnPropertyChanged(nameof(SessionError));
        OnPropertyChanged(nameof(HasSessionError));
        OnPropertyChanged(nameof(ShowConnectingIndicator));
        NotifyPresentationStateChanged();
    }

    private void ReportFailedPlaybackSource(TrackModel? failedTrack)
    {
        if (failedTrack is null)
        {
            return;
        }

        if (_providers is OnlineProviderService onlineService)
        {
            onlineService.ReportPlaybackFailure(failedTrack);
        }

        if (!string.IsNullOrWhiteSpace(failedTrack.PlaybackUrl)
            && !IsFilePlaybackUrl(failedTrack.PlaybackUrl))
        {
            _providers?.InvalidatePlaybackUrl(failedTrack.PlaybackUrl);
        }
    }

    private void HandleVolumeServiceStateChanged()
    {
        SyncVolumeFromPlaybackService();
        RefreshAudioQuality();
    }

    private void SyncVolumeFromPlaybackService()
    {
        if (_volumePlaybackService is null)
        {
            return;
        }

        var latest = Math.Clamp(_volumePlaybackService.Volume, 0d, 1d);
        if (Math.Abs(_observedVolume - latest) > 0.0001)
        {
            _observedVolume = latest;
            OnPropertyChanged(nameof(Volume));
            OnPropertyChanged(nameof(VolumeGlyph));
        }
    }

    private void RefreshAudioQuality()
    {
        if (CurrentTrack is null || HasSessionError)
        {
            HasAudioQualityBadge = false;
            AudioQualityBadgeLabel = string.Empty;
            AudioQualityDetailText = string.Empty;
            AudioQualityIconKind = string.Empty;
            return;
        }

        var activeTrack = _playbackSession.IsActive
            && _playbackSession.CurrentTrack is { } playing
            && string.Equals(playing.Id, CurrentTrack.Track.Id, StringComparison.Ordinal)
                ? playing
                : CurrentTrack.Track;
        var streamQuality = IsSessionActive ? _volumePlaybackService?.CurrentAudioQuality : null;
        var display = AudioQualityClassifier.Classify(streamQuality, activeTrack, ResolveLanguage());
        HasAudioQualityBadge = display.HasBadge;
        AudioQualityBadgeLabel = display.HasBadge ? display.BadgeLabel : string.Empty;
        AudioQualityDetailText = display.HasBadge ? display.DetailText : string.Empty;
        AudioQualityIconKind = display.HasBadge ? display.IconKind : string.Empty;
    }

    private void HandleSettingsChanged(object? sender, EventArgs e)
    {
        var language = ResolveLanguage();
        if (string.Equals(_displayLanguage, language, StringComparison.Ordinal))
        {
            return;
        }

        _displayLanguage = language;
        RefreshChannelPresentation(SelectedChannelId, _hitsService.Current.ChannelName, _hitsService.Current.ChannelTagline);
        RefreshTodayDateLabel();
        RefreshAudioQuality();
        if (_failedCurrentSlotTrackId is not null)
        {
            SetRadioSessionError(FormatNoPlayableSourceMessage(_displayLanguage));
        }
    }

    private void HandleCoverServiceCoverChanged(object? sender, CoverChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.CoverPath))
        {
            return;
        }

        var matchedCurrent = CurrentTrack is not null
            && (string.Equals(CurrentTrack.Track.Id, e.TrackId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(CurrentTrack.Track.Path, e.TrackPath, StringComparison.OrdinalIgnoreCase)
                || TrackCoverIdentity.Matches(CurrentTrack.Track.Title, CurrentTrack.Track.Artist, e.Title, e.Artist));
        if (matchedCurrent)
        {
            OnPropertyChanged(nameof(CurrentCoverPath));
        }

        foreach (var item in UpcomingTracks)
        {
            if (string.Equals(item.TrackId, e.TrackId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Track.Path, e.TrackPath, StringComparison.OrdinalIgnoreCase)
                || TrackCoverIdentity.Matches(item.Title, item.Artist, e.Title, e.Artist))
            {
                item.CoverPath = e.CoverPath;
            }
        }
    }

    private void RefreshChannelPresentation(
        string channelId,
        string? snapshotChannelName,
        string? snapshotChannelTagline)
    {
        var language = ResolveLanguage();
        _displayLanguage = language;
        SelectedChannelId = channelId;

        var definitions = _hitsService.Channels.Count > 0
            ? _hitsService.Channels
            : PrismRadioCatalogEngine.Default.Channels;

        var idsMatch = Channels.Count == definitions.Count;
        if (idsMatch)
        {
            for (var i = 0; i < definitions.Count; i++)
            {
                if (!string.Equals(Channels[i].Id, definitions[i].Id, StringComparison.Ordinal))
                {
                    idsMatch = false;
                    break;
                }
            }
        }

        if (idsMatch)
        {
            for (var i = 0; i < definitions.Count; i++)
            {
                var def = definitions[i];
                var item = Channels[i];
                item.Name = def.GetLocalizedName(language);
                item.Tagline = def.GetLocalizedTagline(language);
                item.IsSelected = string.Equals(def.Id, channelId, StringComparison.Ordinal);
            }
        }
        else
        {
            Channels.Clear();
            foreach (var def in definitions)
            {
                Channels.Add(new HitsChannelItemViewModel(
                    def.Id,
                    def.GetLocalizedName(language),
                    def.GetLocalizedTagline(language),
                    string.Equals(def.Id, channelId, StringComparison.Ordinal),
                    def.UsesDayparts));
            }
        }

        var activeChannel = definitions.FirstOrDefault(c => string.Equals(c.Id, channelId, StringComparison.Ordinal));
        ChannelName = activeChannel is not null
            ? activeChannel.GetLocalizedName(language)
            : !string.IsNullOrWhiteSpace(snapshotChannelName)
                ? snapshotChannelName!
                : "HITS";
        ChannelTagline = activeChannel is not null
            ? activeChannel.GetLocalizedTagline(language)
            : snapshotChannelTagline ?? string.Empty;

        var usesDayparts = activeChannel?.UsesDayparts
            ?? string.Equals(channelId, PrismRadioCatalogEngine.DefaultChannelId, StringComparison.Ordinal);
        DaypartLabel = usesDayparts
            ? FormatDaypartLabel(_daypartKey, language)
            : string.Empty;
    }

    private void RefreshTodayDateLabel()
    {
        TodayDateLabel = FormatTodayDateLabel(EditionDate, GetEffectiveUtcNow(), ResolveLanguage());
    }

    private void RefreshUpcomingTracks(
        IReadOnlyList<HitsScheduleItemModel> schedule,
        HitsScheduleItemModel? activeItem,
        IReadOnlyList<HitsScheduleItemModel>? precomputedUpcoming = null)
    {
        var projected = precomputedUpcoming
            ?? ProjectUpcomingScheduleItems(schedule, activeItem, GetEffectiveUtcNow(), MaxUpcomingTracks);

        var sameSequence = UpcomingTracks.Count == projected.Count;
        if (sameSequence)
        {
            for (var i = 0; i < projected.Count; i++)
            {
                if (!string.Equals(UpcomingTracks[i].TrackId, projected[i].Track.Id, StringComparison.Ordinal))
                {
                    sameSequence = false;
                    break;
                }
            }
        }

        if (sameSequence)
        {
            var hasRetryableMissingCover = false;
            for (var i = 0; i < projected.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(UpcomingTracks[i].CoverPath))
                {
                    var knownCover = ResolveKnownCoverPath(projected[i].Track);
                    if (!string.IsNullOrWhiteSpace(knownCover))
                    {
                        UpcomingTracks[i].CoverPath = knownCover;
                    }
                    else if (i < PriorityUpcomingCoverCount && CanAttemptCoverLookup(projected[i].Track))
                    {
                        hasRetryableMissingCover = true;
                    }
                }
            }

            if (hasRetryableMissingCover && !HasActiveUpcomingCoversBatch())
            {
                ScheduleUpcomingCoversIfNeeded();
            }

            return;
        }

        UpcomingTracks.Clear();
        foreach (var item in projected)
        {
            var beijingAirTime = item.StartAt
                .ToOffset(PrismRadioCatalogEngine.BeijingOffset)
                .ToString("HH:mm", CultureInfo.InvariantCulture);
            UpcomingTracks.Add(new HitsUpcomingItemViewModel(
                item.Slot,
                item.Track.Id,
                beijingAirTime,
                item.Track.Title,
                item.Track.Artist,
                item.Track.Album,
                item.Track.Duration,
                ResolveKnownCoverPath(item.Track),
                item.StartAt,
                item.EndAt,
                item.Track));
        }

        OnPropertyChanged(nameof(HasUpcomingTracks));
        ScheduleUpcomingCoversIfNeeded();
    }

    private void RefreshLiveProgress()
    {
        if (CurrentTrack is null)
        {
            TotalDurationSeconds = 0;
            ElapsedSeconds = 0;
            return;
        }

        var sessionMatchesCurrent = _playbackSession.IsActive
            && _playbackSession.CurrentTrack is { } playing
            && string.Equals(playing.Id, CurrentTrack.Track.Id, StringComparison.Ordinal);

        var duration = sessionMatchesCurrent && _playbackSession.DurationSeconds > 0
            ? _playbackSession.DurationSeconds
            : CurrentTrack.Track.DurationSeconds > 0
                ? CurrentTrack.Track.DurationSeconds
                : Math.Max(0d, (CurrentTrack.EndAt - CurrentTrack.StartAt).TotalSeconds);

        double elapsed;
        if (sessionMatchesCurrent
            && !IsPaused
            && _playbackSession.IsPlaying
            && !_playbackSession.IsLoading
            && Math.Abs(_playbackSession.PositionSeconds - PlaybackOffsetSeconds) < 2.0)
        {
            elapsed = Math.Max(0d, _playbackSession.PositionSeconds);
        }
        else
        {
            elapsed = Math.Max(0d, PlaybackOffsetSeconds);
        }

        if (duration > 0)
        {
            elapsed = Math.Clamp(elapsed, 0d, duration);
        }

        TotalDurationSeconds = duration;
        ElapsedSeconds = elapsed;
    }

    private void RefreshFavoriteState()
    {
        OnPropertyChanged(nameof(CanFavoriteCurrentTrack));
        OnPropertyChanged(nameof(IsCurrentTrackFavorite));
        OnPropertyChanged(nameof(CurrentFavoriteGlyph));
        ToggleCurrentFavoriteCommand.NotifyCanExecuteChanged();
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
        OnPropertyChanged(nameof(IsLivePlaying));
        OnPropertyChanged(nameof(ShowLiveDot));
        OnPropertyChanged(nameof(IsConnecting));
        OnPropertyChanged(nameof(IsSessionBuffering));
        OnPropertyChanged(nameof(ShowConnectingIndicator));
        OnPropertyChanged(nameof(SessionError));
        OnPropertyChanged(nameof(HasSessionError));
        OnPropertyChanged(nameof(CanToggleLivePlayback));
        OnPropertyChanged(nameof(CanRetryCurrentTrack));
        OnPropertyChanged(nameof(BroadcastStateLabel));
        OnPropertyChanged(nameof(CoverHintGlyph));
        OnPropertyChanged(nameof(CoverAutomationName));
        ToggleLivePlaybackCommand.NotifyCanExecuteChanged();
        RetryCurrentTrackCommand.NotifyCanExecuteChanged();
    }

    private bool IsTrackActivelyBoundToSession(HitsScheduleItemModel item) =>
        (string.Equals(_playbackSession.CurrentTrack?.Id, item.Track.Id, StringComparison.Ordinal)
            && string.IsNullOrWhiteSpace(_playbackSession.Error)
            && (_playbackSession.IsPlaying || _playbackSession.IsLoading))
        || (HasActiveFallback() && string.Equals(_resolvingTrackId, item.Track.Id, StringComparison.Ordinal));

    private static List<HitsScheduleItemModel> ProjectHotSwapUpcomingItems(
        IReadOnlyList<HitsScheduleItemModel> schedule,
        HitsScheduleItemModel pinnedTrack,
        HitsScheduleItemModel? fallbackNextTrack,
        DateTimeOffset referenceUtc,
        int limit)
    {
        var result = new List<HitsScheduleItemModel>(Math.Min(limit, schedule.Count));
        if (limit <= 0)
        {
            return result;
        }

        // Project tracks from the newly hot-swapped catalog that will actually air after
        // the currently playing track reaches its natural EndAt boundary.
        foreach (var item in schedule)
        {
            if (result.Count >= limit)
            {
                break;
            }

            if (string.Equals(item.Track.Id, pinnedTrack.Track.Id, StringComparison.Ordinal))
            {
                continue;
            }

            if (item.EndAt > pinnedTrack.EndAt)
            {
                result.Add(item);
            }
        }

        if (result.Count == 0 && fallbackNextTrack is not null
            && !string.Equals(fallbackNextTrack.Track.Id, pinnedTrack.Track.Id, StringComparison.Ordinal)
            && fallbackNextTrack.EndAt > referenceUtc)
        {
            result.Add(fallbackNextTrack);
        }

        return result;
    }

    private void InvokeOnUiContext(Action action)
    {
        if (_uiDispatcher is not null)
        {
            if (_uiDispatcher.HasThreadAccess)
            {
                action();
            }
            else
            {
                _uiDispatcher.Enqueue(action);
            }

            return;
        }

        if (_uiContext is not null)
        {
            var current = SynchronizationContext.Current;
            if (current is null || current.GetType() != _uiContext.GetType())
            {
                _uiContext.Post(_ => action(), null);
                return;
            }
        }

        action();
    }

    private static bool IsUiSynchronizationContext(SynchronizationContext context)
    {
        var typeName = context.GetType().FullName ?? string.Empty;
        return typeName.Contains("Avalonia", StringComparison.Ordinal)
            || typeName.Contains("Dispatcher", StringComparison.Ordinal)
            || typeName.Contains("WindowsForms", StringComparison.Ordinal);
    }

    private string ResolveLanguage() => _settingsService?.Current.Language ?? _displayLanguage;
}
