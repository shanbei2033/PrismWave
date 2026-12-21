using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Views.Shell;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Shell;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class TrackContextMenuLayoutTests
{
    [AvaloniaTheory]
    [InlineData(true, false, false, false, 0, false)]
    [InlineData(true, false, true, false, 3, false)]
    [InlineData(true, true, true, true, 2, false)]
    [InlineData(true, false, false, false, 1, true)]
    [InlineData(true, true, false, false, 0, true)]
    [InlineData(false, false, false, false, 0, false)]
    public async Task TrackContextMenuAndPlaylistSubmenu_MeasureTightlyWithoutTrailingGap(
        bool floatingDock,
        bool isLocal,
        bool inLibrary,
        bool hasRemoveQueue,
        int playlistCount,
        bool platinumTheme)
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var playlistFixture = new PlaylistFixture();
        var track = CreateTrack(isLocal);
        for (var i = 0; i < playlistCount; i++)
            await playlistFixture.Store.CreateAsync($"歌单 {i + 1}", i == 0 ? track : null);

        var settings = new MemorySettings(floatingDock);
        var (shell, list, _) = CreateShellWithTrackList(settings, track);
        var window = CreateWindow(shell, platinumTheme);
        try
        {
            var host = shell.FindControl<PageTransitionHost>("ContentHost")!;
            Assert.Equal(floatingDock, host.Classes.Contains("docked"));
            Assert.Equal(floatingDock ? 118 : 0, list.Margin.Bottom);

            var row = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(0));
            var actions = CreateActions(playlistFixture.Store, isLocal, inLibrary, hasRemoveQueue);
            var menu = TrackContextMenu.Build(row, track, actions);
            row.ContextMenu = menu;
            menu.Open(row);
            Render(window);

            Assert.True(menu.IsOpen);
            var menuScroll = Assert.Single(menu.GetVisualDescendants().OfType<ScrollViewer>());
            AssertTightVerticalLayout("TopContextMenu", menu, menuScroll, menu.Items);

            var playlistsItem = menu.Items.OfType<MenuItem>().Single(i => i.Name == "AddToPlaylist");
            playlistsItem.IsSubMenuOpen = true;
            Render(window);

            Assert.True(playlistsItem.IsSubMenuOpen);
            var firstSubItem = Assert.IsAssignableFrom<Control>(playlistsItem.Items[0]);
            var subScroll = firstSubItem.FindAncestorOfType<ScrollViewer>();
            Assert.NotNull(subScroll);
            var subBorder = subScroll.FindAncestorOfType<Border>();
            Assert.NotNull(subBorder);
            AssertTightVerticalLayout("PlaylistSubmenu", subBorder, subScroll, playlistsItem.Items);

            playlistsItem.IsSubMenuOpen = false;
            menu.Close();
            row.ContextMenu = null;
            Render(window);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ProductionThemeWithoutGlobalFluentTheme_DockedShell_HasNoMenuBottomGap()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var playlistFixture = new PlaylistFixture();
        var track = CreateTrack(isLocal: false);
        await playlistFixture.Store.CreateAsync("晚安歌单");

        var applicationStyles = Application.Current!.Styles.ToArray();
        var windowTheme = Application.Current.FindResource(typeof(Window)) as ControlTheme;
        Application.Current.Styles.Clear();
        Window? window = null;
        try
        {
            var settings = new MemorySettings(floatingDockEnabled: true);
            var (shell, list, _) = CreateShellWithTrackList(settings, track);
            window = CreateWindow(shell, platinumTheme: false, theme: windowTheme);

            Assert.Equal(118, list.Margin.Bottom);

            var row = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(0));
            var menu = TrackContextMenu.Build(row, track, CreateActions(playlistFixture.Store, false, false, false));
            row.ContextMenu = menu;
            menu.Open(row);
            Render(window);

            var menuScroll = Assert.Single(menu.GetVisualDescendants().OfType<ScrollViewer>());
            AssertTightVerticalLayout("ProdTopContextMenu", menu, menuScroll, menu.Items);

            var playlistsItem = menu.Items.OfType<MenuItem>().Single(i => i.Name == "AddToPlaylist");
            playlistsItem.IsSubMenuOpen = true;
            Render(window);

            var firstSubItem = Assert.IsAssignableFrom<Control>(playlistsItem.Items[0]);
            var subScroll = firstSubItem.FindAncestorOfType<ScrollViewer>();
            Assert.NotNull(subScroll);
            var subBorder = subScroll.FindAncestorOfType<Border>();
            Assert.NotNull(subBorder);
            AssertTightVerticalLayout("ProdPlaylistSubmenu", subBorder, subScroll, playlistsItem.Items);

            playlistsItem.IsSubMenuOpen = false;
            menu.Close();
            row.ContextMenu = null;
            Render(window);
        }
        finally
        {
            window?.Close();
            foreach (var style in applicationStyles) Application.Current.Styles.Add(style);
        }
    }

    [AvaloniaFact]
    public void DockedShell_FaMenuFlyout_DoesNotReceiveBottomDockInset()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;

        var settings = new MemorySettings(floatingDockEnabled: true);
        var button = new Button { Content = "专辑卡片", Width = 140, Height = 40 };
        var pageScroll = new ScrollViewer { Content = button };
        var playback = new PlaybackViewModel(SettingsPageUiTests.Stub<IPlaybackService>.Create(), SettingsPageUiTests.Stub<ILyricsService>.Create());
        var shellVm = new ShellViewModel(settings, SettingsPageUiTests.Stub<ILibraryService>.Create(), playback);
        var shell = new ShellPage(shellVm, _ => pageScroll);
        var window = CreateWindow(shell, platinumTheme: false);
        try
        {
            Assert.Equal(118, button.Margin.Bottom);

            var flyout = new FAMenuFlyout();
            flyout.Items.Add(new MenuFlyoutItem { Text = "全部播放" });
            flyout.Items.Add(new MenuFlyoutItem { Text = "添加到播放队列" });
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(new MenuFlyoutItem { Text = "重命名" });
            button.ContextFlyout = flyout;
            flyout.ShowAt(button);
            Render(window);

            var firstItem = flyout.Items.OfType<MenuFlyoutItem>().First();
            var presenter = firstItem.FindAncestorOfType<FAMenuFlyoutPresenter>();
            Assert.NotNull(presenter);
            var flyoutScroll = firstItem.FindAncestorOfType<ScrollViewer>();
            Assert.NotNull(flyoutScroll);
            var svContent = Assert.IsAssignableFrom<Control>(flyoutScroll.Content);
            Assert.InRange(svContent.Margin.Bottom, 0.0, 8.0);

            var visibleItems = flyout.Items.OfType<Control>().Where(c => c.IsEffectivelyVisible).ToList();
            Assert.Equal(flyout.Items.Count, visibleItems.Count);
            var itemsSum = visibleItems.Sum(c => c.Bounds.Height + c.Margin.Top + c.Margin.Bottom);
            Assert.InRange(presenter.Bounds.Height - itemsSum, 0.0, 20.0);

            flyout.Hide();
            Render(window);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task TogglingFloatingDockWhileMenuOpen_KeepsMenuTightAndUpdatesPageScrollInset()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var playlistFixture = new PlaylistFixture();
        var track = CreateTrack(isLocal: false);

        var settings = new MemorySettings(floatingDockEnabled: false);
        var (shell, list, _) = CreateShellWithTrackList(settings, track);
        var window = CreateWindow(shell, platinumTheme: false);
        try
        {
            Assert.Equal(0, list.Margin.Bottom);

            var row = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(0));
            var menu = TrackContextMenu.Build(row, track, CreateActions(playlistFixture.Store, false, false, false));
            row.ContextMenu = menu;
            menu.Open(row);
            Render(window);

            var playlistsItem = menu.Items.OfType<MenuItem>().Single(i => i.Name == "AddToPlaylist");
            playlistsItem.IsSubMenuOpen = true;
            Render(window);

            await settings.SaveAsync(settings.Current with { FloatingDockEnabled = true });
            Render(window);

            Assert.Equal(118, list.Margin.Bottom);

            var menuScroll = Assert.Single(menu.GetVisualDescendants().OfType<ScrollViewer>());
            AssertTightVerticalLayout("ToggledTopContextMenu", menu, menuScroll, menu.Items);

            var firstSubItem = Assert.IsAssignableFrom<Control>(playlistsItem.Items[0]);
            var subScroll = firstSubItem.FindAncestorOfType<ScrollViewer>();
            Assert.NotNull(subScroll);
            var subBorder = subScroll.FindAncestorOfType<Border>();
            Assert.NotNull(subBorder);
            AssertTightVerticalLayout("ToggledPlaylistSubmenu", subBorder, subScroll, playlistsItem.Items);

            await settings.SaveAsync(settings.Current with { FloatingDockEnabled = false });
            Render(window);
            Assert.Equal(0, list.Margin.Bottom);

            playlistsItem.IsSubMenuOpen = false;
            menu.Close();
            row.ContextMenu = null;
            Render(window);
        }
        finally { window.Close(); }
    }

    private static void AssertTightVerticalLayout(
        string label,
        Control container,
        ScrollViewer scrollViewer,
        ItemCollection items)
    {
        var visibleItems = items.OfType<Control>().Where(c => c.IsEffectivelyVisible).ToList();
        Assert.NotEmpty(visibleItems);
        Assert.Equal(items.Count, visibleItems.Count);
        Assert.True(container.Bounds.Height > 0, $"{label}: container height must be positive.");

        var svContent = Assert.IsAssignableFrom<Control>(scrollViewer.Content);
        Assert.InRange(svContent.Margin.Bottom, 0.0, 8.0);

        var itemsSum = visibleItems.Sum(c => c.Bounds.Height + c.Margin.Top + c.Margin.Bottom);
        var first = visibleItems[0];
        var last = visibleItems[^1];
        var firstTop = first.TranslatePoint(new Point(0, 0), container)!.Value.Y;
        var lastBottom = last.TranslatePoint(new Point(0, last.Bounds.Height), container)!.Value.Y;
        var topPad = firstTop;
        var bottomPad = container.Bounds.Height - lastBottom;

        Assert.InRange(topPad, 1.0, 12.0);
        Assert.InRange(bottomPad, 1.0, 12.0);
        Assert.True(Math.Abs(bottomPad - topPad) <= 2.5,
            $"{label}: asymmetric vertical padding top={topPad:F2}, bottom={bottomPad:F2}, container={container.Bounds.Height:F2}, itemsSum={itemsSum:F2}.");
        Assert.InRange(container.Bounds.Height - itemsSum, 2.0, 20.0);
    }

    private static TrackModel CreateTrack(bool isLocal) => isLocal
        ? new TrackModel("local:1", @"C:\Music\sample.flac", "测试本地曲目", "测试歌手", "测试专辑", "03:45", null, IsRemote: false)
        : new TrackModel("netease:1", "online://netease/1", "测试在线曲目", "测试歌手", "测试专辑", "03:30", null,
            IsRemote: true, Provider: "netease", OnlineProviderTrackId: "1");

    private static TrackMenuActions CreateActions(UserPlaylistStore store, bool isLocal, bool inLibrary, bool hasRemoveQueue) =>
        new(
            Play: () => { },
            AddToQueue: () => { },
            PlayNext: () => { },
            Favorite: () => Task.CompletedTask,
            AddToLibrary: () => Task.CompletedTask,
            ViewAlbum: () => { },
            ViewArtist: () => { },
            OpenLocation: () => { },
            RemoveLibrary: () => Task.CompletedTask,
            Properties: () => Task.CompletedTask,
            Playlists: store,
            NewPlaylistName: () => Task.FromResult<string?>(null),
            IsFavorite: false,
            InLibrary: inLibrary,
            IsLocal: isLocal,
            RemoveQueue: hasRemoveQueue ? () => { } : null,
            ViewPlaylists: () => { });

    private static (ShellPage Shell, ListBox List, ScrollViewer PageScroll) CreateShellWithTrackList(
        ISettingsService settings,
        TrackModel track)
    {
        var list = new ListBox
        {
            ItemsSource = new[] { track },
            ItemTemplate = new FuncDataTemplate<TrackModel>((t, _) =>
                new Grid
                {
                    Height = 56,
                    Background = Brushes.Transparent,
                    Children = { new TextBlock { Text = t?.Title ?? string.Empty } }
                })
        };
        var pageScroll = new ScrollViewer { Content = list };
        var playback = new PlaybackViewModel(SettingsPageUiTests.Stub<IPlaybackService>.Create(), SettingsPageUiTests.Stub<ILyricsService>.Create());
        var shellVm = new ShellViewModel(settings, SettingsPageUiTests.Stub<ILibraryService>.Create(), playback);
        var shell = new ShellPage(shellVm, _ => pageScroll);
        return (shell, list, pageScroll);
    }

    private static Window CreateWindow(Control content, bool platinumTheme, ControlTheme? theme = null)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root) { Source = new Uri(root, "Themes/PrismTokens.axaml") });

        var window = new Window
        {
            Content = content,
            Theme = theme,
            Width = 1280,
            Height = 800,
            RequestedThemeVariant = platinumTheme ? ThemeVariant.Light : ThemeVariant.Dark,
            Background = platinumTheme ? Brushes.WhiteSmoke : Brushes.Black
        };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root)
        {
            Source = new Uri(root, platinumTheme ? "Themes/PlatinumControls.axaml" : "Themes/MacControls.axaml")
        });
        window.Show();
        Render(window);
        return window;
    }

    private static void Render(TopLevel window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class PlaylistFixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "PrismWave-menu-layout-" + Guid.NewGuid().ToString("N"));
        public UserPlaylistStore Store { get; }

        public PlaylistFixture()
        {
            Directory.CreateDirectory(_directory);
            Store = new UserPlaylistStore(Path.Combine(_directory, "playlists.json"));
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }
    }

    private sealed class MemorySettings(bool floatingDockEnabled) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new(
            "zh-CN", false, true, "wasapi-shared", "auto", true, 220,
            [], [], [], [], [], [],
            new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()),
            FloatingDockEnabled: floatingDockEnabled);

        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }
}
