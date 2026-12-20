using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Views.Placeholders;
using PrismWave.Avalonia.Views.Player;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Navigation;
using PrismWave_WinUI.ViewModels.Shell;
using SkiaSharp;

namespace PrismWave.Avalonia.Views.Shell;

public partial class ShellPage : UserControl
{
    private bool _isShellLoaded;
    private Control? _queueFocusReturnTarget;
    private int _queueFocusRevision;
    private readonly Dictionary<string, Control> _pageCache = new(StringComparer.Ordinal);
    private readonly ShellViewModel _shell;
    private readonly Func<string, Control> _createPage;
    private ShellViewModel Shell => _shell;
    private string _displayedRoute = "";
    private PropertyReturnState? _propertiesReturn;
    private readonly ScaleTransform _dockIndicatorScale = new(1, 1);
    private readonly TranslateTransform _dockIndicatorOffset = new(0, 0);
    private double _playerVisualProgress;
    private int _immersiveOcclusionRevision;
    private sealed record PropertyReturnState(string Route, Control? Page, Control? Immersive,
        bool QueueOpen, Control? Focus, (ScrollViewer View, Vector Offset)[] Scrolls);


    /// <summary>
    /// 固定主路由的页面实例缓存：页面仅是视图（VM 为启动单例），缓存后切换页面免 XAML 重实例化。
    /// 嵌套路由（详情页，带路由参数）与沉浸路由（FullPlay/Hits，需重新加载歌词）不缓存。
    /// </summary>
    private static bool IsCacheableRoute(string route) =>
        route is "Home" or "Search" or "Library" or "Albums" or "Artists" or "Favorites" or "Settings";

    public ShellPage() : this(App.Services.Shell, RoutePageFactory.Create) { }

    internal ShellPage(ShellViewModel shell, Func<string, Control> createPage)
    {
        _shell = shell;
        _createPage = createPage;
        StartupLog.Write("[Avalonia] ShellPage constructor");
        InitializeComponent();
        ContentHost.BackdropChanged += ShellBottomPlayerBar.RefreshBackdrop;
        ContentHost.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) =>
        {
            if (e.OffsetDelta != default) ShellBottomPlayerBar.RefreshBackdrop();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        PlayerReveal.TransitionStateChanged += OnPlayerRevealTransitionChanged;
        PlayerReveal.VisualProgressChanged += UpdateDockIndicator;
        DockIndicator.RenderTransform = new TransformGroup { Children = { _dockIndicatorScale, _dockIndicatorOffset } };
        DataContext = Shell;
        _playerVisualProgress = Shell.IsPlayerExpanded ? 1 : 0;
        UpdateDockIndicator(_playerVisualProgress);
        DockProgress = Shell.FloatingDockEnabled ? 1 : 0;
        Nav.PropertyChanged += (_, args) =>
        {
            if (args.Property == SplitView.IsPaneOpenProperty) LayoutPlayer();
        };
        SizeChanged += (_, _) => LayoutPlayer();
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (Shell.IsPlayerExpanded || e.Pointer.Type != PointerType.Mouse) return;
            var point = e.GetPosition(this);
            if (point.X >= 0 && point.X <= Bounds.Width && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                RevealDockAtEdge(Bounds.Height - point.Y);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Loaded += ShellPage_Loaded;
        Unloaded += ShellPage_Unloaded;
    }

    private void ShellPage_Loaded(object? sender, RoutedEventArgs e)
    {
        if (_isShellLoaded)
        {
            return;
        }

        _isShellLoaded = true;
        MotionPreferences.Changed += UpdateDockMotion;
        UpdateDockMotion(null, EventArgs.Empty);
        DockProgress = Shell.FloatingDockEnabled ? 1 : 0;
        LayoutPlayer();
        Shell.NavigationRequested += Shell_NavigationRequested;
        Shell.PropertyChanged += Shell_PropertyChanged;
        PlaybackQueuePane.CloseRequested += QueuePane_CloseRequested;

        if (Shell.IsQueuePaneOpen)
        {
            SetQueuePaneFocus(true);
        }

        if (TopLevel.GetTopLevel(this) is { } topLevel)
        {
            topLevel.KeyDown += TopLevel_KeyDown;
        }

        _displayedRoute = Shell.SelectedRoute;
        SyncSelection(Shell.SelectedRoute);
        ShowRoute(Shell.SelectedRoute);
        StartupLog.Write($"[Avalonia] shell initial route: {Shell.SelectedRoute}");
        ApplyLaunchGoto();
    }

    /// <summary>测试钩子：dotnet run -- --goto Library 直达指定路由。</summary>
    private void ApplyLaunchGoto()
    {
        DevLaunch.Apply(Shell);
    }

    private void ShellPage_Unloaded(object? sender, RoutedEventArgs e)
    {
        if (!_isShellLoaded)
        {
            return;
        }

        _isShellLoaded = false;
        SetUnderlyingShellOccluded(false);
        EndCoverFlight();
        MotionPreferences.Changed -= UpdateDockMotion;
        Shell.NavigationRequested -= Shell_NavigationRequested;
        Shell.PropertyChanged -= Shell_PropertyChanged;
        PlaybackQueuePane.CloseRequested -= QueuePane_CloseRequested;
        ++_queueFocusRevision;
        _queueFocusReturnTarget = null;
        _propertiesReturn = null;

        if (TopLevel.GetTopLevel(this) is { } topLevel)
        {
            topLevel.KeyDown -= TopLevel_KeyDown;
        }
    }

    private void TopLevel_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Shell.SelectedRoute == "TrackProperties")
        {
            Shell.GoBackCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && FullPlayOverlay.IsExpanded)
        {
            Shell.GoBackCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && Shell.IsQueuePaneOpen)
        {
            Shell.CloseQueuePaneCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void QueuePane_CloseRequested(object? sender, EventArgs e)
    {
        Shell.CloseQueuePaneCommand.Execute(null);
    }

    private void QueueBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Shell.CloseQueuePaneCommand.Execute(null);
    }

