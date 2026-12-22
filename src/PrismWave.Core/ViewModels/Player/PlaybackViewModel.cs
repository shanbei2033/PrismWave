using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Settings;

namespace PrismWave_WinUI.ViewModels.Player;

public sealed partial class PlaybackViewModel : ObservableObject
{
    private static readonly Regex LyricsOffsetInputPattern = new(
        @"^[+-]?\d+(?:\.\d)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IPlaybackService _playbackService;
    private readonly IHitsPlaybackSession? _hitsPlaybackSession;
    private readonly ILyricsService _lyricsService;
    private readonly ICoverService? _coverService;
    private readonly ILibraryService? _libraryService;
    private readonly ISettingsService? _settingsService;
    private readonly IUiDispatcher? _dispatcher;
    private readonly INavidromeService? _navidromeService;
    private bool _isHitsSessionActive;
    private string _displayLanguage = "zh-CN";
    private TrackModel? _currentTrack;
    private bool _lookupIncomplete;
    private bool _manualLyrics;
    private bool _applyingLyrics;
    private int _lyricsRevision;
    private CancellationTokenSource? _lyricsCancellationSource;
    private int _autoCoverRevision;
    private CancellationTokenSource? _autoCoverCancellationSource;
    private string? _autoResolvedCoverTrackKey;
    private string? _autoResolvedCoverUrl;
    private string? _autoResolvedMetadataTrackKey;
    private string? _autoResolvedArtist;
    private string? _autoResolvedAlbum;
    private bool _isPlaying;
    private bool _isLoading;
    private bool _isLyricsLoading;
    private string _modeLabel = "列表循环";
    private string _modeGlyph = "\uE8EE";
    private double _volume = 0.78;
    private double _positionSeconds;
    private double _durationSeconds;
    private string? _error;
    private string? _currentCoverPath;
    private bool _hasAudioQualityBadge;
    private string _audioQualityBadgeLabel = string.Empty;
    private string _audioQualityDetailText = string.Empty;
    private string _audioQualityIconKind = string.Empty;
    private PlaybackStatus _status;
    private int _currentLyricIndex = -1;
    private string _lyricsSource = "local";
    private string _lyricsProvider = "local";
    private string _lyricsStatus = "No lyrics available";
    private double _lyricsOffsetSeconds;
    private bool _isManualScrolling;
    private int _selectedLyricIndex = -1;
    private bool _lyricsPresentationUpdatesActive;
    private double _lyricsPresentationPositionSeconds;
    private long _observedQueueRevision = long.MinValue;
    private bool _isQueueReorderActive;

    public PlaybackViewModel(
        IPlaybackService playbackService,
        ILyricsService lyricsService,
        ICoverService? coverService = null,
        ILibraryService? libraryService = null,
        ISettingsService? settingsService = null,
        IUiDispatcher? dispatcher = null,
        IHitsPlaybackSession? hitsPlaybackSession = null,
        INavidromeService? navidromeService = null)
    {
        _playbackService = playbackService;
        _hitsPlaybackSession = hitsPlaybackSession ?? playbackService as IHitsPlaybackSession;
        _lyricsService = lyricsService;
        _coverService = coverService;
        _libraryService = libraryService;
        _settingsService = settingsService;
        _dispatcher = dispatcher;
        _navidromeService = navidromeService;
        _displayLanguage = settingsService?.Current.Language ?? "zh-CN";
        if (_settingsService is not null)
        {
            _settingsService.SettingsChanged += SettingsService_SettingsChanged;
        }
        _playbackService.StateChanged += (_, _) => Refresh();
        if (_hitsPlaybackSession is not null)
        {
            _hitsPlaybackSession.StateChanged += (_, _) => Refresh();
        }
        if (_coverService is not null)
        {
            _coverService.CoverChanged += CoverService_CoverChanged;
        }

        if (_libraryService is not null)
        {
            _libraryService.LibraryChanged += LibraryService_LibraryChanged;
        }

        Refresh();
    }

    private void SettingsService_SettingsChanged(object? sender, EventArgs e)
    {
        void RefreshTitle()
        {
            OnPropertyChanged(nameof(LyricsEmptyMessage));
            var language = _settingsService?.Current.Language ?? "zh-CN";
            if (string.Equals(_displayLanguage, language, StringComparison.Ordinal))
            {
                return;
            }

            _displayLanguage = language;
            OnPropertyChanged(nameof(CurrentTitle));
            RefreshAudioQuality(IsHitsSessionActive);
        }

        if (_dispatcher is { HasThreadAccess: false })
        {
            _dispatcher.Enqueue(RefreshTitle);
        }
        else
        {
            RefreshTitle();
        }
    }

    public TrackModel? CurrentTrack
    {
        get => _currentTrack;
        private set
        {
            if (SetProperty(ref _currentTrack, value))
            {
                RefreshFavoriteState();
                NotifyLyricsEmptyStateChanged();
            }
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (SetProperty(ref _isPlaying, value))
            {
                OnPropertyChanged(nameof(ToggleGlyph));
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public bool IsLyricsLoading
    {
        get => _isLyricsLoading;
        private set
        {
            if (SetProperty(ref _isLyricsLoading, value))
            {
                NotifyLyricsEmptyStateChanged();
            }
        }
    }

    public string ModeLabel
    {
        get => _modeLabel;
        private set => SetProperty(ref _modeLabel, value);
    }

    public string ModeGlyph
    {
        get => _modeGlyph;
        private set => SetProperty(ref _modeGlyph, value);
    }

    public double Volume
    {
        get => _volume;
        private set
        {
            if (SetProperty(ref _volume, value))
            {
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

    public double PositionSeconds
    {
        get => _positionSeconds;
        private set
        {
            if (SetProperty(ref _positionSeconds, value))
            {
                OnPropertyChanged(nameof(PositionLabel));
            }
        }
    }

    public double DurationSeconds
    {
        get => _durationSeconds;
        private set
        {
            if (SetProperty(ref _durationSeconds, value))
            {
                OnPropertyChanged(nameof(DurationLabel));
                OnPropertyChanged(nameof(SeekMaximum));
                OnPropertyChanged(nameof(CanSeek));
            }
        }
    }

    public string? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public PlaybackStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusLabel));
            }
        }
    }

    public int CurrentLyricIndex
    {
        get => _currentLyricIndex;
        private set
        {
            if (SetProperty(ref _currentLyricIndex, value))
            {
                OnPropertyChanged(nameof(CurrentLyricText));
            }
        }
    }

    public LyricsTransitionKind CurrentLyricTransitionKind { get; private set; } = LyricsTransitionKind.Initial;

    public string LyricsSource
    {
        get => _lyricsSource;
        private set
        {
            if (SetProperty(ref _lyricsSource, value))
            {
                OnPropertyChanged(nameof(LyricsSourceLabel));
            }
        }
    }

    public string LyricsProvider
    {
        get => _lyricsProvider;
        private set => SetProperty(ref _lyricsProvider, value);
    }

    public string LyricsStatus
    {
        get => _lyricsStatus;
        private set => SetProperty(ref _lyricsStatus, value);
    }

    public double LyricsOffsetSeconds
    {
        get => _lyricsOffsetSeconds;
        private set
        {
            if (SetProperty(ref _lyricsOffsetSeconds, value))
            {
                OnPropertyChanged(nameof(LyricsOffsetLabel));
            }
        }
    }

    public bool IsManualScrolling
    {
        get => _isManualScrolling;
        private set => SetProperty(ref _isManualScrolling, value);
    }

    public int SelectedLyricIndex
    {
        get => _selectedLyricIndex;
        private set => SetProperty(ref _selectedLyricIndex, value);
    }

    public ObservableCollection<TrackModel> Queue { get; } = new();
    public ObservableCollection<PlaybackQueueItemViewModel> QueueItems { get; } = new();
    public ObservableCollection<LyricLineDisplayModel> Lyrics { get; } = new();

    public string CurrentTitle => CurrentTrack?.Title ?? SettingsText.For(_displayLanguage).NoTrackSelected;
    public string CurrentArtist => CurrentTrack?.Artist ?? "--";
    public string CurrentAlbum => CurrentTrack?.Album ?? string.Empty;
    public string CurrentSubtitle => CurrentTrack is null ? "--" : $"{CurrentTrack.Artist} - {CurrentTrack.Album}";
    public string? CurrentTrackSourceLabel => ResolveCurrentTrackSourceLabel();
    public string? CurrentCoverPath => _currentCoverPath;
    public bool CanFavoriteCurrentTrack => _libraryService is not null &&
                                           CurrentTrack is not null &&
                                           (CurrentTrack.IsRemote || !string.IsNullOrWhiteSpace(CurrentTrack.Path));
    public string CurrentFavoriteGlyph => IsCurrentTrackFavorite ? "\uEB52" : "\uEB51";
    public bool HasTrack => CurrentTrack is not null;
    public bool HasQueue => QueueItems.Count > 0;
    public string QueueCountLabel => $"{QueueItems.Count} 首";
    public bool HasLyrics => Lyrics.Count > 0;
    public bool ShowLyricsEmptyState => !IsLyricsLoading && Lyrics.Count == 0;
    public bool LyricsOnlineDisabled => _settingsService?.Current is { OnlineModeEnabled: false } or { ExperimentalFeaturesEnabled: false };
    public string LyricsEmptyMessage => CurrentTrack is null
        ? "选择一首歌曲后显示歌词"
        : LyricsOnlineDisabled ? "已关闭在线模式，暂无可用的本地歌词"
        : _lookupIncomplete ? "歌词源暂不可用，请稍后重试" : "暂未找到歌词";
    public bool IsHitsSessionActive
    {
        get => _isHitsSessionActive;
        private set
        {
            if (SetProperty(ref _isHitsSessionActive, value))
            {
                OnPropertyChanged(nameof(ShowPlaybackModeButton));
                OnPropertyChanged(nameof(CanSeek));
                OnPropertyChanged(nameof(CanSeekLyrics));
            }
        }
    }

    public bool ShowPlaybackModeButton => !IsHitsSessionActive;
    public bool CanSeekLyrics => !IsHitsSessionActive;

    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public string ToggleGlyph => IsPlaying ? "\uE769" : "\uE768";
    public double SeekMaximum => double.IsFinite(DurationSeconds) && DurationSeconds > 0 ? DurationSeconds : 1d;
    public bool CanSeek => !IsHitsSessionActive && HasTrack && double.IsFinite(DurationSeconds) && DurationSeconds > 0;
    public string PositionLabel => FormatTime(PositionSeconds);
    public string DurationLabel => DurationSeconds > 0 ? FormatTime(DurationSeconds) : CurrentTrack?.Duration ?? "--:--";
    public string StatusLabel => Status switch
    {
        PlaybackStatus.Resolving => "正在解析音源",
        PlaybackStatus.Buffering => "正在缓冲",
        PlaybackStatus.Failed => Error ?? "无法播放",
        _ => string.Empty
    };
    public string CurrentLyricText => CurrentLyricIndex >= 0 && CurrentLyricIndex < Lyrics.Count
        ? Lyrics[CurrentLyricIndex].Text
        : string.Empty;
    public string LyricsSourceLabel => LyricsSource == "online" ? "Online" : "Local";
    public string LyricsOffsetLabel => Math.Abs(LyricsOffsetSeconds) < 0.001
        ? "0.0 s"
        : $"{LyricsOffsetSeconds:+0.0;-0.0} s";
    public double EffectiveLyricsPositionSeconds => Math.Max(0, PositionSeconds - LyricsOffsetSeconds);

    [RelayCommand]
    private void TogglePlayPause()
    {
        if (IsHitsSessionActive && _hitsPlaybackSession is not null)
        {
            if (_hitsPlaybackSession.IsPlaying) _hitsPlaybackSession.Pause();
            else _hitsPlaybackSession.Resume();
            return;
        }

        _playbackService.TogglePlayPause();
    }

    [RelayCommand]
    private void Previous()
    {
        _playbackService.Previous();
    }

    [RelayCommand]
    private void Next()
    {
        _playbackService.Next();
    }

    [RelayCommand]
    private void CycleMode()
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        _playbackService.CycleMode();
    }

    [RelayCommand(CanExecute = nameof(CanToggleCurrentFavorite))]
    private async Task ToggleCurrentFavoriteAsync()
    {
        if (_libraryService is null || CurrentTrack is null || !CanFavoriteCurrentTrack)
        {
            return;
        }

        await _libraryService.ToggleFavoriteAsync(CurrentTrack);
        RefreshFavoriteState();
    }

    [RelayCommand]
    private void RemoveFromQueue(TrackModel track)
    {
        _playbackService.RemoveFromQueue(track);
    }

    [RelayCommand]
    private void PlayQueueTrack(TrackModel track)
    {
        _playbackService.PlayFromQueue(track);
    }

    public void RemoveQueueItem(PlaybackQueueItemViewModel item)
    {
        var index = QueueItems.IndexOf(item);
        if (index >= 0) _playbackService.RemoveQueueItemAt(index);
    }

    public void PlayQueueItem(PlaybackQueueItemViewModel item)
    {
        var index = QueueItems.IndexOf(item);
        if (index >= 0) _playbackService.PlayQueueItemAt(index);
    }

    [RelayCommand]
    private void ClearQueue()
    {
        _playbackService.ClearQueue();
    }

    [RelayCommand]
    private Task ToggleLyricsSourceAsync() => ChangeLyricsSourceAsync(LyricsSource == "local" ? "online" : "local", false);

    [RelayCommand]
    private Task ReloadOnlineLyricsAsync() => ChangeLyricsSourceAsync("online", true);

    private async Task ChangeLyricsSourceAsync(string source, bool refresh)
    {
        if (CurrentTrack is not { } track) return;
        var revision = ++_lyricsRevision;
        var loaded = await LoadLyricsAsync(track, revision, source, refresh, preserveExistingOnEmpty: true);
        if (revision != _lyricsRevision || !IsCurrent(track)) return;
        if (loaded) await _lyricsService.SetPreferredSourceAsync(track, source);
        else LyricsStatus = $"No {source} lyrics available";
    }

    internal bool IsCurrent(TrackModel track) => CurrentTrack?.Id == track.Id && CurrentTrack.Path == track.Path;

    [RelayCommand]
    private Task IncreaseLyricsOffsetAsync()
    {
        return SetLyricsOffsetAsync(LyricsOffsetSeconds + 0.2);
    }

    [RelayCommand]
    private Task DecreaseLyricsOffsetAsync()
    {
        return SetLyricsOffsetAsync(LyricsOffsetSeconds - 0.2);
    }

    [RelayCommand]
    private Task ResetLyricsOffsetAsync()
    {
        return SetLyricsOffsetAsync(0);
    }

    public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        return CurrentTrack is null
            ? Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>(Array.Empty<LyricsSearchResultModel>())
            : _lyricsService.SearchOnlineLyricsAsync(CurrentTrack, query, cancellationToken);
    }

