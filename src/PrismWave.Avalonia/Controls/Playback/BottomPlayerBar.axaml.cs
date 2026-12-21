using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Controls.Media;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.ViewModels.Player;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Playback;

public partial class BottomPlayerBar : UserControl
{
    private enum ResponsiveMode
    {
        None,
        Wide,
        Medium,
        NarrowMedium,
        Compact
    }

    private sealed record PendingTrackCommit(
        int CommitRevision,
        TrackModel? NewTrack,
        bool HadPreviousTrack,
        Bitmap? OutgoingBitmap,
        string OutgoingTitle,
        string OutgoingSubtitle,
        int PreviousQueueIndex,
        int PreviousQueueCount,
        ulong PreviousQueueSignature,
        TrackTransitionDirection? ExplicitDirectionHint);

    private static readonly Color DefaultDockedBackground = Color.Parse("#FF212126");
    private static readonly Color FloatingBackground = Color.Parse("#3823232D");
    private static readonly Color DefaultDockedBorder = Color.Parse("#FF393940");
    private static readonly Color FloatingBorder = Color.Parse("#1FFFFFFF");

    private readonly ScaleTransform _outgoingCoverScale = new(1, 1);
    private readonly ScaleTransform _incomingCoverScale = new(1, 1);
    private readonly TranslateTransform _incomingCoverTranslate = new(0, 0);
    private readonly TranslateTransform _outgoingTextTranslate = new(0, 0);
    private readonly TranslateTransform _incomingTitleTranslate = new(0, 0);
    private readonly TranslateTransform _incomingSubtitleTranslate = new(0, 0);
    private readonly SolidColorBrush _morphBackgroundBrush = new(DefaultDockedBackground);
    private readonly SolidColorBrush _morphBorderBrush = new(DefaultDockedBorder);
    private readonly GradientStop _tintStopLead = new(Colors.Transparent, 0.0);
    private readonly GradientStop _tintStopMid = new(Colors.Transparent, 0.45);
    private readonly GradientStop _tintStopTail = new(Colors.Transparent, 1.0);
    private readonly LinearGradientBrush _ambientTintBrush;
    private readonly DispatcherTimer _loadingDebounceTimer;
    private TimeProvider _clock = TimeProvider.System;

    private ResponsiveMode _responsiveMode;
    private bool _attached;
    private bool _revealTransitioning;
    private bool _dockMorphing;
    private double _dockProgress;
    private PlaybackViewModel? _viewModel;
    private PlaybackViewModel? _subscribedViewModel;

    // Observed track & queue snapshot prior to the latest track switch.
    private TrackModel? _observedTrack;
    private string _observedTitle = string.Empty;
    private string _observedSubtitle = string.Empty;
    private string? _observedCoverPath;
    private int _observedQueueIndex = -1;
    private int _observedQueueCount;
    private ulong _observedQueueSignature;
    private Bitmap? _lastKnownCoverBitmap;

    // Direction hint from explicit Next/Previous clicks.
    private TrackTransitionDirection? _explicitDirectionHint;
    private long? _explicitDirectionHintAt;

    // Track-change transition state (monotonic revision prevents stale callbacks/ghosting).
    private PendingTrackCommit? _pendingTrackCommit;
    private int _pendingCommitRevision;
    private int _transitionRevision;
    private bool _trackTransitionActive;
    private TrackTransitionDirection _activeTransitionDirection;
    private bool _activeHasOutgoingCover;
    private bool _activeHasOutgoingText;
    private TimeSpan? _trackTransitionLastFrame;
    private double _trackTransitionElapsedMs;

    // Loading micro-debounce state (~120ms for track-switch loads).
    private long? _lastTrackSwitchTimestamp;
    private bool _loadingDebouncePending;

    // Floating glass ambient tint state (400ms crossfade, off-UI-thread extraction).
    private string? _extractedTintSource;
    private int _tintExtractionRevision;
    private CancellationTokenSource? _tintExtractionCts;
    private int _tintCrossfadeRevision;
    private bool _tintCrossfadeActive;
    private bool _tintCrossfadeDeferredByFreeze;
    private TimeSpan? _tintLastFrame;
    private double _tintElapsedMs;
    private Color _tintFromColor;
    private double _tintFromStrength;
    private Color _tintTargetColor;
    private double _tintTargetStrength;
    private Color _displayedTintColor;
    private double _displayedTintStrength;

    private bool? _animationsEnabledOverride;

    public BottomPlayerBar()
    {
        InitializeComponent();

        OutgoingArtwork.RenderTransform = _outgoingCoverScale;
        BarArtwork.RenderTransform = new TransformGroup
        {
            Children = { _incomingCoverScale, _incomingCoverTranslate }
        };
        OutgoingTrackTextStack.RenderTransform = _outgoingTextTranslate;
        TitleText.RenderTransform = _incomingTitleTranslate;
        SubtitleText.RenderTransform = _incomingSubtitleTranslate;

        _ambientTintBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops = { _tintStopLead, _tintStopMid, _tintStopTail }
        };
        AmbientTintLayer.Background = _ambientTintBrush;

        _loadingDebounceTimer = new DispatcherTimer
        {
            Interval = PlayerBarTrackTransition.LoadingDebounceDuration
        };
        _loadingDebounceTimer.Tick += LoadingDebounceTimer_Tick;

