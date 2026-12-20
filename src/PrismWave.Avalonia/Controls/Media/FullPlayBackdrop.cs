using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave_WinUI.Infrastructure;

namespace PrismWave.Avalonia.Controls.Media;

public sealed class FullPlayBackdrop : Control
{
    public static readonly StyledProperty<string?> SourcePathProperty = AvaloniaProperty.Register<FullPlayBackdrop, string?>(nameof(SourcePath));
    private static readonly Color[] FallbackPalette =
    [
        Color.Parse("#384148"), Color.Parse("#433D42"), Color.Parse("#303B42"),
        Color.Parse("#303B42"), Color.Parse("#384148"), Color.Parse("#433D42")
    ];
    private static readonly IBrush FallbackBrush = new SolidColorBrush(Color.Parse("#25252C"));
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Visual> _visibilityAncestors = new();
    private Window? _hostWindow;
    private FullPlayBackdropArtwork? _previousTexture;
    private FullPlayBackdropArtwork? _currentTexture;
    private Color[] _previousPalette = FallbackPalette;
    private Color[] _currentPalette = FallbackPalette;
    private FullPlayColorFrame? _cachedFrame;
    private long? _transitionStarted;
    private int _revision;
    private int _frameRevision;
    private bool _attached;
    private bool _buildingFrame;
    private bool _frameRequested;
    private bool _frameReady;
    // Steady-state ambient water waves move at <=0.43 rad/s (<1.2/255 color delta per 33ms).
    // Sleeping on a DispatcherTimer between steady frames avoids keeping Avalonia's
    // WinUiCompositorConnection RequestAnimationFrame loop spinning at 120-240 Hz when
    // nothing else on screen is animating, while still aligning each draw to VSync.
    internal static readonly TimeSpan SteadyFlowInterval = TimeSpan.FromMilliseconds(33);
    private DispatcherTimer? _steadyTimer;
    private TopLevel? _steadyTopLevel;
    private int _steadyRevision;
    private TimeSpan? _lastSteadyFrameAt;
    private bool _animationRunning;
    private int _animationRevision;
    // 0 = unknown, 1 = GPU SkSL shader active, -1 = CPU off-UI-thread fallback.
    private int _gpuBackendState;
    private double _frozenSeconds;