    public async Task<bool> ApplyLyricsSearchResultAsync(
        LyricsSearchResultModel result,
        CancellationToken cancellationToken = default)
    {
        var track = CurrentTrack;
        if (track is null)
        {
            return false;
        }

        var revision = ++_lyricsRevision;
        _lyricsCancellationSource?.Cancel();
        _lyricsCancellationSource?.Dispose();
        var operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _lyricsCancellationSource = operationCancellation;
        IsLyricsLoading = true;
        _applyingLyrics = true;
        var previousStatus = LyricsStatus;
        var applied = false;
        LyricsStatus = $"Loading {result.Provider} lyrics...";
        try
        {
            var document = await _lyricsService.LoadSearchResultAsync(
                track,
                result,
                operationCancellation.Token);
            if (revision != _lyricsRevision || !IsCurrent(track) || operationCancellation.IsCancellationRequested || document.IsEmpty)
            {
                return false;
            }

            ApplyLyricsDocument(document);
            _manualLyrics = true;
            applied = true;
            return true;
        }
        catch (OperationCanceledException) when (operationCancellation.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error)
        {
            StartupLog.Write($"lyrics.selection.failed: {error.GetType().Name}");
            return false;
        }
        finally
        {
            if (revision == _lyricsRevision)
            {
                _applyingLyrics = false;
                if (!applied) LyricsStatus = previousStatus;
                IsLyricsLoading = false;
            }
        }
    }

