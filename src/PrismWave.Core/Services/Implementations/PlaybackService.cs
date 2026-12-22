using PrismWave_WinUI.Models;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed partial class PlaybackService : IPlaybackService, IHitsPlaybackSession, IDisposable
{
    private readonly IListeningHistoryService? _history;
    private readonly List<TrackModel> _queue = new();
    private readonly ISettingsService _settingsService;
    private readonly IOnlinePlaybackResolver _onlinePlaybackResolver;
    private readonly IOnlineAudioCache _onlineAudioCache;
    private readonly MpvPlaybackEngineHost _mpvHost;
    private readonly RemotePlaybackRecoveryPolicy _remoteRecoveryPolicy = new();
    private readonly PlaybackLoadEventGuard _mpvLoadEventGuard = new();
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IUiDispatcherTimer _positionTimer;
    private readonly Random _random = new();
    private int _loadRevision;
    private CancellationTokenSource? _loadCancellationSource;
    private (TrackModel Track, OnlinePlaybackResolution Resolution)? _pendingAudioCache;
    private Task? _currentTrackCacheTask;
    private CancellationTokenSource? _nextTrackPrecacheCts;
    private int? _plannedShuffleNextIndex;
    private CancellationTokenSource? _localStartupCancellationSource;
    private double? _pendingRecoverySeekSeconds;
    private bool _positionResetPending;
    private bool _loadAutoplay;
    private bool _disposed;

    internal TimeSpan NextTrackPrecacheDelay { get; set; } = TimeSpan.FromMilliseconds(1500);

    public TrackModel? CurrentTrack { get; private set; }
    public IReadOnlyList<TrackModel> Queue => _queue;
    public long QueueRevision { get; private set; }
    public PlaybackMode Mode { get; private set; } = PlaybackMode.Loop;
    public PlaybackStatus Status { get; private set; } = PlaybackStatus.Idle;
    public double Volume { get; private set; } = 0.78;
    public double PositionSeconds { get; private set; }
    public double DurationSeconds { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsPlaying { get; private set; }
    public string? Error { get; private set; }
    public string ActiveAudioOutputModeLabel => IsHitsSessionActive
        ? _primaryAudioOutputModeLabelDuringHits
        : _mpvHost.ActiveRouteLabel;
    public string? AudioOutputFallbackReason => IsHitsSessionActive
        ? _primaryAudioOutputFallbackReasonDuringHits
        : _mpvHost.FallbackReason;
    public AudioStreamQualityInfo? CurrentAudioQuality { get; private set; }
    public event EventHandler? StateChanged;

    public PlaybackService(
        ISettingsService settingsService,
        IOnlinePlaybackResolver onlinePlaybackResolver,
        IOnlineAudioCache onlineAudioCache,
        IUiDispatcher uiDispatcher,
        IPlaybackEngineFactory? playbackEngineFactory = null,
        IListeningHistoryService? history = null)
    {
        _history = history;
        _settingsService = settingsService;
        _onlinePlaybackResolver = onlinePlaybackResolver;
        _onlineAudioCache = onlineAudioCache;
        _uiDispatcher = uiDispatcher;
        var settings = _settingsService.Current;
        _mpvHost = new MpvPlaybackEngineHost(
            playbackEngineFactory ?? new MpvPlaybackEngineFactory(),
            settings.AudioOutputMode,
            settings.AudioOutputDevice,
            deferInitialization: true);
        _mpvHost.PlaybackEnded += (_, args) =>
        {
            var hitsRevision = CaptureHitsCallbackRevision();
            Dispatch(() => HandleMediaEnded(args, hitsRevision));
        };
        _mpvHost.PlaybackStarted += (_, args) =>
        {
            var hitsRevision = CaptureHitsCallbackRevision();
            Dispatch(() => HandlePlaybackStarted(args, hitsRevision));
        };
        _mpvHost.PlaybackFailed += (_, args) =>
        {
            var hitsRevision = CaptureHitsCallbackRevision();
            Dispatch(() => HandleMediaFailed(
                args.Message,
                args.LoadSequence,
                args.SourceKey,
                hitsRevision));
        };
        _mpvHost.StateChanged += (_, _) =>
        {
            var hitsRevision = CaptureHitsCallbackRevision();
            Dispatch(() => RefreshHostStateWhenReady(hitsRevision));
        };
        _settingsService.SettingsChanged += OnSettingsChanged;

        _positionTimer = _uiDispatcher.CreateTimer(TimeSpan.FromMilliseconds(500));
        _positionTimer.Tick += (_, _) => RefreshPosition();
        _positionTimer.Start();
    }

    public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null)
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        if (CurrentTrack?.Id == track.Id
            && Status is PlaybackStatus.Resolving or PlaybackStatus.Buffering)
        {
            StartupLog.Write($"playback.play.coalesced: title=\"{track.Title}\", status={Status}");
            return;
        }

        StartupLog.Write($"playback.play: title=\"{track.Title}\", provider={track.Provider}, remote={track.IsRemote}");
        SelectForHistory(track, manual: true);
        CurrentTrack = track;
        CurrentAudioQuality = null;
        _remoteRecoveryPolicy.BeginTrack(track.Id);
        Error = null;
        IsLoading = true;
        IsPlaying = false;
        PositionSeconds = 0;
        DurationSeconds = track.DurationSeconds;
        if (ReferenceEquals(queue, _queue)) queue = _queue.ToArray();
        _queue.Clear();
        // Each occurrence needs an independent identity even if the caller
        // supplied the same record instance more than once.
        var seen = new HashSet<TrackModel>(ReferenceEqualityComparer.Instance);
        foreach (var item in queue is { Count: > 0 } ? queue : new[] { track })
            _queue.Add(seen.Add(item) ? item : item with { });
        AdvanceQueueRevision();
        LoadCurrentTrack(autoplay: true);
        Notify();
    }

    public void Stop()
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        _history?.Select(null, manual: false);
        CancelPendingLoad();
        _mpvHost.EngineIfCreated?.Stop();
        CurrentTrack = null;
        CurrentAudioQuality = null;
        if (_queue.Count > 0)
        {
            _queue.Clear();
            AdvanceQueueRevision();
        }
        PositionSeconds = 0;
        DurationSeconds = 0;
        IsLoading = false;
        IsPlaying = false;
        Error = null;
        Status = PlaybackStatus.Idle;
        StartupLog.Write("playback.stop");
        Notify();
    }

    public void TogglePlayPause()
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        if (CurrentTrack is null)
        {
            return;
        }

        if (Status == PlaybackStatus.Resolving) return;
        if (Status == PlaybackStatus.Failed)
        {
            StartupLog.Write($"playback.retry: track={CurrentTrack.Id}");
            _remoteRecoveryPolicy.BeginTrack(CurrentTrack.Id);
            LoadCurrentTrack(autoplay: true);
            return;
        }

        if (IsPlaying)
        {
            StartupLog.Write($"playback.pause: title=\"{CurrentTrack.Title}\"");
            CancelNextTrackPrecache();
            _mpvHost.EngineIfCreated?.Pause();
        }
        else
        {
            StartupLog.Write($"playback.resume: title=\"{CurrentTrack.Title}\"");
            _mpvHost.EngineIfCreated?.Play();
        }

        RefreshPlayerState();
        if (IsPlaying && Status == PlaybackStatus.Playing)
        {
            ScheduleNextTrackPrecache();
        }
        Notify();
    }

    public void Next()
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        Move(1);
    }

    public void Previous()
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        Move(-1);
    }

    public void CycleMode()
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        Mode = Mode switch
        {
            PlaybackMode.Loop => PlaybackMode.Single,
            PlaybackMode.Single => PlaybackMode.Shuffle,
            _ => PlaybackMode.Loop
        };
        _plannedShuffleNextIndex = null;
        RescheduleNextTrackPrecacheIfPlaying();
        StartupLog.Write($"queue.mode: {Mode}");
        Notify();
    }

    public void SetVolume(double volume)
    {
        Volume = Math.Clamp(volume, 0, 1);
        _mpvHost.EngineIfCreated?.SetVolume(Volume);
        Notify();
        if (IsHitsSessionActive)
        {
            NotifyHits(_hitsRevision);
        }
    }

    public void Seek(double seconds)
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        if (CurrentTrack is null)
        {
            return;
        }

        var duration = DurationSeconds > 0 ? DurationSeconds : (_mpvHost.EngineIfCreated?.DurationSeconds ?? 0);
        var clamped = duration > 0 ? Math.Clamp(seconds, 0, duration) : Math.Max(0, seconds);
        _history?.ResetPosition();
        _positionResetPending = false;
        _mpvHost.EngineIfCreated?.Seek(clamped);

        PositionSeconds = clamped;
        Notify();
    }

    public void PlayFromQueue(TrackModel track)
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        var index = _queue.FindIndex(item => ReferenceEquals(item, track));
        if (index < 0) index = _queue.FindIndex(item => item.Id == track.Id);
        PlayQueueItemAt(index);
    }

    public void PlayQueueItemAt(int index)
    {
        if (IsHitsSessionActive || index < 0 || index >= _queue.Count) return;
        var queuedTrack = _queue[index];
        SelectForHistory(queuedTrack, manual: true);
        CurrentTrack = queuedTrack;
        CurrentAudioQuality = null;
        _remoteRecoveryPolicy.BeginTrack(queuedTrack.Id);
        StartupLog.Write($"queue.select: index={index}, title=\"{queuedTrack.Title}\"");
        Error = null;
        PositionSeconds = 0;
        IsPlaying = false;
        LoadCurrentTrack(autoplay: true);
        Notify();
    }

    public void AddToQueue(TrackModel track)
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        if (_queue.Any(item => string.Equals(item.Id, track.Id, StringComparison.Ordinal)))
        {
            return;
        }

        _queue.Add(track);
        _plannedShuffleNextIndex = null;
        AdvanceQueueRevision();
        RescheduleNextTrackPrecacheIfPlaying();
        StartupLog.Write($"queue.add: title=\"{track.Title}\", index={_queue.Count - 1}");
        Notify();
    }

    public void PlayNext(TrackModel track)
    {
        if (IsHitsSessionActive || CurrentTrack?.Id == track.Id)
        {
            return;
        }

        var existing = _queue.FindIndex(item => ReferenceEquals(item, track));
        if (existing < 0) existing = _queue.FindIndex(item => item.Id == track.Id);
        if (existing >= 0) _queue.RemoveAt(existing);
        var currentIndex = ((IPlaybackService)this).CurrentQueueIndex;
        _queue.Insert(Math.Clamp(currentIndex + 1, 0, _queue.Count), track);
        _plannedShuffleNextIndex = null;
        AdvanceQueueRevision();
        RescheduleNextTrackPrecacheIfPlaying();
        StartupLog.Write($"queue.play-next: title=\"{track.Title}\", after={currentIndex}");
        Notify();
    }

    public void ReorderQueue(IReadOnlyList<TrackModel> tracks)
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        if (tracks.Count != _queue.Count)
        {
            return;
        }

        var expected = _queue
            .GroupBy(track => track.Id)
            .ToDictionary(group => group.Key, group => group.Count());
        var received = tracks
            .GroupBy(track => track.Id)
            .ToDictionary(group => group.Key, group => group.Count());
        if (expected.Count != received.Count
            || expected.Any(pair => !received.TryGetValue(pair.Key, out var count) || count != pair.Value))
        {
            return;
        }

        if (_queue.SequenceEqual(tracks, ReferenceEqualityComparer.Instance))
        {
            return;
        }

        _queue.Clear();
        _queue.AddRange(tracks);
        _plannedShuffleNextIndex = null;
        AdvanceQueueRevision();
        RescheduleNextTrackPrecacheIfPlaying();
        StartupLog.Write($"queue.reorder: count={_queue.Count}");
        Notify();
    }

    public void RemoveFromQueue(TrackModel track)
    {
        var index = _queue.FindIndex(item => ReferenceEquals(item, track));
        if (index < 0) index = _queue.FindIndex(item => item.Id == track.Id);
        RemoveQueueItemAt(index);
    }

    public void RemoveQueueItemAt(int index)
    {
        if (IsHitsSessionActive || index < 0 || index >= _queue.Count) return;
        var currentIndex = _queue.FindIndex(item => ReferenceEquals(item, CurrentTrack));
        if (currentIndex < 0) currentIndex = _queue.FindIndex(item => item.Id == CurrentTrack?.Id);
        var track = _queue[index];
        StartupLog.Write($"queue.remove: title=\"{track.Title}\", index={index}, current={currentIndex == index}");
        _queue.RemoveAt(index);
        _plannedShuffleNextIndex = null;
        AdvanceQueueRevision();
        if (currentIndex == index)
        {
            var autoplay = IsPlaying || (IsLoading && _loadAutoplay);
            CancelPendingLoad();
            Error = null;
            CurrentTrack = _queue.Count == 0 ? null : _queue[Math.Min(index, _queue.Count - 1)];
            _history?.Select(CurrentTrack, manual: false);
            if (CurrentTrack is null)
            {
                _mpvHost.EngineIfCreated?.Stop();
                CurrentAudioQuality = null;
                IsPlaying = false;
                IsLoading = false;
                Status = PlaybackStatus.Idle;
                PositionSeconds = 0;
                DurationSeconds = 0;
            }
            else
            {
                _remoteRecoveryPolicy.BeginTrack(CurrentTrack.Id);
                LoadCurrentTrack(autoplay);
            }
        }
        else
        {
            RescheduleNextTrackPrecacheIfPlaying();
        }
        Notify();
    }

    public void ClearQueue()
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        var hadQueue = _queue.Count > 0;
        _queue.Clear();
        if (hadQueue)
        {
            AdvanceQueueRevision();
        }
        _history?.Select(null, manual: false);
        CurrentTrack = null;
        CurrentAudioQuality = null;
        CancelPendingLoad();
        _mpvHost.EngineIfCreated?.Stop();
        IsPlaying = false;
        IsLoading = false;
        Error = null;
        Status = PlaybackStatus.Idle;
        PositionSeconds = 0;
        DurationSeconds = 0;
        StartupLog.Write("queue.clear");
        Notify();
    }

    private void SelectForHistory(TrackModel track, bool manual)
    {
        if (_history is null) return;
        if (Status is PlaybackStatus.Failed or PlaybackStatus.Resolving or PlaybackStatus.Buffering)
            _history.Select(null, manual: false);
        _history.Select(track, manual);
    }

    private void Move(int delta, bool manual = true)
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        if (_queue.Count == 0 || CurrentTrack is null)
        {
            return;
        }

        var index = _queue.FindIndex(track => ReferenceEquals(track, CurrentTrack));
        if (index < 0) index = _queue.FindIndex(track => track.Id == CurrentTrack.Id);
        if (index < 0)
        {
            index = 0;
        }

        int next;
        if (Mode == PlaybackMode.Shuffle && _queue.Count > 1)
        {
            if (delta > 0
                && _plannedShuffleNextIndex is int planned
                && planned >= 0
                && planned < _queue.Count
                && planned != index)
            {
                next = planned;
            }
            else
            {
                next = NextShuffleIndex(index);
            }
        }
        else
        {
            next = (index + delta + _queue.Count) % _queue.Count;
        }
        _plannedShuffleNextIndex = null;
        if (manual || index != next) SelectForHistory(_queue[next], manual);
        else _history?.Select(null, manual: false);
        CurrentTrack = _queue[next];
        CurrentAudioQuality = null;
        _remoteRecoveryPolicy.BeginTrack(CurrentTrack.Id);
        StartupLog.Write($"queue.move: index={next}, title=\"{CurrentTrack.Title}\", mode={Mode}");
        Error = null;
        PositionSeconds = 0;
        IsPlaying = false;
        LoadCurrentTrack(autoplay: true);
        Notify();
    }

    private void LoadCurrentTrack(bool autoplay, bool preserveRecoverySeek = false)
    {
        if (CurrentTrack is null)
        {
            return;
        }

        var recoverySeek = preserveRecoverySeek ? _pendingRecoverySeekSeconds : null;
        CancelPendingLoad();
        CurrentAudioQuality = null;
        _loadAutoplay = autoplay;
        if (preserveRecoverySeek)
        {
            _pendingRecoverySeekSeconds = recoverySeek;
        }
        ResetPreferredAudioRouteForNewTrack();
        _loadCancellationSource = new CancellationTokenSource();
        var cancellationToken = _loadCancellationSource.Token;
        var revision = _loadRevision;

        if (CurrentTrack.IsRemote)
        {
            var cachedTrack = _onlineAudioCache.TryGetCachedTrack(CurrentTrack);
            if (cachedTrack is not null)
            {
                ReplaceQueuedTrack(cachedTrack);
                CurrentTrack = cachedTrack;
            }
            else if (CurrentTrack.OnlineCandidateKey?.StartsWith("cache:", StringComparison.Ordinal) == true
                || (NavidromeTrackIdentity.IsNavidromeTrack(CurrentTrack)
                    && (!string.IsNullOrWhiteSpace(CurrentTrack.PlaybackUrl)
                        || !string.IsNullOrWhiteSpace(CurrentTrack.OnlineCandidateKey))))
            {
                // A queued file URL can outlive the cache or its quality setting, and Navidrome
                // stream URLs carry transient per-request salt/token credentials that must be
                // freshly signed on every non-cached load.
                var descriptor = CurrentTrack with { PlaybackUrl = null, PlaybackHeaders = null, OnlineCandidateKey = null };
                ReplaceQueuedTrack(descriptor);
                CurrentTrack = descriptor;
            }
        }

        if (NeedsOnlineResolution(CurrentTrack))
        {
            IsLoading = true;
            IsPlaying = false;
            Status = PlaybackStatus.Resolving;
            Error = null;
            PositionSeconds = 0;
            DurationSeconds = CurrentTrack.DurationSeconds;
            _mpvHost.EngineIfCreated?.Stop();
            Notify();
            _ = ResolveAndLoadCurrentTrackAsync(CurrentTrack, autoplay, revision, cancellationToken);
            return;
        }

        if (CurrentTrack.IsRemote && _remoteRecoveryPolicy.SourceAttemptCount == 0)
        {
            _remoteRecoveryPolicy.BeginSourceAttempt(
                CurrentTrack.Id,
                OnlinePlaybackCandidateKey.Create(CurrentTrack),
                CurrentTrack.PlaybackSource);
        }

        LoadMpvTrack(CurrentTrack, autoplay);
    }

    private void LoadMpvTrack(TrackModel track, bool autoplay)
    {
        _loadAutoplay = autoplay;
        _history?.ResetPosition();
        CancelLocalStartupWatchdog();
        IsLoading = true;
        IsPlaying = false;
        Status = PlaybackStatus.Buffering;
        PositionSeconds = 0;
        DurationSeconds = track.DurationSeconds;
        var sourceKey = OnlinePlaybackCandidateKey.Create(track);
        var loadContext = _mpvLoadEventGuard.BeginLoad(
            _loadRevision,
            sourceKey,
            autoplay);
        if (!_mpvHost.Load(
            track,
            Volume,
            autoplay,
            loadContext.Sequence,
            loadContext.SourceKey,
            out var error))
        {
            Error = error ?? _mpvHost.EngineIfCreated?.Error;
            var failureKind = OnlinePlaybackFailureClassifier.Classify(Error);
            StartupLog.Write(
                $"playback.mpv.load-failed: kind={failureKind}, provider={track.Provider}, candidate={OnlinePlaybackCandidateKey.Create(track)}, attempt={_remoteRecoveryPolicy.SourceAttemptCount}, source={DescribeSource(track.PlaybackSource)}");
            HandleMediaFailed(
                Error ?? "The audio source could not be opened.",
                loadContext.Sequence,
                loadContext.SourceKey);
            return;
        }

        Error = null;
        StartupLog.Write($"playback.mpv.source-set: source={DescribeSource(track.PlaybackSource)}, autoplay={autoplay}");
        if (!track.IsRemote)
        {
            ArmLocalStartupWatchdog(track, loadContext, _mpvHost.Generation);
        }
        // libmpv can continue exposing the previous item's time-pos until the
        // new file-loaded event is delivered. Publishing that value here makes
        // a cache hit (and ordinary track changes) appear to retain the old
        // seek position. Keep the explicit zero set above while buffering.
        Notify();
    }

    private async Task ResolveAndLoadCurrentTrackAsync(
        TrackModel track,
        bool autoplay,
        int revision,
        CancellationToken cancellationToken)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            StartupLog.Write($"online.resolve.start: revision={revision}, track={track.Id}, title=\"{track.Title}\"");
            var resolved = await _onlinePlaybackResolver.ResolveAsync(track, cancellationToken);
            Dispatch(() =>
            {
                if (revision != _loadRevision || CurrentTrack?.Id != track.Id)
                {
                    return;
                }

                if (resolved is null)
                {
                    Error = NavidromeTrackIdentity.IsNavidromeTrack(track)
                        ? GetNavidromeUnavailableError()
                        : _settingsService.Current.Language switch
                        {
                            "en-US" => "No playable source. Check your connection or account access.",
                            "zh-TW" => "無可用音源，請檢查網路或帳號播放權限",
                            _ => "无可用音源，请检查网络或账号播放权限"
                        };
                    StartupLog.Write($"online.resolve.failed: provider={track.Provider}, title=\"{track.Title}\"");
                    IsLoading = false;
                    IsPlaying = false;
                    Status = PlaybackStatus.Failed;
                    Notify();
                    return;
                }

                var candidateKey = resolved.CandidateKey
                    ?? OnlinePlaybackCandidateKey.Create(
                        resolved.Provider,
                        resolved.ProviderTrackId,
                        resolved.PlaybackUrl);
                if (!_remoteRecoveryPolicy.BeginSourceAttempt(
                    track.Id,
                    candidateKey,
                    resolved.PlaybackUrl))
                {
                    SetPlaybackFailed("The resolved online source was already attempted.");
                    return;
                }

                var resolvedTrack = OnlinePlaybackTrack.ApplyResolution(track, resolved);
                if (CurrentTrack is { } current && current.Id == track.Id && current.Album != track.Album)
                    resolvedTrack = resolvedTrack with { Album = current.Album };
                ReplaceQueuedTrack(resolvedTrack);
                CurrentTrack = resolvedTrack;
                _pendingAudioCache = (track, resolved);
                stopwatch.Stop();
                StartupLog.Write(
                    $"online.resolve.success: revision={revision}, provider={resolved.Provider}, candidate={candidateKey}, attempt={resolved.Attempt}, elapsed={stopwatch.ElapsedMilliseconds}ms, source={DescribeSource(resolved.PlaybackUrl)}");
                LoadMpvTrack(resolvedTrack, autoplay);
                Notify();
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StartupLog.Write($"online.resolve.cancelled: revision={revision}, track={track.Id}, title=\"{track.Title}\"");
        }
        catch (Exception exception)
        {
            Dispatch(() =>
            {
                if (revision != _loadRevision || CurrentTrack?.Id != track.Id)
                {
                    return;
                }

                StartupLog.Write(
                    $"online.resolve.error: provider={track.Provider}, revision={revision}, errorType={exception.GetType().Name}");
                SetPlaybackFailed(NavidromeTrackIdentity.IsNavidromeTrack(track)
                    ? GetNavidromeUnavailableError()
                    : NavidromeTrackIdentity.SanitizeUrlForLog(exception.Message));
            });
        }
    }

    public void UpdateAlbum(IReadOnlySet<string> paths, string title)
    {
        var changed = false;
        for (var i = 0; i < _queue.Count; i++)
        {
            var item = _queue[i];
            if (!paths.Contains(item.Path)) continue;
            _queue[i] = item with { Album = title };
            if (ReferenceEquals(CurrentTrack, item)) CurrentTrack = _queue[i];
            changed = true;
        }
        if (CurrentTrack is { } current && paths.Contains(current.Path) && current.Album != title)
        {
            CurrentTrack = current with { Album = title };
            changed = true;
        }
        if (changed) { AdvanceQueueRevision(); Notify(); }
    }

    private void ReplaceQueuedTrack(TrackModel track)
    {
        var index = _queue.FindIndex(item => ReferenceEquals(item, CurrentTrack));
        if (index < 0) index = _queue.FindIndex(item => item.Id == track.Id);
        if (index >= 0 && !ReferenceEquals(_queue[index], track))
        {
            _queue[index] = track;
            AdvanceQueueRevision();
        }
    }

    private static bool NeedsOnlineResolution(TrackModel track)
    {
        if (!track.IsRemote)
        {
            return false;
        }

        if (!Uri.TryCreate(track.PlaybackSource, UriKind.Absolute, out var uri))
        {
            return true;
        }

        return uri.Scheme != Uri.UriSchemeHttp
            && uri.Scheme != Uri.UriSchemeHttps
            && uri.Scheme != Uri.UriSchemeFile;
    }

    private void HandleMediaEnded(PlaybackLoadEventArgs args, long hitsRevision)
    {
        var track = hitsRevision == 0 ? CurrentTrack : _hitsTrack;
        var revision = hitsRevision == 0 ? _loadRevision : checked((int)hitsRevision);
        if (track is null || !_mpvLoadEventGuard.TryAccept(args.LoadSequence, args.SourceKey,
                revision, OnlinePlaybackCandidateKey.Create(track), out _)) return;

        if (TryHandleHitsPlaybackEnded(hitsRevision))
        {
            return;
        }

        if (hitsRevision != 0 || IsHitsSessionActive)
        {
            return;
        }

        StartupLog.Write($"playback.ended: title=\"{CurrentTrack?.Title}\", mode={Mode}");
        if (Mode == PlaybackMode.Single)
        {
            _history?.Select(null, manual: false);
            PositionSeconds = 0;
            IsPlaying = false;
            LoadCurrentTrack(autoplay: true);
            Notify();
            return;
        }

        Move(1, manual: false);
    }

    private void HandlePlaybackStarted(PlaybackLoadEventArgs args, long hitsRevision = 0)
    {
        if (TryHandleHitsPlaybackStarted(args, hitsRevision))
        {
            return;
        }

        if (hitsRevision != 0 || IsHitsSessionActive)
        {
            return;
        }

        if (CurrentTrack is null)
        {
            return;
        }

        var currentSourceKey = OnlinePlaybackCandidateKey.Create(CurrentTrack);
        if (!_mpvLoadEventGuard.TryAccept(
            args.LoadSequence,
            args.SourceKey,
            _loadRevision,
            currentSourceKey,
            out var startedLoad))
        {
            StartupLog.Write(
                $"playback.mpv.opened-stale: revision={_loadRevision}, callbackSource={args.SourceKey}, currentSource={currentSourceKey}");
            return;
        }

        CancelLocalStartupWatchdog();
        // A null sink on a machine with real outputs may be an exclusive
        // access conflict. Keep the normal shared/automatic retries first.
        if (_mpvHost.EngineIfCreated is { IsUsingSilentOutput: true, HasPhysicalOutput: true }
            && _mpvHost.ActiveRoute != AudioOutputRoute.Mpv
            && TryFallbackAudioOutput("Audio output unavailable", CurrentTrack, startedLoad.Autoplay))
            return;
        IsLoading = false;
        IsPlaying = (_mpvHost.EngineIfCreated?.IsPlaying ?? false);
        Error = null;
        Status = IsPlaying ? PlaybackStatus.Playing : PlaybackStatus.Paused;
        CurrentAudioQuality = _mpvHost.ReadAudioQuality();
        _remoteRecoveryPolicy.MarkOpened(CurrentTrack.Id);
        // Avoid competing with mpv's initial stream request. Only the accepted
        // load may start a download, and leaving this load cancels it.
        Task? currentCacheTask = null;
        if (_pendingAudioCache is { } cache && _loadCancellationSource is { } load)
        {
            _pendingAudioCache = null;
            currentCacheTask = _onlineAudioCache.CacheAsync(cache.Track, cache.Resolution, load.Token);
            _ = ObserveBackgroundTaskAsync(currentCacheTask);
        }
        _currentTrackCacheTask = currentCacheTask;
        if (IsPlaying && Status == PlaybackStatus.Playing)
        {
            ScheduleNextTrackPrecache();
        }
        _history?.ResetPosition();
        if (_pendingRecoverySeekSeconds is double resumePosition)
        {
            _pendingRecoverySeekSeconds = null;
            _mpvHost.EngineIfCreated?.Seek(resumePosition);
            PositionSeconds = resumePosition;
            StartupLog.Write(
                $"playback.remote.resume-seek: provider={CurrentTrack.Provider}, candidate={OnlinePlaybackCandidateKey.Create(CurrentTrack)}, attempt={_remoteRecoveryPolicy.SourceAttemptCount}, position={resumePosition:0.###}");
        }
        else
        {
            PositionSeconds = 0;
            _positionResetPending = true;
        }
        StartupLog.Write(
            $"playback.mpv.started: title=\"{CurrentTrack.Title}\", status={Status}, route={_mpvHost.ActiveRoute}, source={DescribeSource(CurrentTrack.PlaybackSource)}");
        _history?.Sample(PositionSeconds, DurationSeconds, IsPlaying);
        // Do not sample time-pos in the same callback that acknowledges the
        // new media. Some backends update it one message later, so the first
        // regular timer sample is the earliest reliable position. A recovery
        // seek was already applied above and must not be overwritten either.
        Notify();
    }

    private void HandleMediaFailed(
        string message,
        long loadSequence,
        string sourceKey,
        long hitsRevision = 0)
    {
        if (TryHandleHitsPlaybackFailed(
            message,
            loadSequence,
            sourceKey,
            hitsRevision))
        {
            return;
        }

        if (hitsRevision != 0 || IsHitsSessionActive)
        {
            return;
        }

        if (CurrentTrack is null)
        {
            return;
        }

        var failedTrack = CurrentTrack;
        var currentSourceKey = OnlinePlaybackCandidateKey.Create(failedTrack);
        if (!_mpvLoadEventGuard.TryAccept(
            loadSequence,
            sourceKey,
            _loadRevision,
            currentSourceKey,
            out var loadContext))
        {
            StartupLog.Write(
                $"playback.mpv.failure-stale: revision={_loadRevision}, callbackSource={sourceKey}, currentSource={currentSourceKey}");
            return;
        }

        CancelLocalStartupWatchdog();
        var failureKind = OnlinePlaybackFailureClassifier.Classify(message);
        if (!failedTrack.IsRemote || failureKind == OnlinePlaybackFailureKind.AudioOutput)
        {
            if (TryFallbackAudioOutput(message, failedTrack, loadContext.Autoplay))
            {
                return;
            }

            SetPlaybackFailed(
                string.IsNullOrWhiteSpace(message)
                    ? "The audio source could not be opened."
                    : message);
            return;
        }

        if (NavidromeTrackIdentity.IsNavidromeTrack(failedTrack))
        {
            var navCandidateKey = OnlinePlaybackCandidateKey.Create(failedTrack);
            var isCachedFile = failedTrack.OnlineCandidateKey?.StartsWith("cache:", StringComparison.Ordinal) == true;
            StartupLog.Write(
                $"playback.navidrome.failure: kind={failureKind}, candidate={navCandidateKey}, cached={isCachedFile}, source={DescribeSource(failedTrack.PlaybackSource)}");
            if (isCachedFile)
            {
                _onlineAudioCache.Invalidate(failedTrack);
                var cacheRecoveryAction = _remoteRecoveryPolicy.DecideFailure(
                    failedTrack.Id,
                    failedTrack.IsRemote,
                    failureKind);
                if (cacheRecoveryAction is RemotePlaybackRecoveryAction.ResolveNextSource
                    or RemotePlaybackRecoveryAction.ResolveNextSourceAndResume)
                {
                    var navResume = _pendingRecoverySeekSeconds ?? Math.Max(PositionSeconds, _mpvHost.EngineIfCreated?.PositionSeconds ?? 0);
                    BeginRemoteSourceRecovery(
                        failedTrack,
                        cacheRecoveryAction == RemotePlaybackRecoveryAction.ResolveNextSourceAndResume
                            ? navResume
                            : null,
                        loadContext.Autoplay);
                    return;
                }
            }

            _pendingRecoverySeekSeconds = null;
            SetPlaybackFailed(GetNavidromeUnavailableError());
            return;
        }

        if (failedTrack.IsRemote && failureKind == OnlinePlaybackFailureKind.Source)
            _onlinePlaybackResolver.ReportPlaybackFailure(failedTrack);
        var recoveryAction = _remoteRecoveryPolicy.DecideFailure(
            failedTrack.Id,
            failedTrack.IsRemote,
            failureKind);
        var candidateKey = OnlinePlaybackCandidateKey.Create(failedTrack);
        var resumePosition = _pendingRecoverySeekSeconds ?? Math.Max(PositionSeconds, _mpvHost.EngineIfCreated?.PositionSeconds ?? 0);
        StartupLog.Write(
            $"playback.remote.failure: kind={failureKind}, provider={failedTrack.Provider}, candidate={candidateKey}, attempt={_remoteRecoveryPolicy.SourceAttemptCount}, action={recoveryAction}, source={DescribeSource(failedTrack.PlaybackSource)}");

        if (recoveryAction is RemotePlaybackRecoveryAction.ResolveNextSource
            or RemotePlaybackRecoveryAction.ResolveNextSourceAndResume)
        {
            _onlineAudioCache.Invalidate(failedTrack);
            BeginRemoteSourceRecovery(
                failedTrack,
                recoveryAction == RemotePlaybackRecoveryAction.ResolveNextSourceAndResume
                    ? resumePosition
                    : null,
                loadContext.Autoplay);
            return;
        }

        _pendingRecoverySeekSeconds = null;
        SetPlaybackFailed(
            string.IsNullOrWhiteSpace(message)
                ? "The audio source could not be opened."
                : message);
    }

    private void BeginRemoteSourceRecovery(
        TrackModel failedTrack,
        double? resumePosition,
        bool autoplay)
    {
        CancelPendingLoad();
        _loadCancellationSource = new CancellationTokenSource();
        var cancellationToken = _loadCancellationSource.Token;
        var revision = _loadRevision;
        var descriptorTrack = failedTrack with
        {
            PlaybackUrl = null,
            PlaybackHeaders = null
        };
        var exclusions = _remoteRecoveryPolicy.Exclusions;
        var attempt = _remoteRecoveryPolicy.SourceAttemptCount + 1;
        IsLoading = true;
        IsPlaying = false;
        Error = null;
        Status = PlaybackStatus.Resolving;
        StartupLog.Write(
            $"playback.remote.resolve-next: revision={revision}, provider={failedTrack.Provider}, excludedCandidates={exclusions.CandidateKeys.Count}, excludedUrls={exclusions.NormalizedPlaybackUrls.Count}, attempt={attempt}, resume={(resumePosition.HasValue ? "yes" : "no")}");
        Notify();
        _ = ResolveAndLoadRecoveryAsync(
            descriptorTrack,
            exclusions,
            attempt,
            resumePosition,
            autoplay,
            revision,
            cancellationToken);
    }

    private async Task ResolveAndLoadRecoveryAsync(
        TrackModel track,
        OnlinePlaybackExclusions exclusions,
        int attempt,
        double? resumePosition,
        bool autoplay,
        int revision,
        CancellationToken cancellationToken)
    {
        try
        {
            var resolved = await _onlinePlaybackResolver.ResolveNextAsync(
                track,
                exclusions,
                attempt,
                cancellationToken);
            Dispatch(() =>
            {
                if (revision != _loadRevision || CurrentTrack?.Id != track.Id)
                {
                    return;
                }

                if (resolved is null)
                {
                    SetPlaybackFailed(NavidromeTrackIdentity.IsNavidromeTrack(track)
                        ? GetNavidromeUnavailableError()
                        : "No additional online source is available.");
                    return;
                }

                var candidateKey = resolved.CandidateKey
                    ?? OnlinePlaybackCandidateKey.Create(
                        resolved.Provider,
                        resolved.ProviderTrackId,
                        resolved.PlaybackUrl);
                if (!_remoteRecoveryPolicy.BeginSourceAttempt(
                    track.Id,
                    candidateKey,
                    resolved.PlaybackUrl))
                {
                    SetPlaybackFailed("The next online source was already attempted.");
                    return;
                }

                var resolvedTrack = OnlinePlaybackTrack.ApplyResolution(track, resolved);
                if (CurrentTrack is { } current && current.Id == track.Id && current.Album != track.Album)
                    resolvedTrack = resolvedTrack with { Album = current.Album };
                ReplaceQueuedTrack(resolvedTrack);
                CurrentTrack = resolvedTrack;
                _pendingAudioCache = (track, resolved);
                _pendingRecoverySeekSeconds = resumePosition;
                StartupLog.Write(
                    $"playback.remote.resolve-next-ready: revision={revision}, provider={resolved.Provider}, candidate={candidateKey}, attempt={resolved.Attempt}, resume={(resumePosition.HasValue ? "yes" : "no")}, source={DescribeSource(resolved.PlaybackUrl)}");
                LoadMpvTrack(resolvedTrack, autoplay);
                Notify();
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StartupLog.Write(
                $"playback.remote.resolve-next-cancelled: revision={revision}, attempt={attempt}");
        }
        catch (Exception exception)
        {
            Dispatch(() =>
            {
                if (revision != _loadRevision || CurrentTrack?.Id != track.Id)
                {
                    return;
                }

                StartupLog.Write(
                    $"playback.remote.resolve-next-error: revision={revision}, attempt={attempt}, errorType={exception.GetType().Name}");
                SetPlaybackFailed(NavidromeTrackIdentity.IsNavidromeTrack(track)
                    ? GetNavidromeUnavailableError()
                    : NavidromeTrackIdentity.SanitizeUrlForLog(exception.Message));
            });
        }
    }

    private bool TryFallbackAudioOutput(
        string reason,
        TrackModel track,
        bool autoplay)
    {
        var resumePosition = Math.Max(PositionSeconds, (_mpvHost.EngineIfCreated?.PositionSeconds ?? 0));
        if (!_mpvHost.TryFallback(reason))
        {
            StartupLog.Write(
                $"playback.output.exhausted: preferred={_mpvHost.PreferredModeId}, active={_mpvHost.ActiveRoute}, title=\"{track.Title}\"");
            return false;
        }

        var pendingCache = _pendingAudioCache;
        CancelPendingLoad();
        _loadCancellationSource = new CancellationTokenSource();
        _pendingAudioCache = pendingCache;
        _pendingRecoverySeekSeconds = resumePosition > 0 ? resumePosition : null;
        StartupLog.Write(
            $"playback.output.fallback: preferred={_mpvHost.PreferredModeId}, active={_mpvHost.ActiveRoute}, title=\"{track.Title}\", resume={(resumePosition > 0 ? "yes" : "no")}, reason={reason}");
        LoadMpvTrack(track, autoplay);
        Notify();
        return true;
    }

    private void ArmLocalStartupWatchdog(
        TrackModel track,
        PlaybackLoadContext loadContext,
        long engineGeneration)
    {
        CancelLocalStartupWatchdog();
        _localStartupCancellationSource = new CancellationTokenSource();
        _ = WatchLocalStartupAsync(
            _loadRevision,
            loadContext.Sequence,
            loadContext.SourceKey,
            engineGeneration,
            track,
            loadContext.Autoplay,
            _localStartupCancellationSource.Token);
    }

    private async Task WatchLocalStartupAsync(
        int revision,
        long loadSequence,
        string sourceKey,
        long engineGeneration,
        TrackModel track,
        bool autoplay,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            Dispatch(() =>
            {
                var currentSourceKey = CurrentTrack is null
                    ? null
                    : OnlinePlaybackCandidateKey.Create(CurrentTrack);
                if (revision != _loadRevision
                    || engineGeneration != _mpvHost.Generation
                    || CurrentTrack?.Id != track.Id
                    || !_mpvLoadEventGuard.TryAccept(
                        loadSequence,
                        sourceKey,
                        _loadRevision,
                        currentSourceKey,
                        out _))
                {
                    return;
                }

                const string timeoutMessage = "Local playback did not start within 5 seconds.";
                StartupLog.Write(
                    $"playback.local.start-timeout: revision={revision}, route={_mpvHost.ActiveRoute}, title=\"{track.Title}\"");
                if (!TryFallbackAudioOutput(timeoutMessage, track, autoplay))
                {
                    SetPlaybackFailed(timeoutMessage);
                }
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void CancelLocalStartupWatchdog()
    {
        var cancellation = _localStartupCancellationSource;
        _localStartupCancellationSource = null;
        if (cancellation is null)
        {
            return;
        }

        cancellation.Cancel();
        cancellation.Dispose();
    }

    private MpvPlaybackSnapshot? CaptureMpvPlaybackSnapshot()
    {
        if (CurrentTrack is null
            || NeedsOnlineResolution(CurrentTrack))
        {
            return null;
        }

        return new MpvPlaybackSnapshot(
            CurrentTrack,
            Math.Max(PositionSeconds, (_mpvHost.EngineIfCreated?.PositionSeconds ?? 0)),
            IsPlaying || (IsLoading && _loadAutoplay));
    }

    private void RestoreMpvPlaybackSnapshot(MpvPlaybackSnapshot snapshot)
    {
        _pendingRecoverySeekSeconds = snapshot.PositionSeconds > 0
            ? snapshot.PositionSeconds
            : null;
        LoadMpvTrack(snapshot.Track, snapshot.Autoplay);
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => Dispatch(ApplyAudioSettings);

    private void ApplyAudioSettings()
    {
        if (_disposed || IsHitsSessionActive)
        {
            return;
        }

        var settings = _settingsService.Current;
        // SettingsChanged also fires for favorites, history and scan results.
        // Keep the active load and any working fallback until the user changes output.
        if (_mpvHost.MatchesPreference(settings.AudioOutputMode, settings.AudioOutputDevice)) return;
        var snapshot = CaptureMpvPlaybackSnapshot();
        if (snapshot is not null)
        {
            CancelPendingLoad();
        }

        if (!_mpvHost.ResetPreference(settings.AudioOutputMode, settings.AudioOutputDevice))
        {
            return;
        }

        StartupLog.Write(
            $"playback.output.preference: preferred={_mpvHost.PreferredModeId}, active={_mpvHost.ActiveRoute}, device={_mpvHost.OutputDevice}");
        if (snapshot is not null)
        {
            RestoreMpvPlaybackSnapshot(snapshot);
        }

        Notify();
    }

    private void ResetPreferredAudioRouteForNewTrack()
    {
        var settings = _settingsService.Current;
        if (_mpvHost.ResetPreference(settings.AudioOutputMode, settings.AudioOutputDevice))
        {
            StartupLog.Write(
                $"playback.output.reset: preferred={_mpvHost.PreferredModeId}, active={_mpvHost.ActiveRoute}, device={_mpvHost.OutputDevice}");
            Notify();
        }
    }

    private void SetPlaybackFailed(string message)
    {
        CancelLocalStartupWatchdog();
        _pendingRecoverySeekSeconds = null;
        CurrentAudioQuality = null;
        IsLoading = false;
        IsPlaying = false;
        Error = message;
        Status = PlaybackStatus.Failed;
        Notify();
    }

    private int NextShuffleIndex(int currentIndex)
    {
        if (_queue.Count <= 1)
        {
            return currentIndex;
        }

        var next = currentIndex;
        while (next == currentIndex)
        {
            next = _random.Next(_queue.Count);
        }

        return next;
    }

    private void RefreshPlayerState()
    {
        IsPlaying = (_mpvHost.EngineIfCreated?.IsPlaying ?? false);
        IsLoading = false;
        Error = _mpvHost.EngineIfCreated?.Error;
        Status = Error is not null
            ? PlaybackStatus.Failed
            : IsPlaying
                ? PlaybackStatus.Playing
                : PlaybackStatus.Paused;
        RefreshPosition();
    }

    private void RefreshHostStateWhenReady(long hitsRevision = 0)
    {
        if (TryRefreshHitsPosition(hitsRevision))
        {
            return;
        }

        if (hitsRevision != 0 || IsHitsSessionActive)
        {
            return;
        }

        if (CurrentTrack is not null
            && Status is not PlaybackStatus.Resolving and not PlaybackStatus.Buffering and not PlaybackStatus.Failed)
        {
            RefreshPlayerState();
        }
    }

    private void RefreshPosition()
    {
        var hitsRevision = CaptureHitsCallbackRevision();
        if (TryRefreshHitsPosition(hitsRevision) || hitsRevision != 0)
        {
            return;
        }

        if (CurrentTrack is null)
        {
            return;
        }

        if (Status is PlaybackStatus.Resolving or PlaybackStatus.Buffering)
        {
            return;
        }

        if (_positionResetPending)
        {
            _positionResetPending = false;
            PositionSeconds = 0;
            RefreshAudioQuality();
            Notify();
            return;
        }

        var engine = _mpvHost.EngineIfCreated;
        if (engine is null || (!IsPlaying && Status != PlaybackStatus.Playing))
        {
            return;
        }

        var previousPosition = PositionSeconds;
        var previousDuration = DurationSeconds;
        var enginePosition = Math.Max(0, engine.PositionSeconds);
        PositionSeconds = enginePosition;
        var naturalDuration = engine.DurationSeconds;
        if (naturalDuration > 0)
        {
            DurationSeconds = naturalDuration;
        }

        if (DurationSeconds > 0 && PositionSeconds > DurationSeconds + 1)
        {
            PositionSeconds = 0;
        }

        var qualityChanged = RefreshAudioQuality();
        _history?.Sample(PositionSeconds, DurationSeconds, IsPlaying && Status == PlaybackStatus.Playing);
        if (Math.Abs(PositionSeconds - previousPosition) > 1e-4
            || Math.Abs(DurationSeconds - previousDuration) > 1e-4
            || qualityChanged)
        {
            Notify();
        }
    }

    private bool RefreshAudioQuality()
    {
        var latest = _mpvHost.ReadAudioQuality();
        if (latest is null || Equals(CurrentAudioQuality, latest))
        {
            return false;
        }

        CurrentAudioQuality = latest;
        return true;
    }

    private void CancelPendingLoad()
    {
        CancelLocalStartupWatchdog();
        CancelNextTrackPrecache();
        _loadRevision++;
        _pendingAudioCache = null;
        _currentTrackCacheTask = null;
        _plannedShuffleNextIndex = null;
        _pendingRecoverySeekSeconds = null;
        _positionResetPending = false;
        _mpvLoadEventGuard.Invalidate();
        var cancellation = _loadCancellationSource;
        _loadCancellationSource = null;
        if (cancellation is null)
        {
            return;
        }

        cancellation.Cancel();
        cancellation.Dispose();
    }

    private void RescheduleNextTrackPrecacheIfPlaying()
    {
        CancelNextTrackPrecache();
        if (!_disposed && !IsHitsSessionActive && CurrentTrack is not null && Status == PlaybackStatus.Playing && IsPlaying)
        {
            ScheduleNextTrackPrecache();
        }
    }

    private void ScheduleNextTrackPrecache()
    {
        CancelNextTrackPrecache();
        if (_disposed || IsHitsSessionActive || CurrentTrack is null || !_settingsService.Current.OnlineModeEnabled)
        {
            return;
        }

        var upcoming = PeekUpcomingTrack();
        if (upcoming is null || !upcoming.IsRemote || _onlineAudioCache.TryGetCachedTrack(upcoming) is not null)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _nextTrackPrecacheCts = cts;
        var revision = _loadRevision;
        var queueRevision = QueueRevision;
        var mode = Mode;
        var currentCacheTask = _currentTrackCacheTask;
        var delay = NextTrackPrecacheDelay;
        _ = PrecacheNextTrackAsync(upcoming, revision, queueRevision, mode, currentCacheTask, delay, cts.Token);
    }

    private void CancelNextTrackPrecache()
    {
        var cts = _nextTrackPrecacheCts;
        _nextTrackPrecacheCts = null;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        finally
        {
            cts.Dispose();
        }
    }

    internal TrackModel? PeekUpcomingTrack()
    {
        if (CurrentTrack is null || _queue.Count <= 1 || IsHitsSessionActive || Mode == PlaybackMode.Single)
        {
            return null;
        }

        var currentIndex = _queue.FindIndex(item => ReferenceEquals(item, CurrentTrack));
        if (currentIndex < 0)
        {
            currentIndex = _queue.FindIndex(item => string.Equals(item.Id, CurrentTrack.Id, StringComparison.Ordinal));
        }

        if (currentIndex < 0)
        {
            return null;
        }

        if (Mode == PlaybackMode.Shuffle)
        {
            if (_plannedShuffleNextIndex is not int planned
                || planned < 0
                || planned >= _queue.Count
                || planned == currentIndex)
            {
                planned = NextShuffleIndex(currentIndex);
                _plannedShuffleNextIndex = planned;
            }

            return _queue[planned];
        }

        var nextIndex = (currentIndex + 1) % _queue.Count;
        return nextIndex == currentIndex ? null : _queue[nextIndex];
    }

    private async Task PrecacheNextTrackAsync(
        TrackModel nextTrack,
        int expectedLoadRevision,
        long expectedQueueRevision,
        PlaybackMode expectedMode,
        Task? currentCacheTask,
        TimeSpan smoothPlaybackDelay,
        CancellationToken cancellationToken)
    {
        try
        {
            if (smoothPlaybackDelay > TimeSpan.Zero)
            {
                await Task.Delay(smoothPlaybackDelay, cancellationToken).ConfigureAwait(false);
            }

            if (currentCacheTask is not null)
            {
                try
                {
                    await currentCacheTask.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch
                {
                    // Current track cache failure must not prevent pre-caching the next track.
                }
            }

            if (cancellationToken.IsCancellationRequested
                || _disposed
                || IsHitsSessionActive
                || !_settingsService.Current.OnlineModeEnabled
                || _loadRevision != expectedLoadRevision
                || QueueRevision != expectedQueueRevision
                || Mode != expectedMode
                || Status != PlaybackStatus.Playing
                || !IsPlaying)
            {
                return;
            }

            if (_onlineAudioCache.TryGetCachedTrack(nextTrack) is not null)
            {
                return;
            }

            var resolved = await _onlinePlaybackResolver.ResolveAsync(nextTrack, cancellationToken).ConfigureAwait(false);
            if (resolved is null
                || cancellationToken.IsCancellationRequested
                || _disposed
                || IsHitsSessionActive
                || _loadRevision != expectedLoadRevision
                || QueueRevision != expectedQueueRevision
                || Mode != expectedMode)
            {
                return;
            }

            await _onlineAudioCache.CacheAsync(nextTrack, resolved, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            StartupLog.Write($"playback.precache.error: title=\"{nextTrack.Title}\", errorType={exception.GetType().Name}");
        }
    }

    private static async Task ObserveBackgroundTaskAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _positionTimer.Stop();
        _positionTimer.Dispose();
        CancelPendingLoad();
        _mpvHost.Dispose();
    }

    private string GetNavidromeUnavailableError() => _settingsService.Current.Language switch
    {
        "en-US" => "Cannot connect to the Navidrome server. Please check your network or server settings.",
        "zh-TW" => "無法連線至 Navidrome 伺服器，請檢查網路或伺服器設定",
        _ => "无法连接 Navidrome 服务器，请检查网络或服务器配置"
    };

    private static string DescribeSource(string source)
    {
        var sanitized = NavidromeTrackIdentity.SanitizeUrlForLog(source);
        if (Uri.TryCreate(sanitized, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return $"{uri.Scheme}://{uri.Host}{uri.AbsolutePath}";
        }

        if (Uri.TryCreate(sanitized, UriKind.Absolute, out uri))
        {
            return $"{uri.Scheme}://{uri.Host}{uri.AbsolutePath}";
        }

        return Path.GetFileName(sanitized);
    }

    private void Notify()
    {
        if (IsHitsSessionActive)
        {
            return;
        }

        Dispatch(() =>
        {
            if (!IsHitsSessionActive)
            {
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private void AdvanceQueueRevision()
    {
        QueueRevision++;
    }

    private void Dispatch(Action action)
    {
        _uiDispatcher.Enqueue(action);
    }

    private sealed record MpvPlaybackSnapshot(
        TrackModel Track,
        double PositionSeconds,
        bool Autoplay);
}