    private void ToggleSidebar_Click(object? sender, RoutedEventArgs e) => Nav.IsPaneOpen = !Nav.IsPaneOpen;

    private void Nav_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string route } && route != Shell.SelectedRoute)
            Shell.Navigate(route);
    }

    private void Shell_NavigationRequested(object? sender, ShellNavigationRequest request)
    {
        if (request.Route == "TrackProperties")
        {
            _propertiesReturn ??= CapturePropertiesReturn();
            Shell.CloseQueuePaneCommand.Execute(null);
            SetUnderlyingShellOccluded(false);
            EndCoverFlight();
            _ = HideFullPlayAsync(FullPlayOverlay, FullPlayHost);
            ShowRoute(request.Route);
            _displayedRoute = request.Route;
            SyncSelection(_propertiesReturn.Route);
            return;
        }

        if (_propertiesReturn is { } saved)
        {
            if (request.Kind == ShellNavigationKind.Primary)
                _propertiesReturn = null;
            if (request.Kind == ShellNavigationKind.Back && request.Route == saved.Route)
            {
                _propertiesReturn = null;
                ContentHost.Content = saved.Page;
                if (saved.Immersive is not null)
                {
                    ShowImmersive(FullPlayOverlay, FullPlayHost, saved.Immersive);
                    ScheduleUnderlyingShellOcclusion(FullPlayOverlay.TransitionTask);
                }
                else HideFullPlay();
                _displayedRoute = request.Route;
                SyncSelection(request.Route);
                if (saved.QueueOpen && !Shell.IsQueuePaneOpen) Shell.ToggleQueuePaneCommand.Execute(null);
                Dispatcher.UIThread.Post(() => {
                    if (!_isShellLoaded || _displayedRoute != saved.Route) return;
                    UpdateLayout();
                    if (saved.Focus is { IsEffectivelyVisible: true, IsEnabled: true }) saved.Focus.Focus();
                    foreach (var (view, offset) in saved.Scrolls) view.Offset = offset;
                    Dispatcher.UIThread.Post(() => {
                        if (!_isShellLoaded || _displayedRoute != saved.Route) return;
                        foreach (var (view, offset) in saved.Scrolls) view.Offset = offset;
                    }, DispatcherPriority.Background);
                }, DispatcherPriority.Loaded);
                return;
            }
        }

        _displayedRoute = request.Route;
        SyncSelection(request.Route);
        if (request.Route is "FullPlay" or "Hits")
        {
            ShowImmersive(request.Route);
            return;
        }

        HideFullPlay();
        ShowRoute(request.Route);
    }

    private PropertyReturnState CapturePropertiesReturn()
    {
        var page = ContentHost.Content;
        var immersive = FullPlayOverlay.IsExpanded ? FullPlayHost.Content : null;
        var scrolls = new[] { page, immersive, PlaybackQueuePane }.Where(control => control is not null)
            .SelectMany(control => control!.GetVisualDescendants().Prepend(control!)).OfType<ScrollViewer>()
            .Select(view => (view, view.Offset)).ToArray();
        return new(_displayedRoute, page, immersive, Shell.IsQueuePaneOpen,
            TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control, scrolls);
    }

    private void ShowImmersive(string route)
    {
        // Reuse the exiting page so a second click does not replace its bitmap or lyrics.
        if (route == "FullPlay" && CoverFlight.Active && FullPlayHost.Content is FullPlayPage existing)
        {
            SetUnderlyingShellOccluded(false);
            FullPlayOverlay.IsExpanded = true;
            existing.BeginEntranceTransition(FullPlayOverlay.TransitionTask);
            ScheduleUnderlyingShellOcclusion(FullPlayOverlay.TransitionTask);
            return;
        }
        EndCoverFlight();
        var page = _createPage(route);
        if (page is FullPlayPage player && !FullPlayOverlay.IsVisible)
        {
            SetUnderlyingShellOccluded(false);
            BeginCoverFlight(player);
        }
        ShowImmersive(FullPlayOverlay, FullPlayHost, page);
        if (page is FullPlayPage fullPlay) fullPlay.BeginEntranceTransition(FullPlayOverlay.TransitionTask);
        ScheduleUnderlyingShellOcclusion(FullPlayOverlay.TransitionTask);
    }

    private void ScheduleUnderlyingShellOcclusion(Task entranceTransition)
    {
        var revision = ++_immersiveOcclusionRevision;
        if (entranceTransition.IsCompleted)
        {
            if (FullPlayOverlay.IsExpanded && FullPlayOverlay.Opacity >= 0.999)
                SetUnderlyingShellOccluded(true);
            return;
        }
        _ = OccludeAfterTransitionAsync(entranceTransition, revision);
    }

    private async Task OccludeAfterTransitionAsync(Task entranceTransition, int revision)
    {
        try { await entranceTransition; }
        catch (OperationCanceledException) { return; }
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (revision != _immersiveOcclusionRevision || !_isShellLoaded) return;
            if (FullPlayOverlay.IsExpanded && FullPlayOverlay.IsVisible && FullPlayOverlay.Opacity >= 0.999)
                SetUnderlyingShellOccluded(true);
        });
    }

    // Avalonia's compositor does not perform opaque occlusion culling across sibling subtrees.
    // Setting Opacity = 0 on Nav and PlayerLayer once the opaque FullPlay/Hits overlay settles
    // causes ServerCompositionVisual.Render to early-return (skipping HomePage artwork and
    // DockGlass snapshot+blur passes on every backdrop frame) while keeping live layout bounds.
    private void SetUnderlyingShellOccluded(bool occluded)
    {
        if (!occluded) ++_immersiveOcclusionRevision;
        var targetOpacity = occluded ? 0d : 1d;
        if (Nav.Opacity != targetOpacity) Nav.Opacity = targetOpacity;
        if (PlayerLayer.Opacity != targetOpacity) PlayerLayer.Opacity = targetOpacity;
    }

    private void BeginCoverFlight(FullPlayPage page)
    {
        if (!MotionPreferences.AnimationsEnabled || !Shell.IsPlayerExpanded || !Shell.Playback.HasTrack ||
            !ShellBottomPlayerBar.CoverSurface.IsEffectivelyVisible || PlayerReveal.Opacity <= 0) return;
        CoverFlight.Begin(ShellBottomPlayerBar.CoverSurface, ShellBottomPlayerBar.Artwork,
            page.CoverSurface, page.Artwork, PlayerReveal.Opacity);
        FullPlayOverlay.Participant = CoverFlight;
    }

    private void EndCoverFlight()
    {
        FullPlayOverlay.Participant = null;
        CoverFlight.Finish();
    }

    internal static void ShowImmersive(AnimatedReveal overlay, PageTransitionHost host, Control page)
    {
        // Populate a closed overlay before revealing it. The outer reveal owns entry/exit;
        // the page host only cross-fades navigation within the immersive surface.
        host.Content = page;
        overlay.IsExpanded = true;
    }

    private void HideFullPlay()
    {
        SetUnderlyingShellOccluded(false);
        if (FullPlayOverlay.IsExpanded && FullPlayHost.Content is FullPlayPage page)
        {
            if (FullPlayHost.TransitionTask.IsCompleted && !CoverFlight.Active) BeginCoverFlight(page);
            if (MotionPreferences.AnimationsEnabled) page.PauseBackdropMotion();
        }
        _ = HideFullPlayAsync(FullPlayOverlay, FullPlayHost);
    }

    internal static async Task HideFullPlayAsync(AnimatedReveal overlay, PageTransitionHost host)
    {
        if (!overlay.IsVisible) return;
        overlay.IsExpanded = false;
        var exit = overlay.TransitionTask;
        // Keep every currently painted page until the outer exit finishes, even when
        // an inner cross-fade is still running. Clearing Content first can discard
        // the visible outgoing page and leave only a transparent incoming page.
        await exit;
        // Reopening completes the interrupted task too. Only this exact exit may
        // release content; open/close/open/close must not let an older exit win.
        if (!overlay.IsExpanded && ReferenceEquals(exit, overlay.TransitionTask))
            host.Content = null;
    }

    private void SetQueuePaneFocus(bool isOpen)
    {
        var revision = ++_queueFocusRevision;
        if (isOpen)
        {
            _queueFocusReturnTarget = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
            Dispatcher.UIThread.Post(() =>
            {
                if (revision != _queueFocusRevision || !_isShellLoaded || !Shell.IsQueuePaneOpen)
                {
                    return;
                }

                PlaybackQueuePane.FindControl<Button>("QueueCloseButton")?.Focus();
            }, DispatcherPriority.Input);
            return;
        }

        PlaybackQueuePane.CancelPendingInteraction();
        var target = _queueFocusReturnTarget;
        _queueFocusReturnTarget = null;
        if (target is { IsEffectivelyVisible: true, IsEnabled: true, Focusable: true }
            && target.Focus())
        {
            return;
        }

        ShellBottomPlayerBar.FindControl<Button>("QueueButton")?.Focus();
    }
    private void Shell_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ShellViewModel.SelectedRoute))
        {
            SyncSelection(Shell.SelectedRoute);
        }
        else if (args.PropertyName == nameof(ShellViewModel.IsQueuePaneOpen))
        {
            SetQueuePaneFocus(Shell.IsQueuePaneOpen);
        }
        else if (args.PropertyName == nameof(ShellViewModel.IsPlayerExpanded))
        {
            _dockEdgeArmed = false;
            _lastDockDistance = null;
            _closestDockDistance = double.MaxValue;
        }
        else if (args.PropertyName == nameof(ShellViewModel.FloatingDockEnabled))
        {
            if (!Dispatcher.UIThread.CheckAccess())
                Dispatcher.UIThread.Post(() => DockProgress = Shell.FloatingDockEnabled ? 1 : 0);
            else DockProgress = Shell.FloatingDockEnabled ? 1 : 0;
        }
    }

    private static readonly StyledProperty<double> DockProgressProperty =
        AvaloniaProperty.Register<ShellPage, double>(nameof(DockProgress));
    private double DockProgress { get => GetValue(DockProgressProperty); set => SetValue(DockProgressProperty, value); }

    private void UpdateDockMotion(object? sender, EventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => UpdateDockMotion(sender, args)); return; }
        ShellBottomPlayerBar.Classes.Set("motion", MotionPreferences.AnimationsEnabled);
        Transitions = MotionPreferences.AnimationsEnabled
            ? new Transitions { new DoubleTransition { Property = DockProgressProperty,
                Duration = TimeSpan.FromMilliseconds(320), Easing = new SplineEasing(.22, 1, .36, 1) } }
            : null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DockProgressProperty) LayoutPlayer();
    }

    private bool _dockEdgeArmed;
    private double? _lastDockDistance;
    private double _closestDockDistance = double.MaxValue;

    internal void RevealDockAtEdge(double distanceFromBottom)
    {
        if (!Shell.Playback.HasTrack) return;
        // A downward sweep from the collapse button must not reopen the dock.
        var previous = _lastDockDistance;
        _lastDockDistance = distanceFromBottom;
        _closestDockDistance = Math.Min(_closestDockDistance, distanceFromBottom);
        if (distanceFromBottom >= 88 || distanceFromBottom >= _closestDockDistance + 16) _dockEdgeArmed = true;
        if (_dockEdgeArmed && distanceFromBottom < previous && distanceFromBottom is >= 0 and <= 84 && Shell.FloatingDockEnabled &&
            !Shell.IsPlayerExpanded && !FullPlayOverlay.IsExpanded && !Shell.IsQueuePaneOpen)
            Shell.ToggleDockCommand.Execute(null);
    }

    private void UpdateDockIndicator(double barProgress)
    {
        _playerVisualProgress = barProgress;
        var show = Shell.FloatingDockEnabled && barProgress < 0.48;
        var t = show ? Math.Clamp((0.48 - barProgress) / 0.48, 0, 1) : 0;
        var eased = t * t * (3 - 2 * t);
        DockIndicator.IsVisible = eased > 0.001;
        DockIndicator.Opacity = eased;
        _dockIndicatorScale.ScaleX = 0.52 + 0.48 * eased;
        _dockIndicatorOffset.Y = 6 * (1 - eased);
    }

    private void OnPlayerRevealTransitionChanged(bool active, bool expanding)
    {
        SKRectI? restingCaptureArea = null;
        if (active && expanding) restingCaptureArea = ComputeRestingDockCaptureArea();
        ShellBottomPlayerBar.SetRevealTransition(active, expanding, restingCaptureArea);
    }

    private SKRectI? ComputeRestingDockCaptureArea()
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel) return null;
        var width = PlayerLayer.Bounds.Width;
        var fallbackHeight = Shell.FloatingDockEnabled ? 92d : 100d;
        var height = Math.Max(fallbackHeight, Math.Max(PlayerLayer.Bounds.Height, ShellBottomPlayerBar.Bounds.Height));
        if (width <= 0 || height <= 0) return null;
        if (PlayerLayer.TranslatePoint(default, topLevel) is not { } origin) return null;

        var scale = topLevel.RenderScaling;
        if (!(scale > 0) || !double.IsFinite(scale)) scale = 1;
        var maxWidth = Math.Max(1, (int)Math.Floor(topLevel.ClientSize.Width * scale));
        var maxHeight = Math.Max(1, (int)Math.Floor(topLevel.ClientSize.Height * scale));
        var bottomEdge = origin.Y + PlayerLayer.Bounds.Height;
        var left = Math.Clamp((int)Math.Floor(origin.X * scale), 0, maxWidth - 1);
        var top = Math.Clamp((int)Math.Floor((bottomEdge - height) * scale), 0, maxHeight - 1);
        var right = Math.Clamp((int)Math.Ceiling((origin.X + width) * scale), left + 1, maxWidth);
        // Extend capture to window bottom so the pill's slide-in path through the 14px bottom gap is covered 1:1.
        return new SKRectI(left, top, right, maxHeight);
    }

    private SKRectI? ComputeMorphStripCaptureArea()
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel) return null;
        var scale = topLevel.RenderScaling;
        if (!(scale > 0) || !double.IsFinite(scale)) scale = 1;
        var maxWidth = Math.Max(1, (int)Math.Floor(topLevel.ClientSize.Width * scale));
        var maxHeight = Math.Max(1, (int)Math.Floor(topLevel.ClientSize.Height * scale));
        var stripHeight = (int)Math.Ceiling(116 * scale);
        var top = Math.Clamp(maxHeight - stripHeight, 0, maxHeight - 1);
        return new SKRectI(0, top, maxWidth, maxHeight);
    }

    private void LayoutPlayer()
    {
        var progress = Math.Clamp(DockProgress, 0, 1);
        var sidebar = Nav.IsPaneOpen ? Nav.OpenPaneLength : Nav.CompactPaneLength;
        var inset = Math.Max(16, (Bounds.Width - sidebar - 1180) / 2);
        var queueMargin = new Thickness(0, 46, 0, 6 * progress);
        if (QueueOverlay.Margin != queueMargin) QueueOverlay.Margin = queueMargin;
        var playerMargin = new Thickness((sidebar + inset) * progress, 0, inset * progress, 14 * progress);
        if (PlayerLayer.Margin != playerMargin) PlayerLayer.Margin = playerMargin;
        var sidebarMargin = new Thickness(0, 46, 0, 100 * (1 - progress));
        if (SidebarLayout.Margin != sidebarMargin) SidebarLayout.Margin = sidebarMargin;
        // Avoid re-measuring the entire routed page on every frame of the dock morph.
        var contentMargin = Shell.FloatingDockEnabled || progress > 0 ? default : new Thickness(0, 0, 0, 100);
        if (ContentHost.Margin != contentMargin) ContentHost.Margin = contentMargin;
        var morphStrip = progress is > 0 and < 1 ? ComputeMorphStripCaptureArea() : null;
        ShellBottomPlayerBar.SetDockProgress(progress, morphStrip);
        UpdateDockIndicator(_playerVisualProgress);
    }

    private void SyncSelection(string route)
    {
        foreach (var item in new[] { HomeNav, SearchNav, LibraryNav, AlbumsNav, ArtistsNav, FavoritesNav, PlaylistsNav, HitsNav, SettingsNav })
            item.Classes.Set("selected", string.Equals(item.Tag as string, route, StringComparison.Ordinal));
    }

    private void ShowRoute(string route)
    {
        if (route is "FullPlay" or "Hits")
        {
            ShowImmersive(route);
            return;
        }

        if (!_pageCache.TryGetValue(route, out var page))
        {
            page = _createPage(route);
            if (IsCacheableRoute(route))
            {
                _pageCache[route] = page;
            }
        }

        ContentHost.Content = page;

    }

}