    public FullPlayBackdrop()
    {
        IsHitTestVisible = false;
        AttachedToVisualTree += (_, _) =>
        {
            _attached = true;
            foreach (var ancestor in this.GetVisualAncestors())
            {
                _visibilityAncestors.Add(ancestor);
                ancestor.PropertyChanged += AncestorVisibilityChanged;
            }
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                _hostWindow = window;
                _hostWindow.PropertyChanged += HostWindowPropertyChanged;
            }
            MotionPreferences.Changed += MotionPreferences_Changed;
            UpdateAnimationState();
            LoadSource(SourcePath);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _attached = false;
            foreach (var ancestor in _visibilityAncestors)
                ancestor.PropertyChanged -= AncestorVisibilityChanged;
            _visibilityAncestors.Clear();
            if (_hostWindow is not null)
            {
                _hostWindow.PropertyChanged -= HostWindowPropertyChanged;
                _hostWindow = null;
            }
            MotionPreferences.Changed -= MotionPreferences_Changed;
            StopAnimation();
            ++_revision;
            ++_frameRevision;
            _frameRequested = false;
            _frameReady = false;
            _previousTexture?.ReleaseGpuTexture();
            _currentTexture?.ReleaseGpuTexture();
            _previousTexture = null;
            _currentTexture = null;
            _steadyTopLevel = null;
            _cachedFrame?.Dispose();
            _cachedFrame = null;
        };
    }

    public string? SourcePath { get => GetValue(SourcePathProperty); set => SetValue(SourcePathProperty, value); }
    public bool WaterFlow { get; init; } = true;
    internal bool MotionActive
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            UpdateAnimationState();
        }
    } = true;
    internal bool IsArtworkLoaded => _currentTexture is not null;
    internal bool IsAnimationRunning => _animationRunning;
    internal Action<Action<TimeSpan>>? AnimationFrameSchedulerOverride { get; set; }
    internal Color[] CurrentPalette => _currentPalette;
    internal int FramesBuilt { get; private set; }
    internal int PendingFrameCount => _buildingFrame ? 1 : 0;
    internal bool HasCachedFrame => _cachedFrame is not null || (Volatile.Read(ref _gpuBackendState) == 1 && _currentTexture is not null);
    internal bool UsingGpuShader => Volatile.Read(ref _gpuBackendState) == 1;
    internal bool LastFrameBuiltOnUiThread { get; private set; }
    internal double LastFrameBuildMilliseconds { get; private set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourcePathProperty && _attached) LoadSource(change.GetNewValue<string?>());
        else if (change.Property == IsVisibleProperty) UpdateAnimationState();
        else if (change.Property == BoundsProperty && _attached &&
                 change.GetOldValue<Rect>().Size != change.GetNewValue<Rect>().Size)
            MarkFrameDirty();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        if (_currentTexture is null && _previousTexture is null)
        {
            context.DrawRectangle(FallbackBrush, null, bounds);
            return;
        }
        var gpuState = Volatile.Read(ref _gpuBackendState);
        if (gpuState >= 0 && FullPlayGpuShader.IsSupported)
        {
            var animate = MotionActive && MotionPreferences.AnimationsEnabled;
            var transition = animate && _transitionStarted is { } start
                ? Math.Clamp((_clock.ElapsedMilliseconds - start) / 680d, 0, 1) : 1;
            if (WaterFlow) transition = transition * transition * (3 - 2 * transition);
            var seconds = MotionPreferences.AnimationsEnabled
                ? (animate || WaterFlow ? _clock.Elapsed.TotalSeconds : 0)
                : _frozenSeconds;
            context.Custom(FullPlayGpuShader.CreateOperation(
                bounds, WaterFlow,
                _previousTexture, _currentTexture,
                _previousPalette, _currentPalette,
                transition, seconds,
                _cachedFrame,
                gpuState == 0 ? OnGpuBackendObserved : null));
            if (gpuState == 0 && !_frameReady && !_buildingFrame) RequestFrame();
            return;
        }
        // Rendering only retains a cached image. Pixel work never runs on the UI thread.
        if (_cachedFrame is { } frame) context.Custom(frame.CreateOperation(bounds));
        else context.DrawRectangle(FallbackBrush, null, bounds);
        if (!_frameReady && !_buildingFrame) RequestFrame();
    }

    private void OnGpuBackendObserved(bool useGpu)
    {
        var next = useGpu ? 1 : -1;
        if (Interlocked.CompareExchange(ref _gpuBackendState, next, 0) != 0) return;
        if (useGpu)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_attached) return;
                _cachedFrame?.Dispose();
                _cachedFrame = null;
                _frameReady = true;
            }, DispatcherPriority.Background);
        }
    }

    private void MarkFrameDirty()
    {
        ++_frameRevision;
        _frameReady = false;
        if (Volatile.Read(ref _gpuBackendState) == 1)
        {
            InvalidateVisual();
            return;
        }
        RequestFrame();
    }

    private void RequestFrame()
    {
        if (Volatile.Read(ref _gpuBackendState) == 1)
        {
            if (!_attached || !IsEffectivelyVisible || _hostWindow?.WindowState == WindowState.Minimized ||
                Bounds.Width <= 0 || Bounds.Height <= 0 ||
                (_currentTexture is null && _previousTexture is null)) return;
            if (_transitionStarted is { } gpuTransitionStart && (_clock.ElapsedMilliseconds - gpuTransitionStart) >= 680)
            {
                _transitionStarted = null;
                _previousTexture?.ReleaseGpuTexture();
                _previousTexture = null;
                _previousPalette = _currentPalette;
            }
            _frozenSeconds = _clock.Elapsed.TotalSeconds;
            FramesBuilt++;
            LastFrameBuiltOnUiThread = false;
            LastFrameBuildMilliseconds = 0;
            InvalidateVisual();
            return;
        }
        // A queued tick or back-pressure callback can arrive after motion was disabled.
        // Keep the exact frozen frame unless source/size invalidation requires a new one.
        if (_frameReady && !MotionPreferences.AnimationsEnabled) return;
        if (!_attached || !IsEffectivelyVisible || _hostWindow?.WindowState == WindowState.Minimized ||
            Bounds.Width <= 0 || Bounds.Height <= 0 ||
            (_currentTexture is null && _previousTexture is null)) return;
        _frameRequested = true;
        if (_buildingFrame) return;
        _frameRequested = false;
        _buildingFrame = true;
        // All Avalonia properties and source references are captured before dispatch.
        var revision = _frameRevision;
        var bounds = new Rect(Bounds.Size);
        var previous = _previousTexture; var current = _currentTexture;
        var oldPalette = _previousPalette; var palette = _currentPalette;
        var animate = MotionActive && MotionPreferences.AnimationsEnabled;
        var transition = animate && _transitionStarted is { } start
            ? Math.Clamp((_clock.ElapsedMilliseconds - start) / 680d, 0, 1) : 1;
        if (WaterFlow) transition = transition * transition * (3 - 2 * transition);
        var seconds = animate || WaterFlow ? _clock.Elapsed.TotalSeconds : 0;
        var startedAt = Stopwatch.GetTimestamp();

        // Single background work item + single UI-thread post avoids two InvokeAsync roundtrips per frame.
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            FullPlayColorFrame? generated = null;
            var onUiThread = false;
            try
            {
                onUiThread = Dispatcher.UIThread.CheckAccess();
                generated = FullPlayColorField.CreateFrame(bounds, previous, current, oldPalette, palette, transition, seconds);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                StartupLog.Write("fullplay.backdrop.frame.failed", error);
            }

            var elapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            var frameToPublish = generated;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    if (frameToPublish is not null && _attached && revision == _frameRevision && IsEffectivelyVisible)
                    {
                        _cachedFrame?.Dispose();
                        _cachedFrame = frameToPublish;
                        frameToPublish = null;
                        _frameReady = true;
                        FramesBuilt++;
                        LastFrameBuiltOnUiThread = onUiThread;
                        LastFrameBuildMilliseconds = elapsedMs;
                        if (transition >= 1)
                        {
                            _transitionStarted = null;
                            _previousTexture?.ReleaseGpuTexture();
                            _previousTexture = null;
                            _previousPalette = _currentPalette;
                        }
                        InvalidateVisual();
                    }
                }
                finally
                {
                    frameToPublish?.Dispose();
                    _buildingFrame = false;
                    if (_frameRequested && _attached && IsEffectivelyVisible && _hostWindow?.WindowState != WindowState.Minimized)
                    {
                        _frameRequested = false;
                        Dispatcher.UIThread.Post(RequestFrame, DispatcherPriority.Background);
                    }
                }
            }, DispatcherPriority.Render);
        }, null);
    }

    private async void LoadSource(string? source)
    {
        if (!_attached) return;
        var revision = ++_revision;
        // Discard any in-flight frame for an older cover, but retain the last visible frame.
        ++_frameRevision;
        if (string.IsNullOrWhiteSpace(source)) { ReplaceTexture(null, FallbackPalette); return; }
        try
        {
            var processed = await Task.Run(async () =>
            {
                Bitmap? decoded = null;
                if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && !uri.IsFile)
                    decoded = await StableCoverImage.ReadRemoteBitmapAsync(RemoteCoverStore.Shared, uri, 96).ConfigureAwait(false);
                else
                {
                    var path = uri?.IsFile == true ? uri.LocalPath : source;
                    if (File.Exists(path))
                    {
                        await using var stream = File.OpenRead(path);
                        decoded = StableCoverImage.DecodeBitmap(stream, 96);
                    }
                }
                if (decoded is null) return (Artwork: (FullPlayBackdropArtwork?)null, Palette: FallbackPalette);
                using (decoded)
                {
                    var frame = FullPlayArtworkProcessor.Create(decoded, waterFlow: WaterFlow);
                    using (frame.Texture)
                        return (Artwork: (FullPlayBackdropArtwork?)FullPlayBackdropArtwork.Create(frame.Texture), frame.Palette);
                }
            }).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (revision == _revision && _attached) ReplaceTexture(processed.Artwork, processed.Palette);
                else processed.Artwork?.ReleaseGpuTexture();
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or HttpRequestException or OperationCanceledException or NotSupportedException or InvalidOperationException)
        {
            StartupLog.Write("fullplay.backdrop.load.failed", error);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (revision == _revision && _attached) ReplaceTexture(null, FallbackPalette);
            });
        }
    }

    private void ReplaceTexture(FullPlayBackdropArtwork? artwork, Color[] palette)
    {
        var oldPrevious = _previousTexture;
        if (artwork is null)
        {
            var oldCurrent = _currentTexture;
            _previousTexture = null;
            _currentTexture = null;
            _previousPalette = _currentPalette;
            _currentPalette = palette;
            _transitionStarted = null;
            ++_frameRevision;
            _cachedFrame?.Dispose(); _cachedFrame = null;
            _frameReady = true;
            oldPrevious?.ReleaseGpuTexture();
            oldCurrent?.ReleaseGpuTexture();
            UpdateAnimationState();
            InvalidateVisual();
            return;
        }
        _previousTexture = _currentTexture; _previousPalette = _currentPalette;
        _currentTexture = artwork; _currentPalette = palette;
        oldPrevious?.ReleaseGpuTexture();
        _transitionStarted = MotionActive && MotionPreferences.AnimationsEnabled ? _clock.ElapsedMilliseconds : null;
        _lastSteadyFrameAt = null;
        ++_frameRevision;
        _frameReady = false;
        UpdateAnimationState();
        // If already running in steady timer sleep, wake immediately so cover crossfade runs at full refresh rate.
        if (_animationRunning && _transitionStarted is not null && _steadyTimer?.IsEnabled == true &&
            TopLevel.GetTopLevel(this) is { } topLevel)
        {
            _steadyTimer.Stop();
            ScheduleAnimationFrame(topLevel, ++_animationRevision);
        }
        RequestFrame();
        InvalidateVisual();
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => MotionPreferences_Changed(sender, e)); return; }
        if (!MotionPreferences.AnimationsEnabled && HasCachedFrame)
        {
            // Freeze the displayed image immediately; an older worker must not publish later.
            _frozenSeconds = _clock.Elapsed.TotalSeconds;
            ++_frameRevision;
            _frameRequested = false;
            _frameReady = true;
            UpdateAnimationState();
        }
        else
        {
            ++_frameRevision;
            _frameReady = false;
            UpdateAnimationState();
            RequestFrame();
        }
    }

    private void AncestorVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty) UpdateAnimationState();
    }

    private void HostWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty) UpdateAnimationState();
    }

    private void UpdateAnimationState()
    {
        var visible = _attached && IsEffectivelyVisible && _hostWindow?.WindowState != WindowState.Minimized;
        if (visible && MotionActive && _currentTexture is not null && MotionPreferences.AnimationsEnabled) StartAnimation();
        else StopAnimation();
        if (!visible)
        {
            ++_frameRevision;
            _frameRequested = false;
        }
        else if (_currentTexture is not null && !_frameReady) RequestFrame();
        if (!_animationRunning && !WaterFlow)
        {
            _previousTexture?.ReleaseGpuTexture();
            _previousTexture = null;
            _previousPalette = _currentPalette;
        }
    }

    private void StartAnimation()
    {
        if (_animationRunning) return;
        if (TopLevel.GetTopLevel(this) is not { } topLevel) return;
        _clock.Start();
        _animationRunning = true;
        _lastSteadyFrameAt = null;
        ScheduleAnimationFrame(topLevel, ++_animationRevision);
    }

    private void StopAnimation()
    {
        if (WaterFlow) _clock.Stop();
        _steadyTimer?.Stop();
        _animationRunning = false;
        ++_animationRevision;
    }

    private void ScheduleAnimationFrame(TopLevel topLevel, int revision)
    {
        void OnFrame(TimeSpan timestamp)
        {
            if (!_animationRunning || revision != _animationRevision) return;
            var inTransition = _transitionStarted is not null;
            if (AnimationFrameSchedulerOverride is not null)
            {
                // Deterministic test harness path: evaluate against injected timestamps.
                var due = inTransition
                    || _lastSteadyFrameAt is null
                    || timestamp < _lastSteadyFrameAt.Value
                    || (timestamp - _lastSteadyFrameAt.Value) >= SteadyFlowInterval;
                if (due && !_buildingFrame)
                {
                    _lastSteadyFrameAt = timestamp;
                    RequestFrame();
                }
                ScheduleAnimationFrame(topLevel, revision);
                return;
            }

            if (!_buildingFrame)
            {
                _lastSteadyFrameAt = timestamp;
                RequestFrame();
            }

            if (inTransition)
            {
                // Cover crossfades run at full display refresh rate.
                ScheduleAnimationFrame(topLevel, revision);
            }
            else
            {
                // Steady ambient flow sleeps between frames so Avalonia's compositor
                // does not spin RequestCommitAsync at 120-240 Hz when idle.
                ScheduleNextSteadyTick(topLevel, revision);
            }
        }
        if (AnimationFrameSchedulerOverride is { } schedule) schedule(OnFrame);
        else topLevel.RequestAnimationFrame(OnFrame);
    }

    private void ScheduleNextSteadyTick(TopLevel topLevel, int revision)
    {
        if (_steadyTimer is null)
        {
            _steadyTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = SteadyFlowInterval };
            _steadyTimer.Tick += OnSteadyTimerTick;
        }
        _steadyTimer.Stop();
        _steadyTopLevel = topLevel;
        _steadyRevision = revision;
        _steadyTimer.Start();
    }

    private void OnSteadyTimerTick(object? sender, EventArgs e)
    {
        _steadyTimer?.Stop();
        var topLevel = _steadyTopLevel;
        var revision = _steadyRevision;
        if (topLevel is null || !_animationRunning || revision != _animationRevision) return;
        ScheduleAnimationFrame(topLevel, revision);
    }

}