        CoverButton.PropertyChanged += CoverButton_PropertyChanged;
        AttachedToVisualTree += BottomPlayerBar_AttachedToVisualTree;
        DetachedFromVisualTree += BottomPlayerBar_DetachedFromVisualTree;
        DataContextChanged += BottomPlayerBar_DataContextChanged;
    }

    public static readonly StyledProperty<ICommand?> FullPlayCommandProperty =
        StyledProperty<ICommand?>.Register<BottomPlayerBar, ICommand?>(nameof(FullPlayCommand));

    public static readonly StyledProperty<ICommand?> QueueCommandProperty =
        StyledProperty<ICommand?>.Register<BottomPlayerBar, ICommand?>(nameof(QueueCommand));

    public static readonly StyledProperty<ICommand?> DockCommandProperty =
        AvaloniaProperty.Register<BottomPlayerBar, ICommand?>(nameof(DockCommand));

    public static readonly StyledProperty<string?> DockLabelProperty =
        AvaloniaProperty.Register<BottomPlayerBar, string?>(nameof(DockLabel));

    public ICommand? DockCommand
    {
        get => GetValue(DockCommandProperty);
        set => SetValue(DockCommandProperty, value);
    }

    public string? DockLabel
    {
        get => GetValue(DockLabelProperty);
        set => SetValue(DockLabelProperty, value);
    }

    public ICommand? FullPlayCommand
    {
        get => GetValue(FullPlayCommandProperty);
        set => SetValue(FullPlayCommandProperty, value);
    }

    public ICommand? QueueCommand
    {
        get => GetValue(QueueCommandProperty);
        set => SetValue(QueueCommandProperty, value);
    }

    internal RoundedSurface CoverSurface => CoverButton;
    internal StableCoverImage Artwork => BarArtwork;

    internal bool? AnimationsEnabledOverride
    {
        get => _animationsEnabledOverride;
        set
        {
            _animationsEnabledOverride = value;
            if (!AreAnimationsEnabled)
            {
                SnapTrackTransitionToRest();
                SnapAmbientTintToTarget();
            }
        }
    }

    internal Action<Action<TimeSpan>>? AnimationFrameSchedulerOverride { get; set; }

    internal TimeProvider ClockOverride
    {
        get => _clock;
        set => _clock = value ?? TimeProvider.System;
    }

    internal TrackTransitionDirection LastTransitionDirection { get; private set; }
    internal bool IsTrackTransitionRunning => _trackTransitionActive;
    internal bool IsAmbientTintTransitionRunning => _tintCrossfadeActive;
    internal bool IsLoadingDebouncePending => _loadingDebouncePending;
    internal Color AmbientTintColor => _displayedTintColor;
    internal double AmbientTintEffectiveAlpha =>
        _dockProgress * _displayedTintStrength * PlayerBarTrackTransition.MaxAmbientTintAlpha;

    private bool AreAnimationsEnabled => _animationsEnabledOverride ?? MotionPreferences.AnimationsEnabled;
    private bool IsTransitionFrozen => _revealTransitioning || _dockMorphing;

    private bool IsEffectivelyOpaque()
    {
        if (Opacity <= 0.001d) return false;
        foreach (var ancestor in this.GetVisualAncestors())
        {
            if (ancestor.Opacity <= 0.001d) return false;
        }

        return true;
    }

    internal void RefreshBackdrop()
    {
        if (Glass.IsEffectivelyVisible && !Glass.FreezeBackdrop) Glass.InvalidateVisual();
    }

    internal void SetRevealTransition(bool active, bool expanding, SKRectI? restingCaptureArea)
    {
        if (active) SnapTrackTransitionToRest();
        _revealTransitioning = active;
        UpdateTransitionFreeze(discardStale: active && expanding, restingCaptureArea: active ? restingCaptureArea : null);
    }

    /// <summary>
    /// Immediately settles any in-flight track-change cover/text animation so
    /// <see cref="SharedCoverLayer"/> or dock reveal transitions always capture clean resting visuals.
    /// </summary>
    internal void SnapTrackTransitionToRest()
    {
        ++_pendingCommitRevision;
        _pendingTrackCommit = null;
        ++_transitionRevision;
        _trackTransitionActive = false;
        _trackTransitionLastFrame = null;
        _trackTransitionElapsedMs = 0d;
        _activeHasOutgoingCover = false;
        _activeHasOutgoingText = false;

        OutgoingArtwork.IsVisible = false;
        OutgoingArtwork.Source = null;
        OutgoingArtwork.Opacity = 1d;
        _outgoingCoverScale.ScaleX = 1d;
        _outgoingCoverScale.ScaleY = 1d;

        BarArtwork.Opacity = 1d;
        _incomingCoverScale.ScaleX = 1d;
        _incomingCoverScale.ScaleY = 1d;
        _incomingCoverTranslate.X = 0d;

        OutgoingTrackTextStack.IsVisible = false;
        OutgoingTrackTextStack.Opacity = 1d;
        _outgoingTextTranslate.X = 0d;
        OutgoingTitleText.Text = string.Empty;
        OutgoingSubtitleText.Text = string.Empty;

        TitleText.Opacity = 1d;
        _incomingTitleTranslate.X = 0d;
        SubtitleText.Opacity = 1d;
        _incomingSubtitleTranslate.X = 0d;

        if (_viewModel is not null)
        {
            SyncObservedSnapshot(_viewModel);
        }
    }

    internal void SetDockProgress(double progress, SKRectI? morphCaptureArea = null)
    {
        progress = Math.Clamp(progress, 0d, 1d);
        _dockProgress = progress;
        var floating = progress > 0;
        var morphing = progress is > 0 and < 1;
        var startedMorph = morphing && !_dockMorphing;
        _dockMorphing = morphing;

        var floatingChanged = CollapseDock.IsVisible != floating;
        Classes.Set("floating", floating);
        Shadow.IsVisible = floating;
        Glass.IsVisible = floating;
        CollapseDock.IsVisible = floating;
        if (floatingChanged && Bounds.Width > 0) ApplyResponsiveState(Bounds.Width);
        Shadow.Opacity = progress * progress;
        Glass.Opacity = CollapseDock.Opacity = progress;
        if (morphing)
        {
            CollapseDock.Width = 34 * progress;
            CollapseDock.Margin = new Thickness(-VolumeRegion.Spacing * (1 - progress), 0, 0, 0);
            var dockedBg = ResolveThemeColor("PrismGlassBrush", DefaultDockedBackground);
            var dockedBorder = ResolveThemeColor("PrismCardBorderBrush", DefaultDockedBorder);
            _morphBackgroundBrush.Color = LerpColor(dockedBg, FloatingBackground, progress);
            _morphBorderBrush.Color = LerpColor(dockedBorder, FloatingBorder, progress);
            PlayerSurface.Background = _morphBackgroundBrush;
            PlayerSurface.BorderBrush = _morphBorderBrush;
            PlayerSurface.BorderThickness = new Thickness(progress, 1, progress, progress);
        }
        else
        {
            CollapseDock.ClearValue(WidthProperty);
            CollapseDock.ClearValue(MarginProperty);
            PlayerSurface.ClearValue(Border.BackgroundProperty);
            PlayerSurface.ClearValue(Border.BorderBrushProperty);
            PlayerSurface.ClearValue(Border.BorderThicknessProperty);
        }
        PlayerSurface.MinHeight = 100 - 8 * progress;
        PlayerSurface.Padding = new Thickness(22, 10 - 2 * progress);
        var radius = DockGlass.Radius * progress;
        Glass.CornerRadius = radius;
        Shadow.CornerRadius = morphing ? DockGlass.Radius : radius;
        PlayerSurface.CornerRadius = new CornerRadius(radius);
        AmbientTintLayer.CornerRadius = new CornerRadius(radius);
        var artworkRadius = 9 + 3 * progress;
        CoverButton.CornerRadius = new CornerRadius(artworkRadius);
        if (!morphing || Math.Abs(BarArtwork.CornerRadius - artworkRadius) >= 0.5)
            BarArtwork.CornerRadius = artworkRadius;
        VolumeDivider.Opacity = 1 - .45 * progress;
        TransportControls.Spacing = 12 - 2 * progress;

        UpdateTransitionFreeze(
            discardStale: startedMorph,
            restingCaptureArea: morphing ? morphCaptureArea : null);
        UpdateAmbientTintVisual();
    }

    private Color ResolveThemeColor(string key, Color fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is ISolidColorBrush brush
            ? brush.Color
            : fallback;

    private static Color LerpColor(Color from, Color to, double t) => Color.FromArgb(
        (byte)Math.Round(from.A + (to.A - from.A) * t),
        (byte)Math.Round(from.R + (to.R - from.R) * t),
        (byte)Math.Round(from.G + (to.G - from.G) * t),
        (byte)Math.Round(from.B + (to.B - from.B) * t));

    private void UpdateTransitionFreeze(bool discardStale, SKRectI? restingCaptureArea)
    {
        var frozen = IsTransitionFrozen;
        Glass.SetTransitionFreeze(frozen, discardStale: discardStale, restingCaptureArea: restingCaptureArea);
        Shadow.SetTransitionFreeze(frozen);

        if (frozen)
        {
            if (_tintCrossfadeActive)
            {
                ++_tintCrossfadeRevision;
                _tintCrossfadeActive = false;
                _tintLastFrame = null;
                _tintCrossfadeDeferredByFreeze = true;
            }
        }
        else if (_tintCrossfadeDeferredByFreeze)
        {
            _tintCrossfadeDeferredByFreeze = false;
            ResumeAmbientTintCrossfade();
        }
    }

    private void BottomPlayerBar_AttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = true;
        MotionPreferences.Changed += MotionPreferences_Changed;
        EnsureViewModelSubscription();
        if (_viewModel is not null)
        {
            SyncObservedSnapshot(_viewModel);
            SyncLoadingStateImmediate(_viewModel);
            RequestAmbientTintUpdate(_viewModel.CurrentCoverPath, allowCrossfade: false);
        }
    }

    private void BottomPlayerBar_DetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        MotionPreferences.Changed -= MotionPreferences_Changed;
        UnsubscribeViewModel();
        CancelLoadingDebounce();
        CancelTintExtraction();
        SnapTrackTransitionToRest();
        ++_tintCrossfadeRevision;
        _tintCrossfadeActive = false;
        _tintCrossfadeDeferredByFreeze = false;
        _tintLastFrame = null;
        _extractedTintSource = null;
        _lastKnownCoverBitmap = null;
    }

    private void BottomPlayerBar_DataContextChanged(object? sender, EventArgs e)
    {
        UnsubscribeViewModel();
        CancelLoadingDebounce();
        CancelTintExtraction();
        SnapTrackTransitionToRest();
        _explicitDirectionHint = null;
        _explicitDirectionHintAt = null;
        _lastTrackSwitchTimestamp = null;
        _extractedTintSource = null;
        _lastKnownCoverBitmap = null;

        _viewModel = DataContext as PlaybackViewModel;
        EnsureViewModelSubscription();

        if (_viewModel is not null)
        {
            SyncObservedSnapshot(_viewModel);
            SyncLoadingStateImmediate(_viewModel);
            RequestAmbientTintUpdate(_viewModel.CurrentCoverPath, allowCrossfade: false);
        }
        else
        {
            _observedTrack = null;
            _observedTitle = string.Empty;
            _observedSubtitle = string.Empty;
            _observedCoverPath = null;
            _observedQueueIndex = -1;
            _observedQueueCount = 0;
            _observedQueueSignature = 0UL;
            PlayPauseIcon.IsLoading = false;
            StatusText.Opacity = 1d;
            ApplyAmbientTintTarget(Colors.Transparent, 0d, allowCrossfade: false);
        }
    }

    private void EnsureViewModelSubscription()
    {
        if (_viewModel is null || ReferenceEquals(_subscribedViewModel, _viewModel)) return;
        UnsubscribeViewModel();
        _subscribedViewModel = _viewModel;
        _subscribedViewModel.PropertyChanged += ViewModel_PropertyChanged;
    }

    private void UnsubscribeViewModel()
    {
        if (_subscribedViewModel is null) return;
        _subscribedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _subscribedViewModel = null;
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => MotionPreferences_Changed(sender, e));
            return;
        }

        if (!AreAnimationsEnabled)
        {
            SnapTrackTransitionToRest();
            SnapAmbientTintToTarget();
        }
    }

    private void CoverButton_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // SharedCoverLayer hides CoverButton (Opacity = 0) when launching the 3D FullPlay cover flip.
        if (e.Property == OpacityProperty && _trackTransitionActive && CoverButton.Opacity <= 0.001d)
        {
            SnapTrackTransitionToRest();
        }
    }

    private void TrackRegion_Click(object? sender, RoutedEventArgs e)
    {
        // Settle before FullPlayCommand executes so SharedCoverLayer measures & captures clean resting artwork.
        SnapTrackTransitionToRest();
    }

    private void PreviousButton_Click(object? sender, RoutedEventArgs e)
    {
        RecordDirectionHint(TrackTransitionDirection.Previous);
    }

    private void NextButton_Click(object? sender, RoutedEventArgs e)
    {
        RecordDirectionHint(TrackTransitionDirection.Next);
    }

    private void RecordDirectionHint(TrackTransitionDirection direction)
    {
        var now = _clock.GetTimestamp();
        _explicitDirectionHint = direction;
        _explicitDirectionHintAt = now;
        _lastTrackSwitchTimestamp = now;
    }

    private TrackTransitionDirection? ConsumeDirectionHint()
    {
        var hint = _explicitDirectionHint;
        var timestamp = _explicitDirectionHintAt;
        _explicitDirectionHint = null;
        _explicitDirectionHintAt = null;
        if (hint is null || timestamp is null) return null;
        return _clock.GetElapsedTime(timestamp.Value) <= PlayerBarTrackTransition.DirectionHintWindow
            ? hint
            : null;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _viewModel) || _viewModel is null) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ViewModel_PropertyChanged(sender, e));
            return;
        }

        if (e.PropertyName == nameof(PlaybackViewModel.CurrentTrack))
        {
            HandleTrackChanged(_viewModel);
        }
        else if (e.PropertyName == nameof(PlaybackViewModel.CurrentSubtitle))
        {
            if (_pendingTrackCommit is { } pending)
            {
                CommitPendingTrackTransition(pending);
            }
            else
            {
                _observedSubtitle = _viewModel.CurrentSubtitle;
            }
        }
        else if (e.PropertyName == nameof(PlaybackViewModel.CurrentTitle))
        {
            if (_pendingTrackCommit is null)
            {
                _observedTitle = _viewModel.CurrentTitle;
            }
        }
        else if (e.PropertyName == nameof(PlaybackViewModel.CurrentCoverPath))
        {
            var nextCover = _viewModel.CurrentCoverPath;
            if (!string.Equals(_observedCoverPath, nextCover, StringComparison.OrdinalIgnoreCase))
            {
                _observedCoverPath = nextCover;
                RequestAmbientTintUpdate(nextCover, allowCrossfade: true);
            }
        }
        else if (e.PropertyName == nameof(PlaybackViewModel.IsLoading))
        {
            HandleLoadingChanged(_viewModel);
        }
        else if (e.PropertyName is nameof(PlaybackViewModel.Status)
                 or nameof(PlaybackViewModel.StatusLabel)
                 or nameof(PlaybackViewModel.HasError))
        {
            UpdateStatusTextPresentation(_viewModel);
        }
        else if (e.PropertyName == nameof(PlaybackViewModel.HasQueue) && _pendingTrackCommit is null)
        {
            CaptureQueueSnapshot(_viewModel);
        }
    }

    private void HandleTrackChanged(PlaybackViewModel viewModel)
    {
        var newTrack = viewModel.CurrentTrack;
        var previousTrack = _pendingTrackCommit is not null ? _pendingTrackCommit.NewTrack : _observedTrack;
        if (PlayerBarTrackTransition.IsSameLogicalTrack(previousTrack, newTrack))
        {
            if (_pendingTrackCommit is null)
            {
                _observedTrack = newTrack;
            }
            return;
        }

        // Arm the 120ms micro-debounce BEFORE PlaybackViewModel.Refresh() raises IsLoading.
        _lastTrackSwitchTimestamp = _clock.GetTimestamp();

        var hadPreviousTrack = previousTrack is not null;
        var outgoingBitmap = BarArtwork.Artwork
            ?? (OutgoingArtwork.Source as Bitmap)
            ?? _lastKnownCoverBitmap;
        var outgoingTitle = _pendingTrackCommit?.NewTrack?.Title
            ?? (string.IsNullOrEmpty(_observedTitle) ? TitleText.Text ?? string.Empty : _observedTitle);
        var outgoingSubtitle = _pendingTrackCommit?.NewTrack is { } priorPending
            ? FormatTrackSubtitle(priorPending)
            : (string.IsNullOrEmpty(_observedSubtitle) ? SubtitleText.Text ?? string.Empty : _observedSubtitle);
        var hint = ConsumeDirectionHint();
        var commitRevision = ++_pendingCommitRevision;

        var pending = new PendingTrackCommit(
            CommitRevision: commitRevision,
            NewTrack: newTrack,
            HadPreviousTrack: hadPreviousTrack,
            OutgoingBitmap: outgoingBitmap,
            OutgoingTitle: outgoingTitle,
            OutgoingSubtitle: outgoingSubtitle,
            PreviousQueueIndex: _observedQueueIndex,
            PreviousQueueCount: _observedQueueCount,
            PreviousQueueSignature: _observedQueueSignature,
            ExplicitDirectionHint: hint);
        _pendingTrackCommit = pending;

        // Immediately pin the outgoing cover snapshot so BarArtwork.SourcePath updating
        // later in the same Refresh() cycle can never flash the music-note placeholder.
        if (AreAnimationsEnabled && _attached && IsEffectivelyVisible && IsEffectivelyOpaque() && !IsTransitionFrozen)
        {
            ++_transitionRevision;
            _trackTransitionActive = false;

            if (outgoingBitmap is not null)
            {
                OutgoingArtwork.Source = outgoingBitmap;
                OutgoingArtwork.Opacity = 1d;
                _outgoingCoverScale.ScaleX = 1d;
                _outgoingCoverScale.ScaleY = 1d;
                OutgoingArtwork.IsVisible = true;
            }

            if (hadPreviousTrack && !string.IsNullOrEmpty(outgoingTitle))
            {
                OutgoingTitleText.Text = outgoingTitle;
                OutgoingSubtitleText.Text = outgoingSubtitle;
                OutgoingSubtitleText.IsVisible = SubtitleText.IsVisible && !string.IsNullOrEmpty(outgoingSubtitle);
                OutgoingTrackTextStack.Opacity = 1d;
                _outgoingTextTranslate.X = 0d;
                OutgoingTrackTextStack.IsVisible = true;
                TitleText.Opacity = 0d;
                SubtitleText.Opacity = 0d;
            }
        }

        // Fallback commit in case CurrentTrack is updated outside PlaybackViewModel.Refresh()
        // (e.g., direct property updates that do not raise CurrentSubtitle).
        Dispatcher.UIThread.Post(() =>
        {
            if (_pendingTrackCommit is { } current && current.CommitRevision == commitRevision)
            {
                CommitPendingTrackTransition(current);
            }
        }, DispatcherPriority.Send);
    }

    private void CommitPendingTrackTransition(PendingTrackCommit pending)
    {
        if (_viewModel is null || !ReferenceEquals(_pendingTrackCommit, pending)) return;
        _pendingTrackCommit = null;

        var currentQueueIndex = FindCurrentQueueIndex(_viewModel);
        var currentQueueCount = _viewModel.Queue.Count;
        var currentQueueSignature = PlayerBarTrackTransition.ComputeQueueSignature(_viewModel.Queue);

        var direction = PlayerBarTrackTransition.ResolveDirection(
            explicitHint: pending.ExplicitDirectionHint,
            previousQueueIndex: pending.PreviousQueueIndex,
            currentQueueIndex: currentQueueIndex,
            previousQueueCount: pending.PreviousQueueCount,
            currentQueueCount: currentQueueCount,
            previousQueueSignature: pending.PreviousQueueSignature,
            currentQueueSignature: currentQueueSignature,
            hadPreviousTrack: pending.HadPreviousTrack);

        LastTransitionDirection = direction;
        _observedTrack = pending.NewTrack;
        _observedTitle = _viewModel.CurrentTitle;
        _observedSubtitle = _viewModel.CurrentSubtitle;
        _observedQueueIndex = currentQueueIndex;
        _observedQueueCount = currentQueueCount;
        _observedQueueSignature = currentQueueSignature;

        var nextCoverPath = _viewModel.CurrentCoverPath;
        if (!string.Equals(_observedCoverPath, nextCoverPath, StringComparison.OrdinalIgnoreCase))
        {
            _observedCoverPath = nextCoverPath;
            RequestAmbientTintUpdate(nextCoverPath, allowCrossfade: true);
        }

        var topLevel = TopLevel.GetTopLevel(this);
        var isMinimized = topLevel is Window { WindowState: WindowState.Minimized };
        var canAnimate = AreAnimationsEnabled
            && _attached
            && IsEffectivelyVisible
            && IsEffectivelyOpaque()
            && !isMinimized
            && !IsTransitionFrozen
            && CoverButton.Opacity > 0.001d
            && (topLevel is not null || AnimationFrameSchedulerOverride is not null);
        if (!canAnimate)
        {
            SnapTrackTransitionToRest();
            return;
        }

        var hasOutgoingCover = pending.OutgoingBitmap is not null;
        var hasOutgoingText = pending.HadPreviousTrack && !string.IsNullOrEmpty(pending.OutgoingTitle);

        if (hasOutgoingCover)
        {
            OutgoingArtwork.Source = pending.OutgoingBitmap;
        }
        else
        {
            OutgoingArtwork.Source = null;
            OutgoingArtwork.IsVisible = false;
        }

        if (hasOutgoingText)
        {
            OutgoingTitleText.Text = pending.OutgoingTitle;
            OutgoingSubtitleText.Text = pending.OutgoingSubtitle;
            OutgoingSubtitleText.IsVisible = SubtitleText.IsVisible && !string.IsNullOrEmpty(pending.OutgoingSubtitle);
        }
        else
        {
            OutgoingTrackTextStack.IsVisible = false;
        }

        var revision = ++_transitionRevision;
        _trackTransitionActive = true;
        _activeTransitionDirection = direction;
        _activeHasOutgoingCover = hasOutgoingCover;
        _activeHasOutgoingText = hasOutgoingText;
        _trackTransitionLastFrame = null;
        _trackTransitionElapsedMs = 0d;

        ApplyTrackTransitionPose(PlayerBarTrackTransition.EvaluatePose(
            0d, direction, hasOutgoingCover, hasOutgoingText));
        RequestTrackTransitionFrame(topLevel, revision);
    }

    private void RequestTrackTransitionFrame(TopLevel? topLevel, int revision)
    {
        void OnFrame(TimeSpan timestamp)
        {
            AdvanceTrackTransitionFrame(timestamp, revision);
            if (_trackTransitionActive && revision == _transitionRevision)
            {
                RequestTrackTransitionFrame(topLevel, revision);
            }
        }

        if (AnimationFrameSchedulerOverride is { } schedule)
        {
            schedule(OnFrame);
        }
        else if (topLevel is not null)
        {
            topLevel.RequestAnimationFrame(OnFrame);
        }
        else
        {
            SnapTrackTransitionToRest();
        }
    }

    private void AdvanceTrackTransitionFrame(TimeSpan timestamp, int revision)
    {
        if (!_trackTransitionActive || revision != _transitionRevision) return;
        if (!_attached
            || !IsEffectivelyVisible
            || !IsEffectivelyOpaque()
            || !AreAnimationsEnabled
            || IsTransitionFrozen
            || TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized })
        {
            SnapTrackTransitionToRest();
            return;
        }

        if (_trackTransitionLastFrame is { } previous)
        {
            var delta = Math.Clamp((timestamp - previous).TotalMilliseconds, 0d, PlayerBarTrackTransition.MaxFrameDeltaMs);
            _trackTransitionElapsedMs += delta;
        }

        _trackTransitionLastFrame = timestamp;
        var pose = PlayerBarTrackTransition.EvaluatePose(
            _trackTransitionElapsedMs,
            _activeTransitionDirection,
            _activeHasOutgoingCover,
            _activeHasOutgoingText);
        ApplyTrackTransitionPose(pose);

        if (pose.IsCompleted)
        {
            SnapTrackTransitionToRest();
        }
    }

    private void ApplyTrackTransitionPose(TrackTransitionPose pose)
    {
        OutgoingArtwork.IsVisible = pose.OutgoingCoverVisible;
        if (pose.OutgoingCoverVisible)
        {
            _outgoingCoverScale.ScaleX = pose.OutgoingCoverScale;
            _outgoingCoverScale.ScaleY = pose.OutgoingCoverScale;
            OutgoingArtwork.Opacity = pose.OutgoingCoverOpacity;
        }
        else if (OutgoingArtwork.Source is not null)
        {
            OutgoingArtwork.Source = null;
        }

        _incomingCoverTranslate.X = pose.IncomingCoverTranslateX;
        _incomingCoverScale.ScaleX = pose.IncomingCoverScale;
        _incomingCoverScale.ScaleY = pose.IncomingCoverScale;
        BarArtwork.Opacity = pose.IncomingCoverOpacity;

        OutgoingTrackTextStack.IsVisible = pose.OutgoingTextVisible;
        if (pose.OutgoingTextVisible)
        {
            _outgoingTextTranslate.X = pose.OutgoingTextTranslateX;
            OutgoingTrackTextStack.Opacity = pose.OutgoingTextOpacity;
        }

        _incomingTitleTranslate.X = pose.IncomingTitleTranslateX;
        TitleText.Opacity = pose.IncomingTitleOpacity;
        _incomingSubtitleTranslate.X = pose.IncomingSubtitleTranslateX;
        SubtitleText.Opacity = pose.IncomingSubtitleOpacity;
    }

    private void HandleLoadingChanged(PlaybackViewModel viewModel)
    {
        if (!viewModel.IsLoading)
        {
            CancelLoadingDebounce();
            _lastTrackSwitchTimestamp = null;
            PlayPauseIcon.IsLoading = false;
            UpdateStatusTextPresentation(viewModel);
            return;
        }

        if (PlayPauseIcon.IsLoading)
        {
            UpdateStatusTextPresentation(viewModel);
            return;
        }

        var isTrackSwitch = _lastTrackSwitchTimestamp is { } switchAt
            && _clock.GetElapsedTime(switchAt) <= PlayerBarTrackTransition.TrackSwitchDebounceWindow;
        if (isTrackSwitch)
        {
            _loadingDebouncePending = true;
            _loadingDebounceTimer.Stop();
            _loadingDebounceTimer.Start();
            PlayPauseIcon.IsLoading = false;
            UpdateStatusTextPresentation(viewModel);
            return;
        }

        CancelLoadingDebounce();
        PlayPauseIcon.IsLoading = true;
        UpdateStatusTextPresentation(viewModel);
    }

    private void LoadingDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _loadingDebounceTimer.Stop();
        if (!_loadingDebouncePending) return;
        _loadingDebouncePending = false;
        if (!_attached || _viewModel is null) return;

        PlayPauseIcon.IsLoading = _viewModel.IsLoading;
        UpdateStatusTextPresentation(_viewModel);
    }

    private void SyncLoadingStateImmediate(PlaybackViewModel viewModel)
    {
        CancelLoadingDebounce();
        PlayPauseIcon.IsLoading = viewModel.IsLoading;
        UpdateStatusTextPresentation(viewModel);
    }

    private void CancelLoadingDebounce()
    {
        _loadingDebounceTimer.Stop();
        _loadingDebouncePending = false;
    }

    private void UpdateStatusTextPresentation(PlaybackViewModel viewModel)
    {
        var suppressTransientStatus = _loadingDebouncePending
            && !viewModel.HasError
            && viewModel.Status is PlaybackStatus.Resolving or PlaybackStatus.Buffering;
        StatusText.Opacity = suppressTransientStatus ? 0d : 1d;
    }

    private void RequestAmbientTintUpdate(string? coverPath, bool allowCrossfade)
    {
        CancelTintExtraction();

        if (string.IsNullOrWhiteSpace(coverPath))
        {
            _extractedTintSource = null;
            ApplyAmbientTintTarget(Colors.Transparent, 0d, allowCrossfade);
            return;
        }

        if (PlayerBarTrackTransition.TryGetCachedTintColor(coverPath, out var cachedColor))
        {
            _extractedTintSource = coverPath;
            ApplyAmbientTintTarget(cachedColor, 1d, allowCrossfade);
            return;
        }

        if (!_attached)
        {
            return;
        }

        StartTintExtractionOffUiThread(coverPath, BarArtwork.DecodeMaxEdge, allowCrossfade);
    }

    private void StartTintExtractionOffUiThread(string source, int decodeMaxEdge, bool allowCrossfade)
    {
        CancelTintExtraction();
        if (string.Equals(_extractedTintSource, source, StringComparison.OrdinalIgnoreCase)) return;

        var revision = ++_tintExtractionRevision;
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _tintExtractionCts = cts;
        _ = ExtractAndApplyAmbientTintAsync(source, decodeMaxEdge, revision, allowCrossfade, cts, token);
    }

    private async Task ExtractAndApplyAmbientTintAsync(
        string source,
        int decodeMaxEdge,
        int revision,
        bool allowCrossfade,
        CancellationTokenSource cts,
        CancellationToken token)
    {
        using (cts)
        {
            Color? extracted = null;
            Bitmap? loadedBitmap = null;
            var completed = false;
            try
            {
                // Share the exact CoverBitmapCache slot owned by BarArtwork (zero extra network calls
                // or duplicate decodes), and always perform pixel sampling off the UI thread.
                (loadedBitmap, extracted) = await Task.Run(async () =>
                {
                    var bitmap = await CoverBitmapCache.GetOrLoadAsync(
                        source,
                        decodeMaxEdge,
                        () => StableCoverImage.ReadBitmapAsync(source, decodeMaxEdge),
                        token).ConfigureAwait(false);
                    if (bitmap is null) return ((Bitmap?)null, (Color?)null);
                    var color = PlayerBarTrackTransition.ExtractAmbientTintColor(bitmap, token);
                    return ((Bitmap?)bitmap, color);
                }, token).ConfigureAwait(false);
                completed = true;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception error)
            {
                StartupLog.Write("playerbar.tint.extract.failed", error);
            }

            try
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_tintExtractionCts, cts))
                    {
                        _tintExtractionCts = null;
                    }

                    if (!completed || !_attached || revision != _tintExtractionRevision) return;
                    if (!string.Equals(_viewModel?.CurrentCoverPath, source, StringComparison.OrdinalIgnoreCase)) return;

                    if (loadedBitmap is not null)
                    {
                        _lastKnownCoverBitmap = loadedBitmap;
                    }

                    if (extracted is { } color)
                    {
                        PlayerBarTrackTransition.CacheTintColor(source, color);
                        _extractedTintSource = source;
                        ApplyAmbientTintTarget(color, 1d, allowCrossfade);
                    }
                    else
                    {
                        _extractedTintSource = null;
                        ApplyAmbientTintTarget(Colors.Transparent, 0d, allowCrossfade);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Dispatcher shut down while posting back; cts is disposed by the enclosing using block.
            }
        }
    }

    private void CancelTintExtraction()
    {
        ++_tintExtractionRevision;
        var cts = _tintExtractionCts;
        _tintExtractionCts = null;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void ApplyAmbientTintTarget(Color targetColor, double targetStrength, bool allowCrossfade)
    {
        // Avoid interpolating through black when fading in from no cover or fading out to no cover.
        var fromColor = _displayedTintStrength <= 0.001d ? targetColor : _displayedTintColor;
        var effectiveTargetColor = targetStrength <= 0.001d ? fromColor : targetColor;

        _tintFromColor = fromColor;
        _tintFromStrength = _displayedTintStrength;
        _tintTargetColor = effectiveTargetColor;
        _tintTargetStrength = Math.Clamp(targetStrength, 0d, 1d);
        _tintElapsedMs = 0d;
        _tintLastFrame = null;

        var topLevel = TopLevel.GetTopLevel(this);
        var isMinimized = topLevel is Window { WindowState: WindowState.Minimized };
        var shouldAnimate = allowCrossfade
            && AreAnimationsEnabled
            && _attached
            && _dockProgress > 0.001d
            && IsEffectivelyVisible
            && IsEffectivelyOpaque()
            && !isMinimized
            && (topLevel is not null || AnimationFrameSchedulerOverride is not null);

        if (!shouldAnimate)
        {
            SnapAmbientTintToTarget();
            return;
        }

        if (IsTransitionFrozen)
        {
            _tintCrossfadeDeferredByFreeze = true;
            return;
        }

        _tintCrossfadeDeferredByFreeze = false;
        var revision = ++_tintCrossfadeRevision;
        _tintCrossfadeActive = true;
        RequestAmbientTintFrame(topLevel, revision);
    }

    private void ResumeAmbientTintCrossfade()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (!AreAnimationsEnabled
            || !_attached
            || _dockProgress <= 0.001d
            || !IsEffectivelyVisible
            || !IsEffectivelyOpaque()
            || (topLevel is null && AnimationFrameSchedulerOverride is null))
        {
            SnapAmbientTintToTarget();
            return;
        }

        _tintFromColor = _displayedTintStrength <= 0.001d ? _tintTargetColor : _displayedTintColor;
        _tintFromStrength = _displayedTintStrength;
        _tintElapsedMs = 0d;
        _tintLastFrame = null;
        var revision = ++_tintCrossfadeRevision;
        _tintCrossfadeActive = true;
        RequestAmbientTintFrame(topLevel, revision);
    }

    private void RequestAmbientTintFrame(TopLevel? topLevel, int revision)
    {
        void OnFrame(TimeSpan timestamp)
        {
            AdvanceAmbientTintFrame(timestamp, revision);
            if (_tintCrossfadeActive && revision == _tintCrossfadeRevision)
            {
                RequestAmbientTintFrame(topLevel, revision);
            }
        }

        if (AnimationFrameSchedulerOverride is { } schedule)
        {
            schedule(OnFrame);
        }
        else if (topLevel is not null)
        {
            topLevel.RequestAnimationFrame(OnFrame);
        }
        else
        {
            SnapAmbientTintToTarget();
        }
    }

    private void AdvanceAmbientTintFrame(TimeSpan timestamp, int revision)
    {
        if (!_tintCrossfadeActive || revision != _tintCrossfadeRevision) return;
        if (!_attached
            || !IsEffectivelyVisible
            || !IsEffectivelyOpaque()
            || !AreAnimationsEnabled
            || _dockProgress <= 0.001d
            || TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized })
        {
            SnapAmbientTintToTarget();
            return;
        }

        if (IsTransitionFrozen)
        {
            ++_tintCrossfadeRevision;
            _tintCrossfadeActive = false;
            _tintLastFrame = null;
            _tintCrossfadeDeferredByFreeze = true;
            return;
        }

        if (_tintLastFrame is { } previous)
        {
            var delta = Math.Clamp((timestamp - previous).TotalMilliseconds, 0d, PlayerBarTrackTransition.MaxFrameDeltaMs);
            _tintElapsedMs += delta;
        }

        _tintLastFrame = timestamp;
        var state = PlayerBarTrackTransition.EvaluateTintCrossfade(
            _tintFromColor,
            _tintFromStrength,
            _tintTargetColor,
            _tintTargetStrength,
            _tintElapsedMs);
        _displayedTintColor = state.Color;
        _displayedTintStrength = state.Strength;
        UpdateAmbientTintVisual();

        if (state.IsCompleted)
        {
            ++_tintCrossfadeRevision;
            _tintCrossfadeActive = false;
            _tintLastFrame = null;
        }
    }

    private void SnapAmbientTintToTarget()
    {
        ++_tintCrossfadeRevision;
        _tintCrossfadeActive = false;
        _tintCrossfadeDeferredByFreeze = false;
        _tintLastFrame = null;
        _tintElapsedMs = 0d;
        _displayedTintColor = _tintTargetColor;
        _displayedTintStrength = _tintTargetStrength;
        UpdateAmbientTintVisual();
    }

    private void UpdateAmbientTintVisual()
    {
        var effectiveAlpha = AmbientTintEffectiveAlpha;
        if (effectiveAlpha <= 0.0005d)
        {
            AmbientTintLayer.IsVisible = false;
            return;
        }

        AmbientTintLayer.IsVisible = true;
        var leadAlpha = (byte)Math.Clamp((int)Math.Round(255d * effectiveAlpha), 0, 255);
        var midAlpha = (byte)Math.Clamp((int)Math.Round(255d * effectiveAlpha * 0.78d), 0, 255);
        var tailAlpha = (byte)Math.Clamp((int)Math.Round(255d * effectiveAlpha * 0.45d), 0, 255);
        _tintStopLead.Color = Color.FromArgb(leadAlpha, _displayedTintColor.R, _displayedTintColor.G, _displayedTintColor.B);
        _tintStopMid.Color = Color.FromArgb(midAlpha, _displayedTintColor.R, _displayedTintColor.G, _displayedTintColor.B);
        _tintStopTail.Color = Color.FromArgb(tailAlpha, _displayedTintColor.R, _displayedTintColor.G, _displayedTintColor.B);
    }

    private void SyncObservedSnapshot(PlaybackViewModel viewModel)
    {
        _observedTrack = viewModel.CurrentTrack;
        _observedTitle = viewModel.CurrentTitle;
        _observedSubtitle = viewModel.CurrentSubtitle;
        _observedCoverPath = viewModel.CurrentCoverPath;
        CaptureQueueSnapshot(viewModel);
        if (BarArtwork.Artwork is { } bitmap)
        {
            _lastKnownCoverBitmap = bitmap;
        }
    }

    private void CaptureQueueSnapshot(PlaybackViewModel viewModel)
    {
        _observedQueueIndex = FindCurrentQueueIndex(viewModel);
        _observedQueueCount = viewModel.Queue.Count;
        _observedQueueSignature = PlayerBarTrackTransition.ComputeQueueSignature(viewModel.Queue);
    }

    private static string FormatTrackSubtitle(TrackModel track)
    {
        var hasArtist = !string.IsNullOrWhiteSpace(track.Artist);
        var hasAlbum = !string.IsNullOrWhiteSpace(track.Album);
        return (hasArtist, hasAlbum) switch
        {
            (true, true) => $"{track.Artist} - {track.Album}",
            (true, false) => track.Artist,
            (false, true) => track.Album,
            _ => string.Empty
        };
    }

    private static int FindCurrentQueueIndex(PlaybackViewModel viewModel)
    {
        for (var i = 0; i < viewModel.QueueItems.Count; i++)
        {
            if (viewModel.QueueItems[i].IsCurrent) return i;
        }

        var current = viewModel.CurrentTrack;
        if (current is null) return -1;
        for (var i = 0; i < viewModel.Queue.Count; i++)
        {
            if (ReferenceEquals(viewModel.Queue[i], current)) return i;
        }

        for (var i = 0; i < viewModel.Queue.Count; i++)
        {
            if (string.Equals(viewModel.Queue[i].Id, current.Id, StringComparison.Ordinal)) return i;
        }

        return -1;
    }

    private void BottomPlayerBar_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveState(e.NewSize.Width);
    }

    private void ApplyResponsiveState(double width)
    {
        ResponsiveMode target;
        if (width >= 1120) target = ResponsiveMode.Wide;
        else if (width >= 760 || (width >= 700 && CollapseDock.IsVisible))
            target = width < 840 && CollapseDock.IsVisible ? ResponsiveMode.NarrowMedium : ResponsiveMode.Medium;
        else target = ResponsiveMode.Compact;

        if (_responsiveMode == target) return;
        _responsiveMode = target;

        switch (target)
        {
            case ResponsiveMode.Wide:
                ApplyWide();
                break;
            case ResponsiveMode.Medium:
                ApplyMedium();
                break;
            case ResponsiveMode.NarrowMedium:
                ApplyMedium();
                PlayerLayout.ColumnDefinitions[1].Width = new GridLength(280);
                VolumeSlider.Width = 54;
                VolumeRegion.Spacing = 4;
                break;
            case ResponsiveMode.Compact:
                ApplyCompact();
                break;
        }
    }

    private void ApplyCompact()
    {
        PlayerLayout.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnDefinitions[1].Width = GridLength.Auto;
        PlayerLayout.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnSpacing = 8;
        TrackLayout.ColumnDefinitions[0].Width = new GridLength(0);
        CoverButton.IsVisible = false;
        FavoriteButton.IsVisible = false;
        SubtitleText.IsVisible = false;
        OutgoingSubtitleText.IsVisible = false;
        ErrorText.IsVisible = false;
        ModeButton.IsVisible = false;
        QueueButton.IsVisible = false;
        VolumeSlider.IsVisible = false;
        VolumeRegion.Spacing = 0;
    }

    private void ApplyMedium()
    {
        PlayerLayout.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnDefinitions[1].Width = new GridLength(340);
        PlayerLayout.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnSpacing = 14;
        TrackLayout.ColumnDefinitions[0].Width = new GridLength(54);
        CoverButton.IsVisible = true;
        FavoriteButton.IsVisible = false;
        SubtitleText.IsVisible = true;
        ErrorText.IsVisible = false;
        ModeButton.IsVisible = true;
        QueueButton.IsVisible = true;
        VolumeSlider.IsVisible = true;
        VolumeSlider.Width = 80;
        VolumeRegion.Spacing = 8;
    }

    private void ApplyWide()
    {
        PlayerLayout.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnDefinitions[1].Width = new GridLength(440);
        PlayerLayout.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnSpacing = 18;
        TrackLayout.ColumnDefinitions[0].Width = new GridLength(54);
        CoverButton.IsVisible = true;
        FavoriteButton.IsVisible = true;
        SubtitleText.IsVisible = true;
        ErrorText.IsVisible = true;
        ModeButton.IsVisible = true;
        QueueButton.IsVisible = true;
        VolumeSlider.IsVisible = true;
        VolumeSlider.Width = 108;
        VolumeRegion.Spacing = 8;
    }

    private void VolumeSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (DataContext is PlaybackViewModel viewModel)
        {
            viewModel.SetVolume(e.NewValue);
        }
    }

    private void SeekSlider_SeekRequested(object? sender, SeekRequestedEventArgs e)
    {
        if (DataContext is PlaybackViewModel viewModel)
        {
            viewModel.Seek(e.PositionSeconds);
        }
    }
}