    public void PersistQueueOrder()
    {
        CompleteQueueReorder();
    }

    public void BeginQueueReorder()
    {
        _isQueueReorderActive = true;
    }

    public void CompleteQueueReorder()
    {
        _isQueueReorderActive = false;
        if (_observedQueueRevision != _playbackService.QueueRevision)
        {
            // A resolution or an external queue edit landed during the drag.
            // Rebase the drop on the live records only if the same rows remain.
            var current = _playbackService.Queue;
            if (Queue.Select(t => t.Id).SequenceEqual(current.Select(t => t.Id)))
            {
                var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
                var latest = new Dictionary<string, TrackModel>(StringComparer.Ordinal);
                foreach (var track in current)
                {
                    var occurrence = occurrences.GetValueOrDefault(track.Id);
                    occurrences[track.Id] = occurrence + 1;
                    latest[$"{track.Id}\u001f{occurrence}"] = track;
                }
                _playbackService.ReorderQueue(QueueItems.Select(item => latest[item.EntryId]).ToArray());
            }
            Refresh();
            return;
        }
        _playbackService.ReorderQueue(QueueItems.Select(item => item.Track).ToArray());
    }

    public void SetVolume(double value)
    {
        _playbackService.SetVolume(value);
    }

    public void Seek(double seconds)
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        var position = Math.Max(0, seconds);
        _playbackService.Seek(position);
        PositionSeconds = position;
        _lyricsPresentationPositionSeconds = position;
        UpdateCurrentLyric(
            Math.Max(0, position - LyricsOffsetSeconds),
            LyricsTransitionKind.Rapid);
    }

    public void BeginManualLyricsBrowse()
    {
        if (IsManualScrolling)
        {
            return;
        }

        IsManualScrolling = true;
        SelectedLyricIndex = -1;
        foreach (var line in Lyrics)
        {
            line.IsManualBrowsing = true;
        }
    }

    public void EndManualLyricsBrowse(
        LyricsTransitionKind transitionKind = LyricsTransitionKind.Natural)
    {
        IsManualScrolling = false;
        SelectedLyricIndex = -1;
        foreach (var line in Lyrics)
        {
            line.TransitionKind = transitionKind;
            line.IsManualBrowsing = false;
        }
    }

    public void SeekToLyric(int index)
    {
        if (IsHitsSessionActive || index < 0 || index >= Lyrics.Count)
        {
            return;
        }

        SelectedLyricIndex = index;
        var playbackPosition = Math.Max(0, Lyrics[index].TimeSeconds + LyricsOffsetSeconds);
        _playbackService.Seek(playbackPosition);
        PositionSeconds = playbackPosition;
        _lyricsPresentationPositionSeconds = playbackPosition;
        EndManualLyricsBrowse(LyricsTransitionKind.Rapid);
        UpdateCurrentLyric(
            Math.Max(0, playbackPosition - LyricsOffsetSeconds),
            LyricsTransitionKind.Rapid);
    }

    public void UpdateLyricsPresentationPosition(double positionSeconds)
    {
        _lyricsPresentationPositionSeconds = Math.Max(0, positionSeconds);
        UpdateCurrentLyric(
            Math.Max(0, _lyricsPresentationPositionSeconds - LyricsOffsetSeconds),
            LyricsTransitionKind.Natural);
    }

    public void BeginLyricsPresentationUpdates()
    {
        _lyricsPresentationUpdatesActive = true;
        _lyricsPresentationPositionSeconds = PositionSeconds;
        UpdateCurrentLyric(
            Math.Max(0, _lyricsPresentationPositionSeconds - LyricsOffsetSeconds),
            LyricsTransitionKind.Initial);
    }

    public void EndLyricsPresentationUpdates()
    {
        _lyricsPresentationUpdatesActive = false;
        UpdateCurrentLyric(null, LyricsTransitionKind.Rapid);
    }

    public async Task<bool> ApplyLyricsOffsetAsync(string input)
    {
        var normalized = input.Trim();
        if (CurrentTrack is null
            || !LyricsOffsetInputPattern.IsMatch(normalized)
            || !double.TryParse(
                normalized,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var value))
        {
            return false;
        }

        await SetLyricsOffsetAsync(value);
        return true;
    }

    private async Task SetLyricsOffsetAsync(double value)
    {
        if (CurrentTrack is null)
        {
            return;
        }

        await _lyricsService.SetOffsetSecondsAsync(CurrentTrack, value);
        LyricsOffsetSeconds = _lyricsService.GetOffsetSeconds(CurrentTrack);
        UpdateCurrentLyric(
            _lyricsPresentationUpdatesActive
                ? Math.Max(0, _lyricsPresentationPositionSeconds - LyricsOffsetSeconds)
                : null,
            LyricsTransitionKind.Rapid);
    }

    private void Refresh()
    {
        var hitsActive = _hitsPlaybackSession?.IsActive == true;
        IsHitsSessionActive = hitsActive;
        var previous = CurrentTrack;
        var incoming = hitsActive
            ? _hitsPlaybackSession!.CurrentTrack ?? _playbackService.CurrentTrack
            : _playbackService.CurrentTrack;
        if (incoming is not null
            && string.Equals(_autoResolvedMetadataTrackKey, GetCoverTrackKey(incoming), StringComparison.OrdinalIgnoreCase))
        {
            var mergedArtist = ItunesCatalogService.IsPlaceholderMetadata(incoming.Artist)
                && !string.IsNullOrWhiteSpace(_autoResolvedArtist)
                    ? _autoResolvedArtist!
                    : incoming.Artist;
            var mergedAlbum = ItunesCatalogService.IsPlaceholderMetadata(incoming.Album)
                && !string.IsNullOrWhiteSpace(_autoResolvedAlbum)
                    ? _autoResolvedAlbum!
                    : incoming.Album;
            if (!string.Equals(mergedArtist, incoming.Artist, StringComparison.Ordinal)
                || !string.Equals(mergedAlbum, incoming.Album, StringComparison.Ordinal))
            {
                incoming = incoming with { Artist = mergedArtist, Album = mergedAlbum };
            }
        }
        CurrentTrack = incoming;
        var trackChanged = previous?.Id != CurrentTrack?.Id || previous?.Path != CurrentTrack?.Path;
        // Resolving playback may supply an exact provider ID after the first metadata-only request.
        var identityResolved = !_manualLyrics && !_applyingLyrics && CurrentTrack?.OnlineProviderTrackId is { Length: > 0 }
            && (previous?.Provider != CurrentTrack.Provider || previous.OnlineProviderTrackId != CurrentTrack.OnlineProviderTrackId);
        if (trackChanged || identityResolved)
        {
            LyricsOffsetSeconds = CurrentTrack is null ? 0 : _lyricsService.GetOffsetSeconds(CurrentTrack);
            LyricsSource = CurrentTrack is null ? "local" : _lyricsService.GetPreferredSource(CurrentTrack);
            _ = LoadLyricsAsync(CurrentTrack, ++_lyricsRevision);
        }

        IsPlaying = hitsActive ? _hitsPlaybackSession!.IsPlaying : _playbackService.IsPlaying;
        IsLoading = hitsActive ? _hitsPlaybackSession!.IsLoading : _playbackService.IsLoading;
        Status = hitsActive
            ? (_hitsPlaybackSession!.IsLoading
                ? PlaybackStatus.Buffering
                : !string.IsNullOrWhiteSpace(_hitsPlaybackSession.Error)
                    ? PlaybackStatus.Failed
                    : _hitsPlaybackSession.IsPlaying
                        ? PlaybackStatus.Playing
                        : PlaybackStatus.Paused)
            : _playbackService.Status;
        Volume = _playbackService.Volume;
        if (trackChanged)
        {
            _positionSeconds = double.NaN;
            _durationSeconds = double.NaN;
        }
        PositionSeconds = hitsActive
            ? (_hitsPlaybackSession!.PositionSeconds > 0
                ? _hitsPlaybackSession.PositionSeconds
                : Math.Max(0, _hitsPlaybackSession.CurrentTrack?.LiveStartSeconds ?? 0))
            : _playbackService.PositionSeconds;
        DurationSeconds = hitsActive
            ? (_hitsPlaybackSession!.DurationSeconds > 0
                ? _hitsPlaybackSession.DurationSeconds
                : _hitsPlaybackSession.CurrentTrack?.DurationSeconds ?? _playbackService.DurationSeconds)
            : _playbackService.DurationSeconds;
        Error = hitsActive ? _hitsPlaybackSession!.Error : _playbackService.Error;
        ModeLabel = _playbackService.Mode switch
        {
            PlaybackMode.Single => "单曲循环",
            PlaybackMode.Shuffle => "随机播放",
            _ => "列表循环"
        };
        ModeGlyph = _playbackService.Mode switch
        {
            PlaybackMode.Single => "\uE8ED",
            PlaybackMode.Shuffle => "\uE8B1",
            _ => "\uE8EE"
        };

        var queueRevision = _playbackService.QueueRevision;
        if (!_isQueueReorderActive && queueRevision != _observedQueueRevision)
        {
            SynchronizeQueueCollections(_playbackService.Queue);
            _observedQueueRevision = queueRevision;
        }

        RefreshQueueCurrentState();

        if (!_lyricsPresentationUpdatesActive || trackChanged)
        {
            if (trackChanged)
            {
                _lyricsPresentationPositionSeconds = PositionSeconds;
            }

            UpdateCurrentLyric(
                _lyricsPresentationUpdatesActive
                    ? Math.Max(0, _lyricsPresentationPositionSeconds - LyricsOffsetSeconds)
                    : null,
                trackChanged ? LyricsTransitionKind.Initial : LyricsTransitionKind.Natural);
        }
        if (trackChanged)
        {
            CancelAutomaticCoverLookup();
            _autoResolvedCoverTrackKey = null;
            _autoResolvedCoverUrl = null;
            _autoResolvedMetadataTrackKey = null;
            _autoResolvedArtist = null;
            _autoResolvedAlbum = null;
        }
        RefreshCurrentCoverPath();
        RefreshAudioQuality(hitsActive);
        if (trackChanged
            && CurrentTrack is { } activeTrack
            && _coverService is not null
            && (_settingsService?.Current.OnlineModeEnabled != false)
            && (string.IsNullOrWhiteSpace(_currentCoverPath)
                || ItunesCatalogService.IsPlaceholderMetadata(activeTrack.Artist)
                || ItunesCatalogService.IsPlaceholderMetadata(activeTrack.Album)))
        {
            _ = TryResolveAutomaticMetadataAsync(activeTrack, ++_autoCoverRevision);
        }
        OnPropertyChanged(nameof(HasQueue));
        OnPropertyChanged(nameof(QueueCountLabel));
        OnPropertyChanged(nameof(CurrentTitle));
        OnPropertyChanged(nameof(CurrentArtist));
        OnPropertyChanged(nameof(CurrentAlbum));
        OnPropertyChanged(nameof(CurrentSubtitle));
        OnPropertyChanged(nameof(CurrentTrackSourceLabel));
        OnPropertyChanged(nameof(HasTrack));
        OnPropertyChanged(nameof(CanSeek));
        OnPropertyChanged(nameof(ToggleGlyph));
        OnPropertyChanged(nameof(DurationLabel));
    }

    private void CoverService_CoverChanged(object? sender, CoverChangedEventArgs e)
    {
        for (var index = 0; index < Queue.Count; index++)
        {
            var queuedTrack = Queue[index];
            if (string.Equals(queuedTrack.Id, e.TrackId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(queuedTrack.Path, e.TrackPath, StringComparison.OrdinalIgnoreCase)
                || TrackCoverIdentity.Matches(
                    queuedTrack.Title,
                    queuedTrack.Artist,
                    e.Title,
                    e.Artist))
            {
                Queue[index] = queuedTrack with { CoverPath = e.CoverPath };
            }
        }

        foreach (var item in QueueItems)
        {
            var queuedTrack = item.Track;
            if (string.Equals(queuedTrack.Id, e.TrackId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(queuedTrack.Path, e.TrackPath, StringComparison.OrdinalIgnoreCase)
                || TrackCoverIdentity.Matches(
                    queuedTrack.Title,
                    queuedTrack.Artist,
                    e.Title,
                    e.Artist))
            {
                var updated = queuedTrack with { CoverPath = e.CoverPath };
                item.Update(updated, item.Position, e.CoverPath, item.IsCurrent);
            }
        }

        if (CurrentTrack is not null
            && (string.Equals(CurrentTrack.Id, e.TrackId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(CurrentTrack.Path, e.TrackPath, StringComparison.OrdinalIgnoreCase)
                || TrackCoverIdentity.Matches(
                    CurrentTrack.Title,
                    CurrentTrack.Artist,
                    e.Title,
                    e.Artist)))
        {
            CancelAutomaticCoverLookup();
            _autoResolvedCoverTrackKey = null;
            _autoResolvedCoverUrl = null;
            RefreshCurrentCoverPath();
        }
    }

    private void RefreshAudioQuality(bool hitsActive)
    {
        var streamQuality = !hitsActive || ReferenceEquals(_hitsPlaybackSession, _playbackService)
            ? _playbackService.CurrentAudioQuality
            : null;
        var display = CurrentTrack is null
            ? AudioQualityDisplay.Empty
            : AudioQualityClassifier.Classify(
                streamQuality,
                CurrentTrack,
                _displayLanguage);
        HasAudioQualityBadge = display.HasBadge;
        AudioQualityBadgeLabel = display.HasBadge ? display.BadgeLabel : string.Empty;
        AudioQualityDetailText = display.HasBadge ? display.DetailText : string.Empty;
        AudioQualityIconKind = display.HasBadge ? display.IconKind : string.Empty;
    }

    private void RefreshCurrentCoverPath()
    {
        string? next = null;
        if (CurrentTrack is not null)
        {
            next = _coverService?.ResolveCoverPath(CurrentTrack) ?? CurrentTrack.CoverPath;
            if (string.IsNullOrWhiteSpace(next)
                && string.Equals(_autoResolvedCoverTrackKey, GetCoverTrackKey(CurrentTrack), StringComparison.OrdinalIgnoreCase))
            {
                next = _autoResolvedCoverUrl;
            }
        }
        if (string.Equals(_currentCoverPath, next, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentCoverPath = next;
        OnPropertyChanged(nameof(CurrentCoverPath));
    }

    private void CancelAutomaticCoverLookup()
    {
        _autoCoverRevision++;
        var cts = _autoCoverCancellationSource;
        _autoCoverCancellationSource = null;
        CancelSafely(cts);
    }

    private static void CancelSafely(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task TryResolveAutomaticMetadataAsync(TrackModel track, int revision)
    {
        var cts = new CancellationTokenSource();
        var previous = _autoCoverCancellationSource;
        _autoCoverCancellationSource = cts;
        CancelSafely(previous);

        try
        {
            var metadata = await _coverService!.TryResolveAutomaticMetadataAsync(track, cts.Token);
            if (metadata is null
                && !cts.IsCancellationRequested
                && string.IsNullOrWhiteSpace(_coverService.ResolveCoverPath(track) ?? track.CoverPath))
            {
                var fallbackCoverUrl = await _coverService.TryResolveAutomaticCoverUrlAsync(track, cts.Token);
                if (!string.IsNullOrWhiteSpace(fallbackCoverUrl))
                {
                    metadata = new AutomaticTrackMetadata(fallbackCoverUrl, null, null);
                }
            }

            if (metadata is not { HasAny: true } || cts.IsCancellationRequested)
            {
                return;
            }

            void Apply()
            {
                if (revision != _autoCoverRevision || !IsCurrent(track) || CurrentTrack is null)
                {
                    return;
                }

                var trackKey = GetCoverTrackKey(CurrentTrack);

                // User-selected custom cover or native track artwork always takes precedence.
                var explicitCover = _coverService?.ResolveCoverPath(CurrentTrack) ?? CurrentTrack.CoverPath;
                if (string.IsNullOrWhiteSpace(explicitCover) && !string.IsNullOrWhiteSpace(metadata.CoverUrl))
                {
                    _autoResolvedCoverTrackKey = trackKey;
                    _autoResolvedCoverUrl = metadata.CoverUrl;
                    RefreshCurrentCoverPath();
                }

                var wasMissingArtist = ItunesCatalogService.IsPlaceholderMetadata(CurrentTrack.Artist);
                var nextArtist = wasMissingArtist && !string.IsNullOrWhiteSpace(metadata.Artist)
                    ? metadata.Artist!
                    : CurrentTrack.Artist;
                var nextAlbum = ItunesCatalogService.IsPlaceholderMetadata(CurrentTrack.Album) && !string.IsNullOrWhiteSpace(metadata.Album)
                    ? metadata.Album!
                    : CurrentTrack.Album;
                var artistEnriched = wasMissingArtist && !ItunesCatalogService.IsPlaceholderMetadata(nextArtist);

                if (!string.Equals(nextArtist, CurrentTrack.Artist, StringComparison.Ordinal)
                    || !string.Equals(nextAlbum, CurrentTrack.Album, StringComparison.Ordinal))
                {
                    _autoResolvedMetadataTrackKey = trackKey;
                    _autoResolvedArtist = nextArtist;
                    _autoResolvedAlbum = nextAlbum;
                    CurrentTrack = CurrentTrack with
                    {
                        Artist = nextArtist,
                        Album = nextAlbum
                    };
                    OnPropertyChanged(nameof(CurrentArtist));
                    OnPropertyChanged(nameof(CurrentAlbum));
                    OnPropertyChanged(nameof(CurrentSubtitle));
                }

                if (!string.IsNullOrWhiteSpace(CurrentTrack.Path))
                {
                    _libraryService?.ApplyEnrichedMetadata(
                        CurrentTrack.Path,
                        metadata.CoverUrl,
                        metadata.Artist,
                        metadata.Album);
                }

                if (artistEnriched && !_manualLyrics && !_applyingLyrics && !HasLyrics)
                {
                    _ = LoadLyricsAsync(CurrentTrack, ++_lyricsRevision);
                }
            }

            if (_dispatcher is { HasThreadAccess: false })
            {
                _dispatcher.Enqueue(Apply);
            }
            else
            {
                Apply();
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StartupLog.Write($"cover.auto.viewmodel-failed: {exception.GetType().Name}");
        }
        finally
        {
            if (ReferenceEquals(_autoCoverCancellationSource, cts))
            {
                _autoCoverCancellationSource = null;
            }

            cts.Dispose();
        }
    }

    private string? ResolveCurrentTrackSourceLabel()
    {
        if (CurrentTrack is null)
        {
            return null;
        }

        if (NavidromeTrackIdentity.IsNavidromeTrack(CurrentTrack))
        {
            if (_navidromeService is not null
                && NavidromeTrackIdentity.TryParseTrackPath(CurrentTrack.Path, out var serverId, out _))
            {
                var name = _navidromeService.GetServerDisplayName(serverId);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    return $"Navidrome · {name}";
                }
            }

            return "Navidrome";
        }

        return CurrentTrack.IsRemote ? CurrentTrack.Provider : "Local";
    }

    private static string GetCoverTrackKey(TrackModel track) =>
        !string.IsNullOrWhiteSpace(track.Path) ? track.Path : track.Id;

    private void SynchronizeQueueCollections(IReadOnlyList<TrackModel> desiredTracks)
    {
        SynchronizeTrackQueue(desiredTracks);

        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < desiredTracks.Count; index++)
        {
            var track = desiredTracks[index];
            var occurrence = occurrences.TryGetValue(track.Id, out var count) ? count : 0;
            occurrences[track.Id] = occurrence + 1;
            var entryId = $"{track.Id}\u001f{occurrence}";
            var existingIndex = FindQueueItemIndex(entryId, index);
            PlaybackQueueItemViewModel item;
            if (existingIndex < 0)
            {
                item = new PlaybackQueueItemViewModel(
                    entryId,
                    track,
                    index + 1,
                    ResolveQueueCoverPath(track),
                    IsCurrentTrack(track));
                QueueItems.Insert(index, item);
            }
            else
            {
                if (existingIndex != index)
                {
                    QueueItems.Move(existingIndex, index);
                }

                item = QueueItems[index];
                item.Update(
                    track,
                    index + 1,
                    ResolveQueueCoverPath(track),
                    IsCurrentTrack(track));
            }
        }

        while (QueueItems.Count > desiredTracks.Count)
        {
            QueueItems.RemoveAt(QueueItems.Count - 1);
        }
    }

    private void SynchronizeTrackQueue(IReadOnlyList<TrackModel> desiredTracks)
    {
        for (var index = 0; index < desiredTracks.Count; index++)
        {
            var desired = desiredTracks[index];
            var existingIndex = FindTrackIndex(desired.Id, index);
            if (existingIndex < 0)
            {
                Queue.Insert(index, desired);
                continue;
            }

            if (existingIndex != index)
            {
                Queue.Move(existingIndex, index);
            }

            if (!Equals(Queue[index], desired))
            {
                Queue[index] = desired;
            }
        }

        while (Queue.Count > desiredTracks.Count)
        {
            Queue.RemoveAt(Queue.Count - 1);
        }
    }

    private int FindQueueItemIndex(string entryId, int startIndex)
    {
        for (var index = startIndex; index < QueueItems.Count; index++)
        {
            if (string.Equals(QueueItems[index].EntryId, entryId, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private int FindTrackIndex(string trackId, int startIndex)
    {
        for (var index = startIndex; index < Queue.Count; index++)
        {
            if (string.Equals(Queue[index].Id, trackId, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private void RefreshQueueCurrentState()
    {
        var currentIndex = _playbackService.CurrentQueueIndex;
        for (var index = 0; index < QueueItems.Count; index++)
        {
            var item = QueueItems[index];
            item.Update(
                item.Track,
                index + 1,
                item.CoverPath,
                index == currentIndex);
        }
    }

    private string? ResolveQueueCoverPath(TrackModel track) =>
        _coverService?.ResolveCoverPath(track) ?? track.CoverPath;

    private bool IsCurrentTrack(TrackModel track) =>
        string.Equals(track.Id, CurrentTrack?.Id, StringComparison.Ordinal);

    private bool CanToggleCurrentFavorite()
    {
        return CanFavoriteCurrentTrack;
    }

    private bool IsCurrentTrackFavorite => CurrentTrack is not null &&
                                           _libraryService?.Favorites.Any(track =>
                                               string.Equals(
                                                   track.Path,
                                                   CurrentTrack.Path,
                                                   StringComparison.OrdinalIgnoreCase)) == true;

    private void LibraryService_LibraryChanged(object? sender, EventArgs e)
    {
        RefreshFavoriteState();
    }

    private void RefreshFavoriteState()
    {
        OnPropertyChanged(nameof(CanFavoriteCurrentTrack));
        OnPropertyChanged(nameof(CurrentFavoriteGlyph));
        ToggleCurrentFavoriteCommand.NotifyCanExecuteChanged();
    }

    private async Task<bool> LoadLyricsAsync(
        TrackModel? track,
        int revision,
        string? sourceOverride = null,
        bool forceOnline = false,
        bool preserveExistingOnEmpty = false)
    {
        _lyricsCancellationSource?.Cancel();
        _lyricsCancellationSource?.Dispose();
        _lyricsCancellationSource = new CancellationTokenSource();
        var cancellationToken = _lyricsCancellationSource.Token;
        _applyingLyrics = false;
        if (!preserveExistingOnEmpty)
        {
            _manualLyrics = false;
            _lookupIncomplete = false;
            LyricsProvider = "";
            Lyrics.Clear();
            CurrentLyricIndex = -1;
            OnPropertyChanged(nameof(HasLyrics));
            NotifyLyricsEmptyStateChanged();
        }

        if (track is null)
        {
            IsLyricsLoading = false;
            LyricsStatus = "No track selected";
            return false;
        }

        IsLyricsLoading = true;
        LyricsStatus = "Loading lyrics...";
        try
        {
            var document = await _lyricsService.LoadLyricsDocumentAsync(
                track,
                sourceOverride,
                forceOnline,
                cancellationToken);
            if (revision != _lyricsRevision || !IsCurrent(track) || cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            if (document.IsEmpty && preserveExistingOnEmpty)
            {
                return false;
            }

            ApplyLyricsDocument(document);
            if (!document.IsEmpty
                && !document.WordLookupAttempted
                && !document.HasTimedSegments
                && document.SelectionKind == LyricsSelectionKind.Auto
                && string.Equals(document.Source, "online", StringComparison.OrdinalIgnoreCase))
            {
                _ = TryUpgradeWordSyncedLyricsAsync(track, revision, cancellationToken);
            }

            return !document.IsEmpty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception)
        {
            if (revision == _lyricsRevision)
            {
                _lookupIncomplete = true;
                LyricsStatus = "歌词加载失败，请稍后重试";
                StartupLog.Write($"lyrics.load.failed: {exception.GetType().Name}");
            }

            return false;
        }
        finally
        {
            if (revision == _lyricsRevision)
            {
                IsLyricsLoading = false;
            }
        }
    }

    private async Task TryUpgradeWordSyncedLyricsAsync(
        TrackModel track,
        int revision,
        CancellationToken cancellationToken)
    {
        try
        {
            var upgraded = await _lyricsService.TryLoadWordSyncedLyricsDocumentAsync(
                track,
                cancellationToken);
            if (upgraded is null
                || upgraded.IsEmpty
                || !upgraded.HasTimedSegments
                || revision != _lyricsRevision
                || !IsCurrent(track) || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            ApplyLyricsDocument(upgraded);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StartupLog.Write($"lyrics.online.word-upgrade.failed: {exception.GetType().Name}");
        }
    }

    private void ApplyLyricsDocument(LyricsDocumentModel document)
    {
        Lyrics.Clear();
        CurrentLyricIndex = -1;
        _manualLyrics = document.SelectionKind == LyricsSelectionKind.Manual;
        _lookupIncomplete = document.LookupIncomplete;
        LyricsSource = document.Source;
        LyricsProvider = document.Provider;
        foreach (var line in document.Lines)
        {
            Lyrics.Add(new LyricLineDisplayModel(line));
        }

        LyricsStatus = document.IsEmpty
            ? LyricsEmptyMessage
            : $"{LyricsSourceLabel} · {document.Provider} · {document.Lines.Count} 行";
        if (document.EntryId != null)
        {
            LyricsStatus += $" · #{document.EntryId}";
            var authors = document.AuthorUsernames is { Count: > 0 } ? document.AuthorUsernames : document.AuthorIds;
            if (authors is { Count: > 0 }) LyricsStatus += $"\n贡献者：{string.Join("、", authors)}";
        }
        OnPropertyChanged(nameof(HasLyrics));
        NotifyLyricsEmptyStateChanged();
        UpdateCurrentLyric(
            _lyricsPresentationUpdatesActive
                ? Math.Max(0, _lyricsPresentationPositionSeconds - LyricsOffsetSeconds)
                : null,
            LyricsTransitionKind.Initial);
    }

    private void NotifyLyricsEmptyStateChanged()
    {
        OnPropertyChanged(nameof(ShowLyricsEmptyState));
        OnPropertyChanged(nameof(LyricsEmptyMessage));
    }

    private void UpdateCurrentLyric(
        double? presentationPositionSeconds = null,
        LyricsTransitionKind transitionKind = LyricsTransitionKind.Natural)
    {
        if (Lyrics.Count == 0)
        {
            CurrentLyricIndex = -1;
            return;
        }

        var effectivePosition = presentationPositionSeconds ?? EffectiveLyricsPositionSeconds;
        var nextIndex = LyricsTimeline.FindActiveIndex(Lyrics, effectivePosition);

        if (CurrentLyricIndex != nextIndex)
        {
            CurrentLyricTransitionKind = transitionKind;
            for (var index = 0; index < Lyrics.Count; index++)
            {
                var line = Lyrics[index];
                line.TransitionKind = transitionKind;
                line.IsCurrent = index == nextIndex;
                line.DistanceFromCurrent = Math.Abs(index - nextIndex);
                if (!line.IsCurrent)
                {
                    line.WordProgress = 0;
                }
            }

            CurrentLyricIndex = nextIndex;
        }

        Lyrics[nextIndex].WordProgress = Lyrics[nextIndex].Segments.Count > 0
            ? CalculateKaraokeProgress(Lyrics[nextIndex].Segments, effectivePosition)
            : CalculateFallbackLineProgress(nextIndex, effectivePosition);
    }

    private double CalculateFallbackLineProgress(int lineIndex, double positionSeconds)
    {
        var start = Lyrics[lineIndex].TimeSeconds;
        if (Lyrics[lineIndex].Line.HighlightWholeLine) return positionSeconds >= start ? 1 : 0;
        var end = lineIndex + 1 < Lyrics.Count
            ? Lyrics[lineIndex + 1].TimeSeconds
            : start + 3;
        var duration = end - start;
        if (duration <= 0)
        {
            return positionSeconds >= start ? 1 : 0;
        }

        var progress = Math.Clamp((positionSeconds - start) / duration, 0, 1);
        return progress * progress * (3 - (2 * progress));
    }

    private static double CalculateKaraokeProgress(
        IReadOnlyList<LyricSegmentModel> segments,
        double positionSeconds)
    {
        if (segments.Count == 0)
        {
            return 0;
        }

        var totalLength = segments.Sum(segment => CountPaintableCharacters(segment.Text));
        var completed = 0d;
        foreach (var segment in segments)
        {
            var segmentLength = CountPaintableCharacters(segment.Text);
            if (positionSeconds >= segment.EndSeconds)
            {
                completed += segmentLength;
                continue;
            }

            if (positionSeconds > segment.StartSeconds)
            {
                var duration = Math.Max(0.001, segment.EndSeconds - segment.StartSeconds);
                completed += segmentLength * Math.Clamp((positionSeconds - segment.StartSeconds) / duration, 0, 1);
            }

            break;
        }

        return totalLength <= 0 ? 0 : completed / totalLength;
    }

    private static int CountPaintableCharacters(string text)
    {
        return Math.Max(1, text.Count(character => !char.IsWhiteSpace(character)));
    }

    private static string FormatTime(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
        {
            return "00:00";
        }

        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes:00}:{time.Seconds:00}";
    }
}
