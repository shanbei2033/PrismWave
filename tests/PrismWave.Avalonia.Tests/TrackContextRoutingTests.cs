using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls.Home;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Views.Home;
using PrismWave.Avalonia.Views.Library;
using PrismWave.Avalonia.Views.Search;
using PrismWave.Avalonia.Views.Shell;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Home;
using PrismWave_WinUI.ViewModels.Library;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Search;
using PrismWave_WinUI.ViewModels.Shell;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed partial class TrackContextRoutingTests
{
    [AvaloniaFact]
    public async Task ProductionThemeWithoutGlobalFluentThemeRendersMenuAndSubmenu()
    {
        var applicationStyles = Application.Current!.Styles.ToArray();
        var windowTheme = Application.Current.FindResource(typeof(Window)) as ControlTheme;
        Application.Current.Styles.Clear();
        Window? window = null;
        try
        {
            using var data = new ServicesFixture();
            await data.Services.Playlists.CreateAsync("原生主题歌单");
            var row = new Grid { Background = Brushes.Transparent, Height = 70,
                Children = { new TextBlock { Text = data.Songs[1].Title } } };
            window = WindowFor(row, theme: windowTheme);
            var menu = TrackContextMenu.Create(row, data.Songs[1]);
            row.ContextMenu = menu;
            menu.Open(row);
            Render(window);
            Assert.True(menu.IsOpen);
            Assert.NotNull(menu.Template);
            Assert.True(menu.Bounds.Width > 100 && menu.Bounds.Height > 100);
            var properties = Item(menu, "TrackProperties");
            Assert.NotNull(TopLevel.GetTopLevel(properties));
            Assert.True(properties.Bounds.Width > 0 && properties.Bounds.Height > 0);
            var parent = Item(menu, "AddToPlaylist");
            Hover(parent);
            await Until(window, () => parent.IsSubMenuOpen);
            var choice = parent.Items.OfType<MenuItem>().First();
            Assert.NotNull(TopLevel.GetTopLevel(choice));
            Assert.True(choice.Bounds.Width > 0 && choice.Bounds.Height > 0);
            Save(window, "production-theme-no-global-fluent.png");
            parent.IsSubMenuOpen = false;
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
    public void HandledNativeReleaseStillOpensExactlyOneMenu()
    {
        using var data = new ServicesFixture();
        var list = new ListBox { ItemsSource = data.Songs };
        var window = WindowFor(list);
        try
        {
            var builds = 0;
            // Simulate an ancestor/child consuming the release before Control can
            // synthesize ContextRequested. The song handler must still own it.
            window.AddHandler(InputElement.PointerReleasedEvent, (_, e) => e.Handled = true,
                RoutingStrategies.Tunnel, true);
            var input = TrackContextInput.Attach(list, (row, item) => {
                builds++;
                return TrackContextMenu.Create(row, item);
            });
            RightClick(window, (Control)list.ContainerFromIndex(1)!);
            Assert.True(input.OpenMenu?.IsOpen);
            Assert.Equal(1, builds);
            Assert.Equal(data.Songs[1].Path, Assert.IsType<TrackModel>(Item(input.OpenMenu!, "TrackProperties").Tag).Path);
            Assert.Equal(0, data.Playback.PlayCalls);
            Save(window, "handled-release-menu.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)] [InlineData(false)]
    public async Task NewPlaylistDialogCreatesWithTargetSongOrCancelsWithoutSaving(bool create)
    {
        using var data = new ServicesFixture();
        var song = data.Songs[1];
        var list = new ListBox { ItemsSource = new[] { song } };
        var input = TrackContextInput.Attach(list, TrackContextMenu.Create);
        var window = WindowFor(list);
        try
        {
            RightClick(window, (Control)list.ContainerFromIndex(0)!);
            var parent = Item(input.OpenMenu!, "AddToPlaylist");
            Hover(parent);
            await Until(window, () => parent.IsSubMenuOpen);
            Click(parent.Items.OfType<MenuItem>().Single(i => i.Name == "CreatePlaylist"));
            await Until(window, () => window.GetVisualDescendants().OfType<FluentAvalonia.UI.Controls.ContentDialog>().Any());
            var dialog = window.GetVisualDescendants().OfType<FluentAvalonia.UI.Controls.ContentDialog>().Single();
            Assert.False(dialog.IsPrimaryButtonEnabled);
            Assert.IsType<TextBox>(dialog.Content).Text = "我的新歌单";
            Render(window);
            Assert.True(dialog.IsPrimaryButtonEnabled);
            Save(window, "new-playlist-" + create + ".png");
            var text = create ? "创建并添加" : "取消";
            Click(dialog.GetVisualDescendants().OfType<Button>().First(b => b.Content?.ToString() == text));
            await Until(window, () => !window.GetVisualDescendants().Contains(dialog));
            if (create)
            {
                await Until(window, () => data.Services.Playlists.Playlists.Count == 1);
                var restored = new UserPlaylistStore(data.PlaylistFile);
                Assert.Equal(song.Path, Assert.Single(Assert.Single(restored.Playlists).Tracks).Path);
            }
            else Assert.Empty(data.Services.Playlists.Playlists);
            Assert.Equal(0, data.Playback.PlayCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FailedLibraryActionClosesMenuAndDisplaysError()
    {
        using var data = new ServicesFixture();
        data.Library.FailAdd = true;
        var song = data.Songs[1] with { Id = "failed", Path = "online://netease/failed" };
        var list = new ListBox { ItemsSource = new[] { song } };
        var input = TrackContextInput.Attach(list, TrackContextMenu.Create);
        var window = WindowFor(list);
        try
        {
            RightClick(window, (Control)list.ContainerFromIndex(0)!);
            var menu = input.OpenMenu!;
            Click(Item(menu, "AddToLibrary"));
            await Until(window, () => window.GetVisualDescendants().OfType<FluentAvalonia.UI.Controls.ContentDialog>().Any());
            var dialog = window.GetVisualDescendants().OfType<FluentAvalonia.UI.Controls.ContentDialog>().Single();
            Assert.Equal("操作未完成", dialog.Title);
            Assert.Equal("测试写入失败", dialog.Content);
            Assert.False(menu.IsOpen);
            dialog.Hide();
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("Library")] [InlineData("Favorites")] [InlineData("LocalAlbumDetail")]
    [InlineData("ArtistDetail")] [InlineData("Playlists")] [InlineData("AlbumDetail")]
    [InlineData("TopPlaylist")] [InlineData("Trending")] [InlineData("Search")] [InlineData("Queue")]
    public async Task ProductionSongSurfacesOpenActualMenuAndUseRightClickedSong(string surface)
    {
        using var data = new ServicesFixture();
        await data.Services.Playlists.CreateAsync("测试歌单", data.Songs[1]);
        data.Playback.Play(data.Songs[0], data.Songs);
        Control page = surface switch {
            "Trending" => new TrendingSongList { ItemsSource = data.HomeSongs },
            "Queue" => new QueuePane { DataContext = data.Services.Playback },
            _ => RoutePageFactory.Create(surface)
        };
        var window = WindowFor(page);
        try
        {
            Render(window);
            if (page is PlaylistsPage) Click(page.GetVisualDescendants().OfType<Button>().Single(b => b.Tag is UserPlaylist));
            var target = page.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == data.Songs[1].Title);
            var owner = target.GetVisualAncestors().First(v => v is ListBox || v is FluentAvalonia.UI.Controls.ItemsRepeater) as Control;
            var builds = 0;
            var input = TrackContextInput.Attach(owner!, (row, item) => {
                builds++;
                return TrackContextMenu.Create(row, item);
            });
            var selections = owner is ListBox list ? list.SelectedIndex : -1;
            var plays = data.Playback.PlayCalls;
            RightClick(window, target);
            var menu = Assert.IsType<ContextMenu>(input.OpenMenu);
            Assert.True(menu.IsOpen);
            Assert.Equal(1, builds);
            Assert.Equal(selections, owner is ListBox lb ? lb.SelectedIndex : -1);
            Assert.Equal(plays, data.Playback.PlayCalls);
            Assert.Equal(data.Songs[1].Path, Assert.IsType<TrackModel>(Item(menu, "TrackProperties").Tag).Path);
            Assert.Equal("从我最爱的移除", Item(menu, "FavoriteTrack").Header);
            Assert.Equal("我的歌单", Item(menu, "AddToPlaylist").Header);
            Assert.Equal("属性", Item(menu, "TrackProperties").Header);
            Assert.False(Item(menu, "AddToLibrary").IsEnabled);
            var parent = Item(menu, "AddToPlaylist");
            Hover(parent);
            await Until(window, () => parent.IsSubMenuOpen);
            Assert.False(parent.Items.OfType<MenuItem>().First(i => i.Name!.StartsWith("Playlist_")).IsEnabled);
            Save(window, "production-menu-" + surface + ".png");
            menu.Close();
            RightClick(window, target);
            Assert.True(input.OpenMenu!.IsOpen);
            Assert.Equal(2, builds);
            Click(Item(input.OpenMenu, "TrackProperties"));
            await Until(window, () => data.Services.Shell.SelectedRoute == "TrackProperties");
            Assert.Equal(data.Songs[1].Path, data.Services.Shell.PropertiesTrack!.Path);
            Assert.Equal(plays, data.Playback.PlayCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(860, false)]
    [InlineData(1280, true)] [InlineData(1280, false)]
    [InlineData(1440, true)] [InlineData(1440, false)]
    [InlineData(1600, true)] [InlineData(1600, false)]
    [InlineData(1920, true)] [InlineData(1920, false)]
    public async Task RecommendationMenuAndClickUseTheVisibleQueueAndRefreshKeepsPlayback(int width, bool expanded)
    {
        using var data = new ServicesFixture(10);
        var home = new HomeViewModel(new HomeStub(data.HomeSongs), data.Playback, null,
            new DemoBatches(), () => [], () => [], data.Services.SettingsService);
        typeof(AppServices).GetProperty(nameof(AppServices.Home))!.SetValue(data.Services, home);
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        data.Services.Shell.Navigate("Home");
        var shell = new ShellPage();
        var window = WindowFor(shell, width);
        try
        {
            shell.FindControl<SplitView>("Nav")!.IsPaneOpen = expanded;
            Render(window);
            var page = Assert.IsType<HomePage>(shell.FindControl<PageTransitionHost>("ContentHost")!.Content);
            var list = page.GetVisualDescendants().OfType<TrendingSongList>().Single();
            var wide = width >= 1280;
            Assert.Equal("发现好歌", list.FindControl<TextBlock>("RecommendationHeading")!.Text);
            Assert.Equal(5, list.LeftTracks.Count);
            Assert.Equal(5, list.RightTracks.Count);
            var left = list.FindControl<ListBox>("LeftList")!;
            var right = list.FindControl<ListBox>("RightList")!;
            Assert.Equal(wide ? 1 : 0, Grid.GetColumn(right));
            Assert.Equal(wide ? 0 : 1, Grid.GetRow(right));
            var input = TrackContextInput.Attach(left, TrackContextMenu.Create);
            RightClick(window, (Control)left.ContainerFromIndex(1)!);
            var menu = Assert.IsType<ContextMenu>(input.OpenMenu);
            Assert.Equal(0, data.Playback.PlayCalls);
            Assert.Equal((-1, -1), (left.SelectedIndex, right.SelectedIndex));
            Click(Item(menu, "PlayTrack"));
            await Until(window, () => data.Playback.PlayCalls == 1);
            Assert.Equal(home.RecommendedTracks.Select(t => t.Title), data.Playback.Queue.Select(t => t.Title));
            Assert.Same(data.Playback.Queue[1], data.Playback.CurrentTrack);
            Assert.Equal((1, -1), (left.SelectedIndex, right.SelectedIndex));
            Click((Control)left.ContainerFromIndex(0)!);
            await Until(window, () => data.Playback.PlayCalls == 2);
            Assert.Equal(0, left.SelectedIndex);
            right.BringIntoView();
            Render(window);
            var second = (Control)right.ContainerFromIndex(1)!;
            second.BringIntoView();
            Render(window);
            Click(second);
            await Until(window, () => data.Playback.PlayCalls == 3);
            Assert.Same(data.Playback.Queue[6], data.Playback.CurrentTrack);
            Save(window, $"recommendation-right-{width}-{expanded}.png");
            Assert.Equal((-1, 1), (left.SelectedIndex, right.SelectedIndex));

            left.BringIntoView();
            Render(window);
            var first = (Control)left.ContainerFromIndex(0)!;
            first.BringIntoView();
            Render(window);
            Click(first);
            await Until(window, () => data.Playback.PlayCalls == 4);
            Assert.Equal((0, -1), (left.SelectedIndex, right.SelectedIndex));
            var old = data.Playback.Queue;
            // A resolved queue entry can have a different ID. Prefer its path across both columns.
            data.Playback.Play(old[7] with { Id = old[0].Id }, old);
            Render(window);
            Assert.Equal((-1, 2), (left.SelectedIndex, right.SelectedIndex));
            Assert.True(first.Focus());
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Render(window);
            Assert.Equal((-1, 2), (left.SelectedIndex, right.SelectedIndex));
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Render(window);
            Assert.Same(data.Playback.Queue[1], data.Playback.CurrentTrack);
            Assert.Equal((1, -1), (left.SelectedIndex, right.SelectedIndex));
            data.Playback.Stop();
            Render(window);
            Assert.Equal((-1, -1), (left.SelectedIndex, right.SelectedIndex));
            data.Playback.Play(old[0], old);
            Render(window);
            Assert.Equal((0, -1), (left.SelectedIndex, right.SelectedIndex));
            var next = list.FindControl<Button>("NextRecommendationsButton")!;
            next.BringIntoView();
            Render(window);
            Click(next);
            await Until(window, () => home.RecommendedTracks[0].Title == "推荐 2-0");
            Assert.Same(old, data.Playback.Queue);
            Assert.Same(old[0], data.Playback.CurrentTrack);
            Assert.Equal((-1, -1), (left.SelectedIndex, right.SelectedIndex));
            Assert.Equal("为你推荐", list.FindControl<TextBlock>("RecommendationHeading")!.Text);
        }
        finally { window.Close(); }
    }

    private sealed class DemoBatches : IMusicRecommendationService
    {
        public async IAsyncEnumerable<RecommendationBatch> RecommendAsync(RecommendationRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            var batch = request.NextBatch ? 2 : 1;
            yield return new(Enumerable.Range(0, 10).Select(i =>
                new HomeTrackModel($"推荐 {batch}-{i}", $"乐队 {i}", "", "03:00", "netease", null,
                    ProviderTrackId: $"{batch}0{i}")).ToArray(),
                request.NextBatch ? RecommendationReason.Listening : RecommendationReason.Discover);
        }
        public Task ClearAsync() => Task.CompletedTask;
    }

    [AvaloniaFact]
    public void BlankSpaceNeverFallsBackToPlayingSongAndKeyboardStillOpensMenu()
    {
        using var data = new ServicesFixture();
        var list = new ListBox { ItemsSource = data.Songs.Take(2).ToArray(), SelectedIndex = 0,
            ItemTemplate = new global::Avalonia.Controls.Templates.FuncDataTemplate<TrackModel>((t, _) =>
                new TextBlock { Text = t!.Title, Height = 44 }) };
        var input = TrackContextInput.Attach(list, TrackContextMenu.Create);
        var window = WindowFor(list);
        try
        {
            window.MouseDown(new Point(500, 650), MouseButton.Right);
            window.MouseUp(new Point(500, 650), MouseButton.Right);
            Render(window);
            Assert.Null(input.OpenMenu);
            Assert.Equal(0, list.SelectedIndex);
            Assert.True(((Control)list.ContainerFromIndex(0)!).Focus());
            window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
            Render(window);
            Assert.True(input.OpenMenu?.IsOpen);
            Assert.Equal(data.Songs[0].Path, Assert.IsType<TrackModel>(Item(input.OpenMenu!, "TrackProperties").Tag).Path);
            var popup = TopLevel.GetTopLevel(Item(input.OpenMenu!, "TrackProperties"))!;
            popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            popup.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Render(window);
            Assert.False(input.OpenMenu!.IsOpen);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ActualMenuInvokesFavoriteAndLibraryAndPersistsPlaylistForOnlineSong()
    {
        using var data = new ServicesFixture();
        var playlist = await data.Services.Playlists.CreateAsync("夜间");
        var song = data.Songs[1] with { Id = "netease:999", Path = "online://netease/999", IsFavorite = false };
        var list = new ListBox { ItemsSource = new[] { song } };
        var input = TrackContextInput.Attach(list, TrackContextMenu.Create);
        var window = WindowFor(list);
        try
        {
            var row = (Control)list.ContainerFromIndex(0)!;
            RightClick(window, row);
            Assert.Equal("添加到我最爱的", Item(input.OpenMenu!, "FavoriteTrack").Header);
            Click(Item(input.OpenMenu!, "FavoriteTrack"));
            await Until(window, () => data.Library.Favorites.Any(t => t.Path == song.Path));
            RightClick(window, row);
            Assert.Equal("从我最爱的移除", Item(input.OpenMenu!, "FavoriteTrack").Header);
            Assert.True(Item(input.OpenMenu!, "AddToLibrary").IsEnabled);
            Click(Item(input.OpenMenu!, "AddToLibrary"));
            await Until(window, () => data.Library.Tracks.Any(t => t.Path == song.Path));
            RightClick(window, row);
            Assert.False(Item(input.OpenMenu!, "AddToLibrary").IsEnabled);
            var parent = Item(input.OpenMenu!, "AddToPlaylist");
            Hover(parent);
            await Until(window, () => parent.IsSubMenuOpen);
            Click(parent.Items.OfType<MenuItem>().Single(i => i.Name == "Playlist_" + playlist.Id));
            await Until(window, () => new UserPlaylistStore(data.PlaylistFile).Playlists[0].Tracks.Count == 1);
            Assert.Equal(song.Path, new UserPlaylistStore(data.PlaylistFile).Playlists[0].Tracks[0].Path);
            Assert.Equal(0, data.Playback.PlayCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(1280, true)] [InlineData(1280, false)]
    [InlineData(1440, true)] [InlineData(1440, false)]
    [InlineData(1600, true)] [InlineData(1600, false)]
    [InlineData(1920, true)] [InlineData(1920, false)]
    public async Task SearchRendersEarlyBatchAndInsertsDomesticResultsAboveAudius(int width, bool expanded)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var data = new ServicesFixture(searchProviders: new OnlineProviderService(adapters:
            [new SearchAdapter("audius", Task.CompletedTask), new SearchAdapter("netease", pending.Task)]));
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        data.Services.Shell.Navigate("Search");
        var shell = new ShellPage();
        var window = WindowFor(shell, width);
        try
        {
            shell.FindControl<SplitView>("Nav")!.IsPaneOpen = expanded;
            var page = Assert.IsType<SearchPage>(shell.FindControl<PageTransitionHost>("ContentHost")!.Content);
            Grid Row(string provider) => page.GetVisualDescendants().OfType<Grid>()
                .Single(row => row.Tag is SearchResultModel result && result.ProviderKey == provider && row.IsEffectivelyVisible);
            var wave = Assert.Single(page.GetVisualDescendants().OfType<SearchWave>());
            Assert.False(wave.IsEffectivelyVisible);
            var vm = data.Services.Search;
            vm.Query = "夏天";
            var search = vm.RunSearchCommand.ExecuteAsync(null);
            await Until(window, () => page.GetVisualDescendants().OfType<Grid>()
                .Any(row => row.Tag is SearchResultModel { ProviderKey: "audius" } && row.IsEffectivelyVisible));
            Render(window);
            Save(window, $"early-{width}-{expanded}.png");
            Assert.True(vm.IsSearching);
            Assert.True(Row("audius").Bounds.Height > 0);
            Assert.Empty(page.GetVisualDescendants().OfType<ProgressBar>());
            Assert.True(wave.IsEffectivelyVisible);
            Assert.Single(page.GetVisualDescendants().OfType<TextBlock>(),
                label => label.IsEffectivelyVisible && label.Text == "正在搜索…");
            var row = Row("audius");
            var waveY = wave.TranslatePoint(default, page)!.Value.Y;
            Assert.InRange(waveY, row.TranslatePoint(default, page)!.Value.Y + row.Bounds.Height,
                page.Bounds.Height - wave.Bounds.Height);
            pending.SetResult();
            await search;
            Render(window);
            Assert.False(vm.IsSearching);
            Assert.False(wave.IsEffectivelyVisible);
            Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(),
                label => label.IsEffectivelyVisible && label.Text == "正在搜索…");
            var domestic = Row("netease");
            var foreign = Row("audius");
            Assert.True(domestic.Bounds.Width > 0);
            Assert.True(domestic.TranslatePoint(default, page)!.Value.Y < foreign.TranslatePoint(default, page)!.Value.Y);
            Save(window, $"search-batch-{width}-{expanded}.png");
        }
        finally { pending.TrySetResult(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task SearchWaveAnimatesBelowTheScrollableResultsAndStopsWhenDisabledOrFinished()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var data = new ServicesFixture(30, new OnlineProviderService(adapters:
            [new SearchAdapter("migu", pending.Task)]));
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        var page = new SearchPage();
        var frames = new Queue<Action<TimeSpan>>();
        var window = WindowFor(page);
        try
        {
            var wave = Assert.Single(page.GetVisualDescendants().OfType<SearchWave>());
            wave.AnimationFrameSchedulerOverride = frames.Enqueue;
            var vm = data.Services.Search;
            vm.Query = "歌曲";
            var running = vm.RunSearchCommand.ExecuteAsync(null);
            Render(window);
            var scroll = page.FindControl<FluentAvalonia.UI.Controls.ItemsRepeater>("ResultsList")!
                .GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            var position = wave.TranslatePoint(default, page)!.Value;
            Assert.True(position.Y >= scroll.TranslatePoint(default, page)!.Value.Y + scroll.Bounds.Height);

            byte[] Frame(int ms)
            {
                Assert.Single(frames);
                frames.Dequeue()(TimeSpan.FromMilliseconds(ms));
                Render(window);
                Save(window, $"wave-{ms:D4}.png");
                using var image = window.CaptureRenderedFrame()!;
                using var output = new MemoryStream();
                image.Save(output);
                return output.ToArray();
            }

            var initial = Frame(0);
            Assert.False(initial.SequenceEqual(Frame(275)));
            scroll.Offset = new Vector(0, 420);
            Render(window);
            Assert.Equal(position, wave.TranslatePoint(default, page)!.Value);
            MotionPreferences.AnimationsEnabled = false;
            Render(window);
            frames.Dequeue()(TimeSpan.FromMilliseconds(550));
            Render(window);
            Assert.Empty(frames);
            Assert.True(wave.IsEffectivelyVisible);
            Save(window, "wave-reduced.png");
            MotionPreferences.AnimationsEnabled = true;
            Render(window);
            Assert.Single(frames);
            pending.SetResult();
            await running;
            Render(window);
            frames.Dequeue()(TimeSpan.FromMilliseconds(825));
            Render(window);
            Assert.False(wave.IsEffectivelyVisible);
            Assert.Empty(frames);
        }
        finally { pending.TrySetResult(); window.Close(); }
    }

    private sealed class SearchAdapter(string key, Task ready) : IOnlineMusicProviderAdapter
    {
        public string ProviderKey => key;
        public async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(string query, CancellationToken token)
        {
            await ready.WaitAsync(token);
            return [new(key, "1", key == "audius" ? query : query + "的风", "测试歌手", "测试专辑", 180)];
        }
        public Task<OnlinePlaybackResolution?> ResolveAsync(OnlineProviderResolveContext context, CancellationToken token)
            => throw new NotSupportedException();
    }

    [AvaloniaTheory]
    [InlineData(1280, true)] [InlineData(1280, false)]
    [InlineData(1440, true)] [InlineData(1440, false)]
    [InlineData(1600, true)] [InlineData(1600, false)]
    [InlineData(1920, true)] [InlineData(1920, false)]
    public async Task PropertiesShowsTargetAndReturnsToSameDetailPageAndScroll(int width, bool expanded)
    {
        using var data = new ServicesFixture(45);
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        data.Services.Shell.Navigate("LocalAlbumDetail");
        var shell = new ShellPage();
        var window = WindowFor(shell, width);
        try
        {
            shell.FindControl<SplitView>("Nav")!.IsPaneOpen = expanded;
            Render(window);
            var host = shell.FindControl<PageTransitionHost>("ContentHost")!;
            var original = Assert.IsType<LocalAlbumDetailPage>(host.Content);
            var scroll = original.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Extent.Height > s.Viewport.Height);
            scroll.Offset = new Vector(0, 350);
            Render(window);
            var offset = scroll.Offset;
            var list = original.FindControl<ListBox>("AlbumTracksList")!;
            var row = (Control)list.ContainerFromIndex(6)!;
            RightClick(window, row);
            var menu = TrackContextInput.Attach(list, TrackContextMenu.Create).OpenMenu!;
            var target = Assert.IsType<TrackModel>(Item(menu, "TrackProperties").Tag);
            Click(Item(menu, "TrackProperties"));
            await Until(window, () => host.Content is TrackPropertiesPage);
            var properties = Assert.IsType<TrackPropertiesPage>(host.Content);
            Assert.Equal(target.Path, Assert.IsType<TrackPropertiesViewModel>(properties.DataContext).Track.Path);
            data.Playback.Play(data.Songs[0]);
            Render(window);
            Assert.Equal(target.Title, properties.FindControl<SelectableTextBlock>("PropertiesTitle")!.Text);
            var values = properties.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
            Assert.Contains(values, text => text.Text == target.Path);
            Assert.Contains(values, text => text.Text == "FLAC");
            Assert.Contains(values, text => text.Text == "96 kHz");
            foreach (var text in values.Where(text => text.IsEffectivelyVisible))
            {
                Assert.True(text.Bounds.Width > 0);
                var position = text.TranslatePoint(default, properties)!.Value;
                Assert.InRange(position.X + text.Bounds.Width, 0, properties.Bounds.Width + 1);
            }
            Save(window, $"properties-{width}-{expanded}.png");
            Click(properties.FindControl<Button>("PropertiesBackButton")!);
            await Until(window, () => ReferenceEquals(host.Content, original));
            Assert.Equal(offset, scroll.Offset);
            Assert.Equal("LocalAlbumDetail", data.Services.Shell.SelectedRoute);
            Assert.Null(data.Services.Shell.PropertiesTrack);
            Assert.Equal(1, data.Playback.PlayCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)] [InlineData(true)]
    public void QueueAndImmersiveReturnStateIsRestoredAndClearedOnPrimaryNavigation(bool immersive)
    {
        using var data = new ServicesFixture();
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        Control? immersivePage = null;
        Control Factory(string route) => route == "FullPlay"
            ? immersivePage = new ScrollViewer { Content = new TextBlock { Text = "沉浸页面", Height = 1800 } }
            : RoutePageFactory.Create(route);
        var shell = new ShellPage(data.Services.Shell, Factory);
        var window = WindowFor(shell);
        try
        {
            if (immersive) data.Services.Shell.Navigate("FullPlay");
            var originalImmersive = immersivePage;
            data.Services.Shell.ToggleQueuePaneCommand.Execute(null);
            Render(window);
            var host = shell.FindControl<PageTransitionHost>("ContentHost")!;
            var original = host.Content;
            data.Services.Shell.ShowTrackProperties(data.Songs[1]);
            Render(window);
            Assert.IsType<TrackPropertiesPage>(host.Content);
            Assert.False(data.Services.Shell.IsQueuePaneOpen);
            data.Services.Shell.Navigate("FullPlay");
            data.Services.Shell.GoBackCommand.Execute(null);
            Render(window);
            Assert.IsType<TrackPropertiesPage>(host.Content);
            Assert.Equal(data.Songs[1].Path, data.Services.Shell.PropertiesTrack!.Path);
            data.Services.Shell.GoBackCommand.Execute(null);
            Render(window);
            Assert.Same(original, host.Content);
            Assert.True(data.Services.Shell.IsQueuePaneOpen);
            if (immersive)
            {
                Assert.Same(originalImmersive, shell.FindControl<PageTransitionHost>("FullPlayHost")!.Content);
                Assert.True(shell.FindControl<AnimatedReveal>("FullPlayOverlay")!.IsExpanded);
            }
            data.Services.Shell.ShowTrackProperties(data.Songs[1]);
            data.Services.Shell.Navigate("Favorites");
            Render(window);
            Assert.IsType<FavoritesPage>(host.Content);
            Assert.Null(data.Services.Shell.PropertiesTrack);
            Assert.False(data.Services.Shell.CanGoBack);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void UnknownMetadataRemainsReadableAndLongPathWraps()
    {
        var track = new TrackModel("local", "C:/" + new string('长', 500) + "/歌曲.flac", "歌曲", "", "", "", null);
        var model = new TrackPropertiesViewModel(track);
        Assert.Equal("未知", model.Artist);
        Assert.Equal("未知", model.Values.Single(v => v.Label == "比特率").Value);
        var page = new TrackPropertiesPage(model, () => { });
        var window = WindowFor(page, 1064);
        try
        {
            var path = page.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text == track.Path);
            Assert.True(path.Bounds.Height > 30);
            Assert.True(path.Bounds.Width <= page.Bounds.Width);
            Save(window, "properties-unknown-long-path.png");
        }
        finally { window.Close(); }
    }

    private static MenuItem Item(ContextMenu menu, string id) => menu.Items.OfType<MenuItem>().Single(i => i.Name == id);
    private static void Hover(MenuItem item)
    {
        var popup = TopLevel.GetTopLevel(item)!;
        popup.MouseMove(item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value);
    }
    private static void Click(Control control)
    {
        var root = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
        root.MouseMove(point); root.MouseDown(point, MouseButton.Left); root.MouseUp(point, MouseButton.Left); Render(root);
    }
    private static void RightClick(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point); window.MouseDown(point, MouseButton.Right); window.MouseUp(point, MouseButton.Right); Render(window);
    }
    private static void Render(TopLevel window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static async Task Until(Window window, Func<bool> condition)
    { for (var i = 0; i < 80 && !condition(); i++) { await Task.Delay(20); Render(window); } Assert.True(condition()); }
    private static Window WindowFor(Control page, int width = 1280, ControlTheme? theme = null)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root) { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Content = page, Theme = theme, Width = width, Height = 800, RequestedThemeVariant = ThemeVariant.Dark, Background = Brushes.Black };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show(); Render(window); return window;
    }
    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is not { Length: > 0 } path) return;
        Directory.CreateDirectory(path); using var frame = window.CaptureRenderedFrame(); frame?.Save(Path.Combine(path, name));
    }

    private sealed class ServicesFixture : IDisposable
    {
        private readonly AppServices? _previous = App.Services;
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "PrismWave-context-test-" + Guid.NewGuid().ToString("N"));
        public AppServices Services { get; }
        public TrackModel[] Songs { get; }
        public HomeTrackModel[] HomeSongs { get; }
        public string PlaylistFile => Path.Combine(_directory, "playlists.json");
        public LibraryStub Library { get; }
        public PlaybackStub Playback { get; } = new();
        public ServicesFixture(int count = 3, IOnlineProviderService? searchProviders = null)
        {
            Songs = Enumerable.Range(0, count).Select(i => new TrackModel("netease:" + i, "online://netease/" + i,
                "歌曲 " + i, "测试歌手", "测试专辑", "03:30", null, IsRemote: true, Provider: "netease",
                IsFavorite: true, BitrateKbps: 960, SampleRateHz: 96000, Channels: 2, Codec: "FLAC", FileSizeBytes: 32000000)).ToArray();
            HomeSongs = Songs.Select(t => new HomeTrackModel(t.Title, t.Artist, t.Album, t.Duration, t.Provider, null, ProviderTrackId: t.Id.Split(':')[1])).ToArray();
            Library = new LibraryStub(Songs);
            Services = (AppServices)Activator.CreateInstance(typeof(AppServices), nonPublic: true)!;
            void Set(string name, object value) => typeof(AppServices).GetProperty(name)!.SetValue(Services, value);
            var settings = new MemorySettings(searchProviders is not null);
            var folders = new LibraryFolderManagerViewModel(Library, SettingsPageUiTests.Stub<IMusicFolderPicker>.Create(), settings);
            Set("SettingsService", settings); Set("LibraryService", Library); Set("PlaybackService", Playback);
            Set("CoverService", SettingsPageUiTests.Stub<ICoverService>.Create());
            var playback = new PlaybackViewModel(Playback, SettingsPageUiTests.Stub<ILyricsService>.Create());
            Set("Playback", playback);
            Set("Shell", new ShellViewModel(settings, Library, playback));
            Set("Library", new LibraryViewModel(Library, Playback, folders)); Set("LibraryFolders", folders);
            Set("Albums", new AlbumsViewModel(Library, Playback));
            Set("Artists", new ArtistsViewModel(Library, Playback));
            Set("Favorites", new FavoritesViewModel(Library, Playback));
            Set("Home", new HomeViewModel(new HomeStub(HomeSongs), Playback));
            Set("Search", new SearchViewModel(searchProviders is null ? SettingsPageUiTests.Stub<IOnlineSearchService>.Create()
                : new OnlineSearchService(Library, searchProviders), Playback, settings,
                SettingsPageUiTests.Stub<IOnlineAccountService>.Create(), Library));
            typeof(AppServices).GetField("<Playlists>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Services, new UserPlaylistStore(PlaylistFile));
            typeof(App).GetProperty(nameof(App.Services))!.SetValue(null, Services);
            Services.Albums.SelectAlbumCommand.Execute(Library.Albums[0]);
            Services.Artists.SelectArtistCommand.Execute(Library.Artists[0]);
            foreach (var song in HomeSongs) Services.Home.SelectedAlbumTracks.Add(song);
            if (searchProviders is not null) return;
            typeof(SearchViewModel).GetProperty(nameof(SearchViewModel.HasSubmittedSearch))!.SetValue(Services.Search, true);
            foreach (var song in Songs) Services.Search.DisplayItems.Add(SearchDisplayItemViewModel.CreateTrack("netease",
                new SearchResultModel(song.Title, song.Artist, song.Album, "网易云", song.Duration, false,
                    Source: song.Path, ProviderKey: "netease", ProviderTrackId: song.Id.Split(':')[1])));
        }
        public void Dispose()
        {
            typeof(App).GetProperty(nameof(App.Services))!.SetValue(null, _previous);
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }
    }
    private sealed class MemorySettings(bool enableSearch = false) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new("zh-CN", enableSearch, true, "wasapi-shared", "auto", true, 220,
            [], [], [], [], [], [], new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()));
        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot) { Current = snapshot; SettingsChanged?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }
    }
    private sealed class LibraryStub(TrackModel[] songs) : ILibraryService
    {
        public bool FailAdd { get; set; }
        private readonly List<TrackModel> _tracks = [.. songs];
        private readonly List<TrackModel> _favorites = [.. songs];
        public IReadOnlyList<TrackModel> Tracks => _tracks;
        public IReadOnlyList<TrackModel> Favorites => _favorites;
        public IReadOnlyList<string> Folders => [];
        public IReadOnlyList<AlbumModel> Albums => [new("album", "测试专辑", "测试歌手", songs.Length, null)];
        public IReadOnlyList<ArtistModel> Artists { get; set; } = [new("测试歌手", "测", songs.Length)];
        public bool IsScanning => false; public string? Error => null;
        public event EventHandler? LibraryChanged;
        public Task ToggleFavoriteAsync(TrackModel track)
        {
            var index = _favorites.FindIndex(t => t.Path == track.Path);
            if (index >= 0) _favorites.RemoveAt(index); else _favorites.Add(track with { IsFavorite = true });
            LibraryChanged?.Invoke(this, EventArgs.Empty); return Task.CompletedTask;
        }
        public Task AddOnlineTrackAsync(TrackModel track) { if (FailAdd) throw new IOException("测试写入失败"); _tracks.Add(track); LibraryChanged?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }
        public Task AddFolderAsync(string path) => Task.CompletedTask; public Task RemoveFolderAsync(string path) => Task.CompletedTask;
        public string? RenamedTitle { get; private set; }
        public Task RenameAlbumAsync(AlbumModel album, string title) { RenamedTitle = title; return Task.CompletedTask; }
        public Task RescanAsync() => Task.CompletedTask; public Task PersistTrackOrderAsync(IReadOnlyList<TrackModel> tracks) => Task.CompletedTask;
        public Task PersistFavoriteOrderAsync(IReadOnlyList<TrackModel> tracks) => Task.CompletedTask;
        public Task RemoveTrackAsync(TrackModel track, bool deleteSourceFile) => Task.CompletedTask;
        public IReadOnlyList<TrackModel> GetAlbumTracks(string id) => _tracks;
        public IReadOnlyList<TrackModel> GetArtistTracks(string name) => _tracks;
    }
    private sealed class PlaybackStub : IPlaybackService
    {
        public int PlayCalls { get; private set; }
        public TrackModel? CurrentTrack { get; private set; }
        public IReadOnlyList<TrackModel> Queue { get; private set; } = [];
        public long QueueRevision { get; private set; }
        public PlaybackMode Mode => PlaybackMode.Loop; public PlaybackStatus Status => PlaybackStatus.Paused;
        public double Volume => .5; public double PositionSeconds => 0; public double DurationSeconds => 210;
        public bool IsLoading => false; public bool IsPlaying => false; public string? Error => null;
        public event EventHandler? StateChanged;
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { PlayCalls++; CurrentTrack = track; Queue = queue ?? [track]; QueueRevision++; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Stop() { CurrentTrack = null; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void TogglePlayPause() { } public void Next() { } public void Previous() { } public void CycleMode() { }
        public void SetVolume(double value) { } public void Seek(double value) { } public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { } public void RemoveFromQueue(TrackModel track) { } public void ClearQueue() { }
    }
    private sealed class HomeStub(HomeTrackModel[] songs) : IOnlineHomeService
    {
        public HomeSectionModel TopPlaylist => new("top", "测试榜单", "", songs);
        public IReadOnlyList<HomeSectionModel> Sections => []; public IReadOnlyList<AlbumModel> Albums => [];
        public DateTimeOffset GeneratedAt => DateTimeOffset.UtcNow; public bool RecommendationsUnavailable => false;
        public bool RecommendationsPendingGeneration => false; public string? SourceDescription => "test";
        public bool IsRefreshing => false; public string? Error => null;
        public event EventHandler? HomeChanged { add { } remove { } }
        public Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<HomeTrackModel>> LoadAlbumTracksAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<HomeTrackModel>>(songs);
    }
}
