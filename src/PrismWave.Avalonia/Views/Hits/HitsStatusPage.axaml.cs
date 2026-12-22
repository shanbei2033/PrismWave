using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Controls;
using PrismWave.Avalonia.Controls.Lyrics;
using PrismWave.Avalonia.Controls.Media;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Hits;
using PrismWave_WinUI.ViewModels.Player;

namespace PrismWave.Avalonia.Views.Hits;

/// <summary>
/// FullPlay-inspired HITS Live Radio page ("FullPlay with live radio built in"):
/// animated flowing color-field backdrop, repeatable HITS entrance intro,
/// centered player stage with CoverTiltPresenter &amp; AudioQualityBadge,
/// non-occluding slide-out Schedule Drawer, and in-place read-only Fullscreen Lyrics mode.
/// </summary>
public partial class HitsStatusPage : UserControl
{
    private const double CoverPausedScale = 0.93;
    private const double LyricsReturnSeconds = 4;
    private const double StageTransitionDurationMs = 340;
    private const double ContentTransitionDurationMs = 240;
    private const double MaxAnimationDeltaMs = 33.3;
    private static readonly TimeSpan CoverScaleDuration = TimeSpan.FromMilliseconds(270);

    public static IValueConverter ChannelShortNameConverter { get; } = new StripChannelFmSuffixConverter();

    private readonly HitsStatusViewModel _viewModel;
    private readonly PlaybackViewModel? _playbackViewModel;
    private readonly ISettingsService? _settingsService;

    private readonly ScaleTransform _coverPauseScale = new(1, 1);
    private readonly ScaleTransform _coverStateScale = new(1, 1);
    private readonly TranslateTransform _playerOffset = new(0, 0);
    private readonly TranslateTransform _drawerOffset = new(504, 0);
    private readonly TranslateTransform _lyricsOffset = new(36, 0);
    private readonly TranslateTransform _metadataOffset = new(0, 0);
    private readonly TranslateTransform _upcomingOffset = new(0, 0);

    private DispatcherTimer? _tickTimer;
    private DispatcherTimer? _liveDotTimer;
    private DispatcherTimer? _lyricsReturnTimer;
    private CancellationTokenSource? _loadCancellation;
    private bool _liveDotDimmed;
    private bool _isVolumePopoverOpen;
    private bool _isScheduleDrawerOpen;
    private bool _isLyricsModeOpen;
    private bool _lyricsRefreshScheduled;
    private bool _playbackSubscribed;
    private bool _isStoppingSession;
    private bool _isInitializingSession;
    private bool _isPreparingSession;

    // Unified frame-driven animation state (0..1).
    private double _drawerProgress;
    private double _drawerFrom;
    private double _drawerTarget;
    private double _drawerElapsedMs = StageTransitionDurationMs;

    private double _lyricsProgress;
    private double _lyricsFrom;
    private double _lyricsTarget;
    private double _lyricsElapsedMs = StageTransitionDurationMs;

    private double _metadataTransitionProgress = 1;
    private double _metadataTransitionElapsedMs = ContentTransitionDurationMs;

    private double _upcomingTransitionProgress = 1;
    private double _upcomingTransitionElapsedMs = ContentTransitionDurationMs;

    private bool _layoutAnimationActive;
    private int _layoutAnimationRevision;
    private TimeSpan? _lastAnimationFrame;
    private string? _lastTrackId;
    private string? _lastChannelId;

    internal HitsIntro IntroOverlay => HitsIntroOverlay;
    internal bool IsScheduleDrawerOpen => _isScheduleDrawerOpen;
    internal bool IsLyricsModeOpen => _isLyricsModeOpen;
    internal bool? LayoutAnimationsEnabledOverride { get; set; }

    public HitsStatusPage()
        : this(App.Services.Hits, App.Services.Playback, App.Services.SettingsService) { }

    internal HitsStatusPage(
        HitsStatusViewModel viewModel,
        PlaybackViewModel? playbackViewModel = null,
        ISettingsService? settingsService = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _playbackViewModel = playbackViewModel;
        _settingsService = settingsService;
        DataContext = _viewModel;

        CoverButton.RenderTransform = _coverPauseScale;
        CoverViewbox.RenderTransform = _coverStateScale;
        NowPlayingColumn.RenderTransform = _playerOffset;
        ScheduleDrawerHost.RenderTransform = _drawerOffset;
        RadioLyricsContainer.RenderTransform = _lyricsOffset;
        TrackMetadataPanel.RenderTransform = _metadataOffset;
        UpcomingList.RenderTransform = _upcomingOffset;

        _lastTrackId = _viewModel.CurrentTrack?.Track.Id;
        _lastChannelId = _viewModel.SelectedChannelId;

        ConfigureMotionTransitions();
        SyncLocalizedLabels();
        SyncLyricsChromeState();
        ApplyLayoutState();

        Loaded += HitsStatusPage_Loaded;
        Unloaded += HitsStatusPage_Unloaded;
        SizeChanged += (_, _) =>
        {
            ApplyLayoutState();
            if (_isVolumePopoverOpen)
            {
                UpdateVolumePopoverPosition();
            }
        };
        RadioVolumePopover.SizeChanged += (_, _) =>
        {
            if (_isVolumePopoverOpen)
            {
                UpdateVolumePopoverPosition();
            }
        };
        AddHandler(KeyDownEvent, HitsStatusPage_KeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, HitsStatusPage_PointerPressed, RoutingStrategies.Tunnel);
    }

