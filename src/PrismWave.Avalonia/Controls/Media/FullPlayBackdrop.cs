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
    private bool _animationRunning;
    private int _animationRevision;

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
            MotionPreferences.Changed -= MotionPreferences_Changed;
            StopAnimation();
            ++_revision;
            ++_frameRevision;
            _frameRequested = false;
            _frameReady = false;
            _previousTexture = null;
            _currentTexture = null;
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
    internal bool HasCachedFrame => _cachedFrame is not null;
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
        // Rendering only retains a cached image. Pixel work never runs on the UI thread.
        if (_cachedFrame is { } frame) context.Custom(frame.CreateOperation(bounds));
        else context.DrawRectangle(FallbackBrush, null, bounds);
        if (!_frameReady && !_buildingFrame) RequestFrame();
    }

    private void MarkFrameDirty()
    {
        ++_frameRevision;
        _frameReady = false;
        RequestFrame();
    }

    private async void RequestFrame()
    {
        // A queued tick or back-pressure callback can arrive after motion was disabled.
        // Keep the exact frozen frame unless source/size invalidation requires a new one.
        if (_frameReady && !MotionPreferences.AnimationsEnabled) return;
        if (!_attached || !IsEffectivelyVisible || Bounds.Width <= 0 || Bounds.Height <= 0 ||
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
        FullPlayColorFrame? generated = null;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var result = await Task.Run(() =>
            {
                var onUiThread = Dispatcher.UIThread.CheckAccess();
                return (Frame: FullPlayColorField.CreateFrame(bounds, previous, current, oldPalette, palette, transition, seconds), OnUiThread: onUiThread);
            }).ConfigureAwait(false);
            generated = result.Frame;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!_attached || revision != _frameRevision || !IsEffectivelyVisible) return;
                _cachedFrame?.Dispose();
                _cachedFrame = generated;
                generated = null;
                _frameReady = true;
                FramesBuilt++;
                LastFrameBuiltOnUiThread = result.OnUiThread;
                LastFrameBuildMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
                if (transition >= 1)
                {
                    _transitionStarted = null;
                    _previousTexture = null;
                    _previousPalette = _currentPalette;
                }
                InvalidateVisual();
            });
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            StartupLog.Write("fullplay.backdrop.frame.failed", error);
        }
        finally
        {
            generated?.Dispose();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _buildingFrame = false;
                if (_frameRequested && _attached && IsEffectivelyVisible)
                {
                    _frameRequested = false;
                    Dispatcher.UIThread.Post(RequestFrame, DispatcherPriority.Background);
                }
            });
        }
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
        _previousTexture = _currentTexture; _previousPalette = _currentPalette;
        _currentTexture = artwork; _currentPalette = palette;
        _transitionStarted = MotionActive && MotionPreferences.AnimationsEnabled ? _clock.ElapsedMilliseconds : null;
        ++_frameRevision;
        _frameReady = false;
        if (artwork is null)
        {
            _previousTexture = null;
            _cachedFrame?.Dispose(); _cachedFrame = null;
            _frameReady = true;
        }
        UpdateAnimationState();
        RequestFrame();
        InvalidateVisual();
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => MotionPreferences_Changed(sender, e)); return; }
        if (!MotionPreferences.AnimationsEnabled && _cachedFrame is not null)
        {
            // Freeze the displayed image immediately; an older worker must not publish later.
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

    private void UpdateAnimationState()
    {
        var visible = _attached && IsEffectivelyVisible;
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
        ScheduleAnimationFrame(topLevel, ++_animationRevision);
    }

    private void StopAnimation()
    {
        if (WaterFlow) _clock.Stop();
        _animationRunning = false;
        ++_animationRevision;
    }

    private void ScheduleAnimationFrame(TopLevel topLevel, int revision)
    {
        void OnFrame(TimeSpan timestamp)
        {
            if (!_animationRunning || revision != _animationRevision) return;
            // Follow the window's refresh cadence. Slow workers keep the last frame
            // without accumulating work or generating catch-up frames between paints.
            if (!_buildingFrame) RequestFrame();
            ScheduleAnimationFrame(topLevel, revision);
        }
        if (AnimationFrameSchedulerOverride is { } schedule) schedule(OnFrame);
        else topLevel.RequestAnimationFrame(OnFrame);
    }

}
