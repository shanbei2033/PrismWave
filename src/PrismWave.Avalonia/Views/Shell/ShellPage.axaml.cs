using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Views.Placeholders;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Navigation;
using PrismWave_WinUI.ViewModels.Shell;

namespace PrismWave.Avalonia.Views.Shell;

public partial class ShellPage : UserControl
{
    private bool _isShellLoaded;
    private Control? _queueFocusReturnTarget;
    private int _queueFocusRevision;
    private readonly Dictionary<string, Control> _pageCache = new(StringComparer.Ordinal);
    private ShellViewModel Shell => App.Services.Shell;

    /// <summary>
    /// 固定主路由的页面实例缓存：页面仅是视图（VM 为启动单例），缓存后切换页面免 XAML 重实例化。
    /// 嵌套路由（详情页，带路由参数）与沉浸路由（FullPlay/Hits，需重新加载歌词）不缓存。
    /// </summary>
    private static bool IsCacheableRoute(string route) =>
        route is "Home" or "Search" or "Library" or "Albums" or "Artists" or "Favorites" or "Settings";

    public ShellPage()
    {
        StartupLog.Write("[Avalonia] ShellPage constructor");
        InitializeComponent();
        DataContext = Shell;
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
        Shell.NavigationRequested -= Shell_NavigationRequested;
        Shell.PropertyChanged -= Shell_PropertyChanged;
        PlaybackQueuePane.CloseRequested -= QueuePane_CloseRequested;
        ++_queueFocusRevision;
        _queueFocusReturnTarget = null;

        if (TopLevel.GetTopLevel(this) is { } topLevel)
        {
            topLevel.KeyDown -= TopLevel_KeyDown;
        }
    }

    private void TopLevel_KeyDown(object? sender, KeyEventArgs e)
    {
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
        SyncSelection(request.Route);
        if (request.Route is "FullPlay" or "Hits")
        {
            ShowImmersive(request.Route);
            return;
        }

        HideFullPlay();
        ShowRoute(request.Route);
    }

    private void ShowImmersive(string route) => ShowImmersive(FullPlayOverlay, FullPlayHost,
        route == "Hits" ? new Views.Hits.HitsStatusPage() : new Views.Player.FullPlayPage());

    internal static void ShowImmersive(AnimatedReveal overlay, PageTransitionHost host, Control page)
    {
        // Populate a closed overlay before revealing it. The outer reveal owns entry/exit;
        // the page host only cross-fades navigation within the immersive surface.
        host.Content = page;
        overlay.IsExpanded = true;
    }

    private void HideFullPlay() => _ = HideFullPlayAsync(FullPlayOverlay, FullPlayHost);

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
            page = RoutePageFactory.Create(route);
            if (IsCacheableRoute(route))
            {
                _pageCache[route] = page;
            }
        }

        ContentHost.Content = page;

    }

}