    private bool ShouldAnimateLayout => LayoutAnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled;

    private double EffectiveLyricsPosition => _playbackViewModel is null
        ? 0
        : Math.Max(0, _playbackViewModel.PositionSeconds - _playbackViewModel.LyricsOffsetSeconds);

    private async void HitsStatusPage_Loaded(object? sender, RoutedEventArgs e)
        => await StartSessionAsync();

    internal async Task StartSessionAsync()
    {
        if (_loadCancellation is not null)
        {
            return;
        }

        _isStoppingSession = false;
        _isInitializingSession = true;
        var cancellation = _loadCancellation = new CancellationTokenSource();
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        MotionPreferences.Changed += MotionPreferences_Changed;
        AttachPlaybackAndSettingsListeners();

        ConfigureMotionTransitions();
        ApplyLyricsDisplaySettings();
        SyncLocalizedLabels();
        SyncLyricsChromeState();
        UpdateCoverScale();
        UpdateLiveDotPulseState();
        ApplyLayoutState();

        // Play the matte HITS entrance immediately while initialization runs in parallel.
        HitsIntroOverlay.Play();

        _tickTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => _viewModel.Tick());
        _tickTimer.Start();

        _lyricsReturnTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(LyricsReturnSeconds)
        };
        _lyricsReturnTimer.Tick += (_, _) =>
        {
            _lyricsReturnTimer?.Stop();
            RadioLyricsStageHost.EndManualBrowse();
        };

        try
        {
            await _viewModel.InitializeAsync(cancellation.Token);
            if (!ReferenceEquals(_loadCancellation, cancellation)
                || cancellation.IsCancellationRequested
                || _isStoppingSession)
            {
                return;
            }

            _isInitializingSession = false;
            await TryPrepareSessionIfReadyAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            PrismWave_WinUI.Infrastructure.StartupLog.Write("HITS page init failed", exception);
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, cancellation))
            {
                _isInitializingSession = false;
            }
        }
    }

    private async Task TryPrepareSessionIfReadyAsync(CancellationTokenSource? expectedCancellation = null)
    {
        if (_loadCancellation is null
            || _isStoppingSession
            || _isPreparingSession
            || !_viewModel.IsAvailable
            || _viewModel.IsSessionActive)
        {
            return;
        }

        if (expectedCancellation is not null
            && (!ReferenceEquals(_loadCancellation, expectedCancellation) || expectedCancellation.IsCancellationRequested))
        {
            return;
        }

        var activeCancellation = _loadCancellation;
        _isPreparingSession = true;
        try
        {
            await _viewModel.PrepareHitsSessionCommand.ExecuteAsync(null);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            PrismWave_WinUI.Infrastructure.StartupLog.Write("HITS session prepare failed", exception);
        }
        finally
        {
            _isPreparingSession = false;
        }

        if ((_isStoppingSession || !ReferenceEquals(_loadCancellation, activeCancellation))
            && _viewModel.IsSessionActive)
        {
            _viewModel.EndHitsSessionCommand.Execute(null);
        }
    }

    private void HitsStatusPage_Unloaded(object? sender, RoutedEventArgs e) => StopSession();

    internal void StopSession()
    {
        _isStoppingSession = true;
        _isInitializingSession = false;
        DetachUiResources();
        _viewModel.EndHitsSessionCommand.Execute(null);
    }

    private void DetachUiResources()
    {
        var cancellation = _loadCancellation;
        _loadCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();

        StopLayoutAnimation();
        SetVolumePopoverOpen(false);
        RadioAudioQualityBadge.IsExpanded = false;
        HitsIntroOverlay.Stop();

        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        MotionPreferences.Changed -= MotionPreferences_Changed;
        DetachPlaybackAndSettingsListeners();

        _tickTimer?.Stop();
        _tickTimer = null;

        _lyricsReturnTimer?.Stop();
        _lyricsReturnTimer = null;

        StopLiveDotPulse();
    }

    private void AttachPlaybackAndSettingsListeners()
    {
        if (_playbackSubscribed)
        {
            return;
        }

        _playbackSubscribed = true;
        if (_playbackViewModel is not null)
        {
            _playbackViewModel.PropertyChanged += PlaybackViewModel_PropertyChanged;
            _playbackViewModel.Lyrics.CollectionChanged += Lyrics_CollectionChanged;
        }

        if (_settingsService is not null)
        {
            _settingsService.SettingsChanged += SettingsService_SettingsChanged;
        }
    }

    private void DetachPlaybackAndSettingsListeners()
    {
        if (!_playbackSubscribed)
        {
            return;
        }

        _playbackSubscribed = false;
        if (_playbackViewModel is not null)
        {
            _playbackViewModel.PropertyChanged -= PlaybackViewModel_PropertyChanged;
            _playbackViewModel.Lyrics.CollectionChanged -= Lyrics_CollectionChanged;
        }

        if (_settingsService is not null)
        {
            _settingsService.SettingsChanged -= SettingsService_SettingsChanged;
        }
    }

    // -------------------------------------------------------------------------
    // Three-State Layout Orchestration (State 1: Centered, State 2: Drawer, State 3: Lyrics)
    // -------------------------------------------------------------------------

    internal void ToggleScheduleDrawer() => SetScheduleDrawerOpen(!_isScheduleDrawerOpen);

    internal void ToggleLyricsMode() => SetLyricsModeOpen(!_isLyricsModeOpen);

    internal void SetScheduleDrawerOpen(bool isOpen)
    {
        // Hard rule: Schedule Drawer is strictly forbidden while in Lyrics Mode.
        if (isOpen && _isLyricsModeOpen)
        {
            return;
        }

        if (_isScheduleDrawerOpen == isOpen)
        {
            return;
        }

        _isScheduleDrawerOpen = isOpen;
        SetVolumePopoverOpen(false);
        BeginStageTransition();
    }

    internal void SetLyricsModeOpen(bool isOpen)
    {
        if (_isLyricsModeOpen == isOpen)
        {
            return;
        }

        _isLyricsModeOpen = isOpen;
        SetVolumePopoverOpen(false);
        if (isOpen)
        {
            // Entering Lyrics Mode immediately closes the Schedule Drawer and locks it out.
            _isScheduleDrawerOpen = false;
        }

        RadioLyricsButton.Classes.Set("radioActionActive", isOpen);
        ChannelPillButton.Classes.Set("lyricsLocked", isOpen);
        SyncLyricsChromeState();
        BeginStageTransition();
        if (isOpen)
        {
            RefreshLyricsStage(LyricsPositionUpdateKind.TrackChanged);
            Dispatcher.UIThread.Post(() =>
            {
                if (_isLyricsModeOpen)
                {
                    SyncLyricsChromeState();
                    RefreshLyricsStage(LyricsPositionUpdateKind.TrackChanged);
                }
            }, DispatcherPriority.Render);
        }
    }

    private void BeginStageTransition()
    {
        var targetDrawer = _isScheduleDrawerOpen ? 1d : 0d;
        var targetLyrics = _isLyricsModeOpen ? 1d : 0d;

        if (!ShouldAnimateLayout || TopLevel.GetTopLevel(this) is null)
        {
            _drawerFrom = _drawerTarget = _drawerProgress = targetDrawer;
            _drawerElapsedMs = StageTransitionDurationMs;
            _lyricsFrom = _lyricsTarget = _lyricsProgress = targetLyrics;
            _lyricsElapsedMs = StageTransitionDurationMs;
            ApplyLayoutState();
            return;
        }

        if (Math.Abs(_drawerTarget - targetDrawer) > 0.0001 || Math.Abs(_drawerProgress - targetDrawer) > 0.0001)
        {
            _drawerFrom = _drawerProgress;
            _drawerTarget = targetDrawer;
            _drawerElapsedMs = 0;
        }

        if (Math.Abs(_lyricsTarget - targetLyrics) > 0.0001 || Math.Abs(_lyricsProgress - targetLyrics) > 0.0001)
        {
            _lyricsFrom = _lyricsProgress;
            _lyricsTarget = targetLyrics;
            _lyricsElapsedMs = 0;
        }

        EnsureLayoutAnimationRunning();
    }

    private void TriggerTrackTransition()
    {
        if (!ShouldAnimateLayout || TopLevel.GetTopLevel(this) is null)
        {
            _metadataTransitionProgress = 1;
            _metadataTransitionElapsedMs = ContentTransitionDurationMs;
            ApplyContentTransitions();
            return;
        }

        _metadataTransitionProgress = 0;
        _metadataTransitionElapsedMs = 0;
        ApplyContentTransitions();
        EnsureLayoutAnimationRunning();
    }

    private void TriggerChannelTransition()
    {
        if (!ShouldAnimateLayout || TopLevel.GetTopLevel(this) is null)
        {
            _metadataTransitionProgress = 1;
            _metadataTransitionElapsedMs = ContentTransitionDurationMs;
            _upcomingTransitionProgress = 1;
            _upcomingTransitionElapsedMs = ContentTransitionDurationMs;
            ApplyContentTransitions();
            return;
        }

        _metadataTransitionProgress = 0;
        _metadataTransitionElapsedMs = 0;
        _upcomingTransitionProgress = 0;
        _upcomingTransitionElapsedMs = 0;
        ApplyContentTransitions();
        EnsureLayoutAnimationRunning();
    }

    private void EnsureLayoutAnimationRunning()
    {
        if (_layoutAnimationActive)
        {
            return;
        }

        if (TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            SnapAllTransitions();
            return;
        }

        _layoutAnimationActive = true;
        _lastAnimationFrame = null;
        ScheduleLayoutFrame(topLevel, ++_layoutAnimationRevision);
    }

    private void StopLayoutAnimation()
    {
        ++_layoutAnimationRevision;
        _layoutAnimationActive = false;
        _lastAnimationFrame = null;
    }

    private void SnapAllTransitions()
    {
        StopLayoutAnimation();
        _drawerFrom = _drawerTarget = _drawerProgress = _isScheduleDrawerOpen ? 1d : 0d;
        _drawerElapsedMs = StageTransitionDurationMs;
        _lyricsFrom = _lyricsTarget = _lyricsProgress = _isLyricsModeOpen ? 1d : 0d;
        _lyricsElapsedMs = StageTransitionDurationMs;
        _metadataTransitionProgress = 1;
        _metadataTransitionElapsedMs = ContentTransitionDurationMs;
        _upcomingTransitionProgress = 1;
        _upcomingTransitionElapsedMs = ContentTransitionDurationMs;
        ApplyLayoutState();
        ApplyContentTransitions();
    }

    private void ScheduleLayoutFrame(TopLevel topLevel, int revision)
    {
        topLevel.RequestAnimationFrame(timestamp =>
        {
            if (!_layoutAnimationActive || revision != _layoutAnimationRevision)
            {
                return;
            }

            if (!ShouldAnimateLayout)
            {
                SnapAllTransitions();
                return;
            }

            var deltaMs = _lastAnimationFrame is { } prev
                ? Math.Clamp((timestamp - prev).TotalMilliseconds, 0, MaxAnimationDeltaMs)
                : 0;
            _lastAnimationFrame = timestamp;

            var stillRunning = false;

            if (_drawerElapsedMs < StageTransitionDurationMs)
            {
                _drawerElapsedMs = Math.Min(StageTransitionDurationMs, _drawerElapsedMs + deltaMs);
                var t = EaseOutCubic(_drawerElapsedMs / StageTransitionDurationMs);
                _drawerProgress = _drawerFrom + (_drawerTarget - _drawerFrom) * t;
                if (_drawerElapsedMs < StageTransitionDurationMs) stillRunning = true;
                else _drawerProgress = _drawerTarget;
            }

            if (_lyricsElapsedMs < StageTransitionDurationMs)
            {
                _lyricsElapsedMs = Math.Min(StageTransitionDurationMs, _lyricsElapsedMs + deltaMs);
                var t = EaseOutCubic(_lyricsElapsedMs / StageTransitionDurationMs);
                _lyricsProgress = _lyricsFrom + (_lyricsTarget - _lyricsFrom) * t;
                if (_lyricsElapsedMs < StageTransitionDurationMs) stillRunning = true;
                else _lyricsProgress = _lyricsTarget;
            }

            if (_metadataTransitionElapsedMs < ContentTransitionDurationMs)
            {
                _metadataTransitionElapsedMs = Math.Min(ContentTransitionDurationMs, _metadataTransitionElapsedMs + deltaMs);
                _metadataTransitionProgress = EaseOutCubic(_metadataTransitionElapsedMs / ContentTransitionDurationMs);
                if (_metadataTransitionElapsedMs < ContentTransitionDurationMs) stillRunning = true;
                else _metadataTransitionProgress = 1;
            }

            if (_upcomingTransitionElapsedMs < ContentTransitionDurationMs)
            {
                _upcomingTransitionElapsedMs = Math.Min(ContentTransitionDurationMs, _upcomingTransitionElapsedMs + deltaMs);
                _upcomingTransitionProgress = EaseOutCubic(_upcomingTransitionElapsedMs / ContentTransitionDurationMs);
                if (_upcomingTransitionElapsedMs < ContentTransitionDurationMs) stillRunning = true;
                else _upcomingTransitionProgress = 1;
            }

            ApplyLayoutState();
            ApplyContentTransitions();

            if (stillRunning && TopLevel.GetTopLevel(this) is { } nextTopLevel)
            {
                ScheduleLayoutFrame(nextTopLevel, revision);
            }
            else
            {
                _layoutAnimationActive = false;
                _lastAnimationFrame = null;
            }
        });
    }

    private void ApplyLayoutState()
    {
        var viewportWidth = Bounds.Width > 0 ? Bounds.Width : 1440;

        // Borderless floating schedule panel scales gracefully across 1280/1440/1600/1920 (430..540 DIP)
        // with a dedicated 56 DIP right band for the borderless '>' arrow and generous non-occlusion gap.
        var drawerWidth = Math.Round(Math.Clamp(viewportWidth * 0.35, 430, 540));
        if (Math.Abs(ScheduleDrawerHost.Width - drawerWidth) > 0.5)
        {
            ScheduleDrawerHost.Width = drawerWidth;
        }

        // Exact FullPlay 42* / 58* column math (Margin="76,108,40,30", ColumnSpacing="40").
        var fullPlayInnerWidth = Math.Max(0, viewportWidth - 76 - 40 - 40);
        var fullPlayLeftTrackWidth = Math.Max(416, fullPlayInnerWidth * 0.42);
        var lyricsLeft = 76 + fullPlayLeftTrackWidth + 40;

        // Target player horizontal centers for all 3 states:
        var center1 = viewportWidth / 2.0;
        var center2 = Math.Max(220, (viewportWidth - drawerWidth) / 2.0);
        var center3 = 76 + fullPlayLeftTrackWidth / 2.0;

        // Player column width keeps full 460 DIP whenever space permits, shrinking smoothly on compact screens.
        var maxWidthForState2 = Math.Max(320, viewportWidth - drawerWidth - 64);
        var maxWidthForState3 = Math.Max(320, fullPlayLeftTrackWidth);
        var width1 = Math.Clamp(viewportWidth - 120, 320, 460);
        var width2 = Math.Min(460, maxWidthForState2);
        var width3 = Math.Min(460, maxWidthForState3);
        var targetWidth = width1 + (width2 - width1) * _drawerProgress + (width3 - width1) * _lyricsProgress;
        if (Math.Abs(NowPlayingColumn.Width - targetWidth) > 0.5)
        {
            NowPlayingColumn.Width = targetWidth;
        }

        // Smooth compositor translation from exact screen center -> non-occluding left space or FullPlay 42* column.
        _playerOffset.X = (center2 - center1) * _drawerProgress + (center3 - center1) * _lyricsProgress;

        // Subtle cover scale down in State 2 (0.92) & State 3 (0.92) while staying locked on the centerline.
        var coverStateScale = Math.Clamp(1.0 - 0.08 * _drawerProgress - 0.08 * _lyricsProgress, 0.88, 1.0);
        _coverStateScale.ScaleX = coverStateScale;
        _coverStateScale.ScaleY = coverStateScale;

        // Schedule Drawer slide & visibility (strictly hidden & disabled in State 1 and State 3 Lyrics Mode).
        var drawerActive = _isScheduleDrawerOpen && !_isLyricsModeOpen;
        _drawerOffset.X = drawerWidth * (1.0 - _drawerProgress);
        ScheduleDrawerHost.Opacity = _drawerProgress;
        ScheduleDrawerHost.IsVisible = _drawerProgress > 0.001;
        ScheduleDrawerHost.IsHitTestVisible = drawerActive && _drawerProgress > 0.5;
        ScheduleDrawerCloseButton.IsEnabled = drawerActive;
        ScheduleDrawerCloseButton.IsVisible = drawerActive && _drawerProgress > 0.01;

        // Right-edge borderless '<' arrow: strictly hidden & disabled in Lyrics Mode and when Drawer is open.
        var arrowVisibilityProgress = 1.0 - Math.Clamp(Math.Max(_drawerProgress, _lyricsProgress), 0, 1);
        var arrowAvailable = !_isLyricsModeOpen && !_isScheduleDrawerOpen;
        ScheduleDrawerToggleButton.IsEnabled = arrowAvailable;
        ScheduleDrawerToggleButton.IsVisible = arrowAvailable && arrowVisibilityProgress > 0.01;
        ScheduleDrawerToggleButton.IsHitTestVisible = arrowAvailable && arrowVisibilityProgress > 0.5;
        ScheduleDrawerToggleButton.Opacity = arrowVisibilityProgress;

        // State 3 Lyrics Stage: exact FullPlay right 58* column (Margin="lyricsLeft,108,40,30").
        var lyricsMargin = new Thickness(Math.Max(480, lyricsLeft), 108, 40, 30);
        if (RadioLyricsContainer.Margin != lyricsMargin)
        {
            RadioLyricsContainer.Margin = lyricsMargin;
        }

        _lyricsOffset.X = 36 * (1.0 - _lyricsProgress);
        RadioLyricsContainer.Opacity = _lyricsProgress;
        RadioLyricsContainer.IsVisible = _lyricsProgress > 0.001;
        RadioLyricsContainer.IsHitTestVisible = _isLyricsModeOpen && _lyricsProgress > 0.5;

        if (_isVolumePopoverOpen)
        {
            UpdateVolumePopoverPosition();
        }
    }

    private void ApplyContentTransitions()
    {
        TrackMetadataPanel.Opacity = 0.72 + 0.28 * _metadataTransitionProgress;
        _metadataOffset.Y = 10 * (1.0 - _metadataTransitionProgress);

        UpcomingList.Opacity = 0.65 + 0.35 * _upcomingTransitionProgress;
        _upcomingOffset.X = 14 * (1.0 - _upcomingTransitionProgress);
    }

    private static double EaseOutCubic(double t)
    {
        var clamped = Math.Clamp(t, 0, 1);
        return 1.0 - Math.Pow(1.0 - clamped, 3.0);
    }

    // -------------------------------------------------------------------------
    // ViewModel, Lyrics & Motion Listeners
    // -------------------------------------------------------------------------

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyViewModelPropertyChanged(e.PropertyName));
            return;
        }

        ApplyViewModelPropertyChanged(e.PropertyName);
    }

    private void ApplyViewModelPropertyChanged(string? propertyName)
    {
        if (propertyName is nameof(HitsStatusViewModel.IsAvailable)
            or nameof(HitsStatusViewModel.CurrentTrack)
            or nameof(HitsStatusViewModel.Status))
        {
            if (_loadCancellation is not null
                && !_isInitializingSession
                && !_isStoppingSession
                && !_isPreparingSession
                && _viewModel.IsAvailable
                && !_viewModel.IsSessionActive)
            {
                _ = TryPrepareSessionIfReadyAsync(_loadCancellation);
            }
        }

        if (propertyName is nameof(HitsStatusViewModel.IsPaused)
            or nameof(HitsStatusViewModel.IsSessionActive)
            or nameof(HitsStatusViewModel.IsLivePlaying))
        {
            UpdateCoverScale();
        }

        if (propertyName is nameof(HitsStatusViewModel.ShowLiveDot)
            or nameof(HitsStatusViewModel.IsSessionActive))
        {
            UpdateLiveDotPulseState();
        }

        if (propertyName == nameof(HitsStatusViewModel.SelectedChannelId))
        {
            var nextChannel = _viewModel.SelectedChannelId;
            if (!string.Equals(_lastChannelId, nextChannel, StringComparison.Ordinal))
            {
                _lastChannelId = nextChannel;
                TriggerChannelTransition();
            }
        }

        if (propertyName == nameof(HitsStatusViewModel.CurrentTrack))
        {
            var nextTrackId = _viewModel.CurrentTrack?.Track.Id;
            if (!string.Equals(_lastTrackId, nextTrackId, StringComparison.Ordinal))
            {
                _lastTrackId = nextTrackId;
                TriggerTrackTransition();
            }
        }
    }

    private void PlaybackViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_playbackViewModel is null)
        {
            return;
        }

        void Handle()
        {
            if (e.PropertyName == nameof(PlaybackViewModel.CurrentTrack))
            {
                SyncLyricsChromeState();
                RefreshLyricsStage(LyricsPositionUpdateKind.TrackChanged);
            }
            else if (e.PropertyName == nameof(PlaybackViewModel.IsPlaying))
            {
                RadioLyricsStageHost.UpdatePlaybackSample(
                    EffectiveLyricsPosition,
                    _playbackViewModel.IsPlaying,
                    LyricsPositionUpdateKind.PauseResume);
            }
            else if (e.PropertyName == nameof(PlaybackViewModel.PositionSeconds))
            {
                RadioLyricsStageHost.UpdatePlaybackSample(
                    EffectiveLyricsPosition,
                    _playbackViewModel.IsPlaying,
                    LyricsPositionUpdateKind.Sample);
            }
            else if (e.PropertyName == nameof(PlaybackViewModel.LyricsOffsetSeconds))
            {
                RadioLyricsStageHost.UpdatePlaybackSample(
                    EffectiveLyricsPosition,
                    _playbackViewModel.IsPlaying,
                    LyricsPositionUpdateKind.OffsetChanged);
            }
            else if (e.PropertyName is nameof(PlaybackViewModel.IsLyricsLoading)
                or nameof(PlaybackViewModel.ShowLyricsEmptyState)
                or nameof(PlaybackViewModel.LyricsEmptyMessage))
            {
                SyncLyricsChromeState();
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Handle();
        }
        else
        {
            Dispatcher.UIThread.Post(Handle);
        }
    }

    private void Lyrics_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_lyricsRefreshScheduled)
        {
            return;
        }

        _lyricsRefreshScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _lyricsRefreshScheduled = false;
            if (_loadCancellation is not null || IsLoaded)
            {
                SyncLyricsChromeState();
                RefreshLyricsStage(LyricsPositionUpdateKind.TrackChanged);
            }
        });
    }

    private void RefreshLyricsStage(LyricsPositionUpdateKind updateKind)
    {
        if (_playbackViewModel is null)
        {
            RadioLyricsStageHost.SetLyrics(Array.Empty<LyricLineModel>(), 0);
            return;
        }

        RadioLyricsStageHost.SetLyrics(
            _playbackViewModel.Lyrics.Select(line => line.Line).ToArray(),
            _playbackViewModel.Lyrics.Count + _playbackViewModel.LyricsOffsetSeconds.GetHashCode());
        RadioLyricsStageHost.UpdatePlaybackSample(
            EffectiveLyricsPosition,
            _playbackViewModel.IsPlaying,
            updateKind);
    }

    private void SyncLyricsChromeState()
    {
        var isLoading = _playbackViewModel?.IsLyricsLoading == true;
        RadioLyricsLoadingRing.IsActive = isLoading;
        RadioLyricsLoadingRing.IsVisible = isLoading;

        var showEmpty = _playbackViewModel is null || _playbackViewModel.ShowLyricsEmptyState;
        RadioLyricsEmptyPanel.IsVisible = showEmpty;
        RadioLyricsEmptyText.Text = _playbackViewModel?.LyricsEmptyMessage ?? ResolveLanguage() switch
        {
            "zh-TW" => "暫未找到歌詞",
            "en-US" => "No lyrics found",
            _ => "暂未找到歌词"
        };
    }

    private void SettingsService_SettingsChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyLyricsDisplaySettings();
            SyncLocalizedLabels();
            SyncLyricsChromeState();
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                ApplyLyricsDisplaySettings();
                SyncLocalizedLabels();
                SyncLyricsChromeState();
            });
        }
    }

    private void ApplyLyricsDisplaySettings()
    {
        var fontSize = _settingsService?.Current.LyricsFontSize
            ?? App.Services?.SettingsService?.Current.LyricsFontSize
            ?? LyricsDisplayDefaults.FontSize;
        RadioLyricsStageHost.LyricFontSize = LyricsDisplayDefaults.NormalizeFontSize(fontSize);
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => MotionPreferences_Changed(sender, e));
            return;
        }

        ConfigureMotionTransitions();
        UpdateCoverScale();
        UpdateLiveDotPulseState();
        if (!ShouldAnimateLayout)
        {
            SnapAllTransitions();
        }
    }

    private void ConfigureMotionTransitions()
    {
        Classes.Set("motion", MotionPreferences.AnimationsEnabled);
        _coverPauseScale.Transitions ??= new Transitions();
        _coverPauseScale.Transitions.Clear();
        LiveDot.Transitions?.Clear();

        if (!MotionPreferences.AnimationsEnabled)
        {
            return;
        }

        foreach (var property in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
        {
            _coverPauseScale.Transitions.Add(new DoubleTransition
            {
                Property = property,
                Duration = CoverScaleDuration,
                Easing = new SplineEasing(0.2, 0.7, 0.2, 1)
            });
        }

        LiveDot.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = Visual.OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(900),
                Easing = new SplineEasing(0.45, 0, 0.55, 1)
            }
        };
    }

    private void UpdateCoverScale()
    {
        var scale = _viewModel.IsSessionActive && !_viewModel.IsPaused ? 1.0 : CoverPausedScale;
        _coverPauseScale.ScaleX = scale;
        _coverPauseScale.ScaleY = scale;
    }

    private void UpdateLiveDotPulseState()
    {
        var shouldPulse = _loadCancellation is not null
            && _viewModel.ShowLiveDot
            && MotionPreferences.AnimationsEnabled;
        if (!shouldPulse)
        {
            StopLiveDotPulse();
            return;
        }

        if (_liveDotTimer is null)
        {
            _liveDotTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(950)
            };
            _liveDotTimer.Tick += (_, _) =>
            {
                _liveDotDimmed = !_liveDotDimmed;
                LiveDot.Opacity = _liveDotDimmed ? 0.38 : 1.0;
            };
        }

        if (!_liveDotTimer.IsEnabled)
        {
            _liveDotDimmed = false;
            LiveDot.Opacity = 1.0;
            _liveDotTimer.Start();
        }
    }

    private void StopLiveDotPulse()
    {
        _liveDotTimer?.Stop();
        _liveDotDimmed = false;
        LiveDot.Opacity = 1.0;
    }

    private string ResolveLanguage()
        => _settingsService?.Current.Language
           ?? App.Services?.SettingsService?.Current.Language
           ?? "zh-CN";

    private void SyncLocalizedLabels()
    {
        var lang = ResolveLanguage();
        UpcomingHeaderText.Text = lang switch
        {
            "zh-TW" => "接下來播出",
            "en-US" => "Up Next",
            _ => "接下来播出"
        };
        UpcomingEmptyText.Text = lang switch
        {
            "zh-TW" => "正在編排今日節目單…",
            "en-US" => "Preparing today's schedule…",
            _ => "正在编排今日节目单…"
        };
        RetryCurrentTrackButton.Content = lang switch
        {
            "zh-TW" => "重試",
            "en-US" => "Retry",
            _ => "重试"
        };

        var lyricsName = lang switch
        {
            "zh-TW" => "歌詞",
            "en-US" => "Lyrics",
            _ => "歌词"
        };
        global::Avalonia.Automation.AutomationProperties.SetName(RadioLyricsButton, lyricsName);

        var openDrawerName = lang switch
        {
            "zh-TW" => "展開節目單",
            "en-US" => "Show schedule",
            _ => "展开节目单"
        };
        global::Avalonia.Automation.AutomationProperties.SetName(ScheduleDrawerToggleButton, openDrawerName);

        var closeDrawerName = lang switch
        {
            "zh-TW" => "收起節目單",
            "en-US" => "Hide schedule",
            _ => "收起节目单"
        };
        global::Avalonia.Automation.AutomationProperties.SetName(ScheduleDrawerCloseButton, closeDrawerName);
    }

    // -------------------------------------------------------------------------
    // Input & Control Event Handlers
    // -------------------------------------------------------------------------

    private void HitsStatusPage_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is not Visual target)
        {
            return;
        }

        if (_isVolumePopoverOpen
            && target != RadioVolumePopover && !RadioVolumePopover.IsVisualAncestorOf(target)
            && target != RadioVolumeButton && !RadioVolumeButton.IsVisualAncestorOf(target))
        {
            SetVolumePopoverOpen(false);
        }

        if (RadioAudioQualityBadge.IsExpanded
            && target != RadioAudioQualityBadge && !RadioAudioQualityBadge.IsVisualAncestorOf(target))
        {
            RadioAudioQualityBadge.IsExpanded = false;
        }
    }

    private void HitsStatusPage_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        if (_isVolumePopoverOpen)
        {
            SetVolumePopoverOpen(false);
            RadioVolumeButton.Focus(NavigationMethod.Tab);
            e.Handled = true;
        }
        else if (RadioAudioQualityBadge.IsExpanded)
        {
            RadioAudioQualityBadge.IsExpanded = false;
            e.Handled = true;
        }
        else if (_isLyricsModeOpen)
        {
            SetLyricsModeOpen(false);
            RadioLyricsButton.Focus(NavigationMethod.Tab);
            e.Handled = true;
        }
        else if (_isScheduleDrawerOpen)
        {
            SetScheduleDrawerOpen(false);
            ScheduleDrawerToggleButton.Focus(NavigationMethod.Tab);
            e.Handled = true;
        }
    }

    private void ChannelPillButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_isLyricsModeOpen)
        {
            return;
        }

        ToggleScheduleDrawer();
    }

    private void ScheduleDrawerToggleButton_Click(object? sender, RoutedEventArgs e)
    {
        SetScheduleDrawerOpen(true);
    }

    private void ScheduleDrawerCloseButton_Click(object? sender, RoutedEventArgs e)
    {
        SetScheduleDrawerOpen(false);
    }

    private void LyricsButton_Click(object? sender, RoutedEventArgs e)
    {
        ToggleLyricsMode();
    }

    private void RadioLyricsStage_LyricInvoked(object? sender, LyricsLineInvokedEventArgs e)
    {
        // Live radio broadcast is strictly read-only; lyric lines never seek.
    }

    private void RadioLyricsStage_ManualBrowseChanged(object? sender, LyricsManualBrowseChangedEventArgs e)
    {
        if (!e.IsManualBrowsing || _lyricsReturnTimer is null)
        {
            return;
        }

        _lyricsReturnTimer.Stop();
        _lyricsReturnTimer.Start();
    }

    private void VolumeButton_Click(object? sender, RoutedEventArgs e)
    {
        SetVolumePopoverOpen(!_isVolumePopoverOpen);
    }

    private void Volume_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (Math.Abs(e.Delta.Y) < 0.001)
        {
            return;
        }

        var next = Math.Clamp(_viewModel.Volume + Math.Sign(e.Delta.Y) * 0.05, 0, 1);
        _viewModel.SetVolume(next);
        e.Handled = true;
    }

    private void VolumeSlider_ValueChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is not Slider slider)
        {
            return;
        }

        var next = Math.Clamp(slider.Value, 0d, 1d);
        if (Math.Abs(_viewModel.Volume - next) > 0.0005)
        {
            _viewModel.SetVolume(next);
        }
    }

    private void SetVolumePopoverOpen(bool isOpen)
    {
        if (_isVolumePopoverOpen == isOpen)
        {
            return;
        }

        _isVolumePopoverOpen = isOpen;
        RadioVolumeReveal.IsExpanded = isOpen;
        if (isOpen)
        {
            UpdateVolumePopoverPosition();
            Dispatcher.UIThread.Post(UpdateVolumePopoverPosition, DispatcherPriority.Render);
        }
    }

    private void UpdateVolumePopoverPosition()
    {
        if (RadioVolumeButton.TranslatePoint(default, this) is not { } origin
            || Bounds.Width <= 0
            || Bounds.Height <= 0)
        {
            return;
        }

        var popoverWidth = RadioVolumePopover.Bounds.Width;
        var popoverHeight = RadioVolumePopover.Bounds.Height;
        if (popoverWidth <= 0 || popoverHeight <= 0)
        {
            RadioVolumePopover.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            popoverWidth = RadioVolumePopover.DesiredSize.Width;
            popoverHeight = RadioVolumePopover.DesiredSize.Height;
        }

        var buttonCenterX = origin.X + RadioVolumeButton.Bounds.Width / 2;
        var left = Math.Clamp(buttonCenterX - popoverWidth / 2, 16, Math.Max(16, Bounds.Width - popoverWidth - 16));
        var top = Math.Max(16, origin.Y - popoverHeight - 10);
        Canvas.SetLeft(RadioVolumeReveal, left);
        Canvas.SetTop(RadioVolumeReveal, top);
    }

    private void BackButton_Click(object? sender, RoutedEventArgs e)
    {
        SetVolumePopoverOpen(false);
        App.Services?.Shell?.GoBackCommand.Execute(null);
    }

    /// <summary>Strips repetitive trailing " FM" from channel names inside the compact 4-channel pill.</summary>
    private sealed class StripChannelFmSuffixConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string raw || string.IsNullOrWhiteSpace(raw))
            {
                return value;
            }

            var trimmed = raw.Trim();
            return trimmed.EndsWith(" FM", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 3
                ? trimmed[..^3].TrimEnd()
                : trimmed;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
