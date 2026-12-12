using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Views.Home;
using PrismWave.Avalonia.Views.Library;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Home;
using PrismWave_WinUI.ViewModels.Library;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class SongInteractionTests
{
    [AvaloniaFact]
    public async Task RightClickOnTitleOrWhitespaceOpensOnceAndActsOnCorrectSong()
    {
        using var data = new MenuData();
        var songs = Songs();
        var list = new ListBox { ItemsSource = songs, ItemTemplate = new FuncDataTemplate<TrackModel>((t, _) =>
            new Grid { Height = 64, Background = Brushes.Transparent, Children = { new TextBlock { Text = t!.Title, Margin = new Thickness(12), VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center } } }) };
        var played = new List<object>();
        var builds = 0;
        var input = TrackListInteraction.Attach(list, played.Add, (row, song) => {
            builds++;
            return TrackContextMenu.Build(row, (TrackModel)song, data.Actions((TrackModel)song));
        });
        var window = CreateWindow(list);
        try
        {
            foreach (var (index, x, action) in new[] { (0, .12, "FavoriteTrack"), (1, .85, "AddToLibrary"), (0, .12, "TrackProperties") })
            {
                var row = (ListBoxItem)list.ContainerFromIndex(index)!;
                RightClick(window, row, x);
                Assert.Equal(data.Calls.Count + 1, builds);
                Assert.Empty(played);
                var menu = Assert.IsType<ContextMenu>(input.OpenMenu);
                Assert.True(menu.IsOpen);
                var item = Item(menu, action);
                Assert.Equal(songs[index].Id, Assert.IsType<TrackModel>(item.Tag).Id);
                Click(item);
                await Until(window, () => data.Calls.Count == builds);
                Assert.Equal((action, songs[index].Id), data.Calls.Last());
            }
            var second = (ListBoxItem)list.ContainerFromIndex(1)!;
            RightClick(window, second, .6);
            var open = Assert.IsType<ContextMenu>(input.OpenMenu);
            var popup = TopLevel.GetTopLevel(Item(open, "PlayTrack"))!;
            popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            popup.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Render(window);
            Assert.False(open.IsOpen);
            Assert.Empty(played);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task PlaylistSubmenuOpensByHoverAndPersistsThenDisablesDuplicate()
    {
        using var data = new MenuData();
        var playlist = await data.Store.CreateAsync("夜间收藏");
        var track = Songs()[1];
        var list = new ListBox { ItemsSource = new[] { track } };
        var input = TrackListInteraction.Attach(list, _ => throw new Exception("Right click must not play"),
            (row, _) => TrackContextMenu.Build(row, track, data.Actions(track)));
        var window = CreateWindow(list);
        try
        {
            RightClick(window, (Control)list.ContainerFromIndex(0)!, .4);
            var menu = input.OpenMenu!;
            var parent = Item(menu, "AddToPlaylist");
            var popup = TopLevel.GetTopLevel(parent)!;
            popup.MouseMove(Position(parent, popup));
            await Until(window, () => parent.IsSubMenuOpen);
            var choice = parent.Items.OfType<MenuItem>().Single(x => x.Name == "Playlist_" + playlist.Id);
            Assert.True(choice.IsEffectivelyVisible);
            Save(window, "song-playlist-submenu.png");
            Click(choice);
            await Until(window, () => data.Store.Playlists[0].Tracks.Count == 1);
            var restored = new UserPlaylistStore(data.Path);
            Assert.Equal(track.Id, Assert.Single(restored.Playlists[0].Tracks).Id);
            RightClick(window, (Control)list.ContainerFromIndex(0)!, .4);
            parent = Item(input.OpenMenu!, "AddToPlaylist");
            choice = parent.Items.OfType<MenuItem>().Single(x => x.Name == "Playlist_" + playlist.Id);
            Assert.False(choice.IsEnabled);
            input.OpenMenu!.Close();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task NewPlaylistCreatesWithSongAndCancelLeavesStoreUnchanged()
    {
        using var data = new MenuData();
        var track = Songs()[0];
        var host = new Button { Content = "Song" };
        var window = CreateWindow(host);
        try
        {
            foreach (var name in new string?[] { "新歌单", null })
            {
                var actions = data.Actions(track) with { NewPlaylistName = () => Task.FromResult(name) };
                var menu = TrackContextMenu.Build(host, track, actions);
                menu.Open(host); Render(window);
                var parent = Item(menu, "AddToPlaylist");
                parent.IsSubMenuOpen = true; Render(window);
                Click(parent.Items.OfType<MenuItem>().Single(x => x.Name == "CreatePlaylist"));
                await Task.Delay(70); Render(window);
            }
            Assert.Equal(track.Id, Assert.Single(Assert.Single(new UserPlaylistStore(data.Path).Playlists).Tracks).Id);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task OnlineAlbumEveryRowPlaysSelectedMemberOfWholeAlbumQueue()
    {
        var playback = new PlaybackStub();
        var model = new HomeViewModel(new HomeStub(), playback);
        foreach (var song in Songs()) model.SelectedAlbumTracks.Add(new HomeTrackModel(song.Title, song.Artist, song.Album, song.Duration, "netease", null, ProviderTrackId: song.Id));
        var page = new AlbumDetailPage(model);
        var window = CreateWindow(page);
        try
        {
            var list = page.FindControl<ListBox>("TracksList")!;
            for (var index = 0; index < model.SelectedAlbumTracks.Count; index++)
            {
                var row = (ListBoxItem)list.ContainerFromIndex(index)!;
                Click(row, .6);
                Assert.Equal(index * 2 + 1, playback.PlayCalls);
                Assert.Equal(3, playback.Queue.Count);
                Assert.Same(playback.Queue[index], playback.CurrentTrack);
                Assert.Equal(model.SelectedAlbumTracks[index].Title, playback.CurrentTrack!.Title);
                Click(row, .6);
                Assert.Equal(index * 2 + 2, playback.PlayCalls);
            }
            Save(window, "online-album-clicks.png");
            await Task.CompletedTask;
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void LocalAlbumSingleClickPlaysAndFavoriteButtonDoesNotStartPlayback()
    {
        var library = new LibraryStub(Songs());
        var playback = new PlaybackStub();
        var model = new AlbumsViewModel(library, playback);
        model.SelectAlbumCommand.Execute(library.Albums[0]);
        var page = new LocalAlbumDetailPage(model);
        var window = CreateWindow(page);
        try
        {
            var list = page.FindControl<ListBox>("AlbumTracksList")!;
            var row = (ListBoxItem)list.ContainerFromIndex(1)!;
            Click(row, .4);
            Assert.Equal(1, playback.PlayCalls);
            Assert.Same(playback.Queue[1], playback.CurrentTrack);
            Click(row.GetVisualDescendants().OfType<Button>().Single());
            Assert.Equal(1, library.FavoriteCalls);
            Assert.Equal(1, playback.PlayCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(1280, 216)] [InlineData(1280, 64)]
    [InlineData(1440, 216)] [InlineData(1440, 64)]
    [InlineData(1600, 216)] [InlineData(1600, 64)]
    [InlineData(1920, 216)] [InlineData(1920, 64)]
    public void CurrentLibraryRowSurfaceFollowsPlaybackWithoutColoringTitle(int width, int sidebarWidth)
    {
        var songs = Songs();
        var library = new LibraryStub(songs);
        var playback = new PlaybackStub();
        playback.Play(songs[0]);
        var model = new AlbumsViewModel(library, playback);
        model.SelectAlbumCommand.Execute(library.Albums[0]);
        var page = new LocalAlbumDetailPage(model);
        var window = CreateWindow(page);
        window.Width = width - sidebarWidth;
        Render(window);
        try
        {
            var list = page.FindControl<ListBox>("AlbumTracksList")!;
            var primary = Assert.IsAssignableFrom<IBrush>(page.FindResource("PrismTextPrimaryBrush"));
            void AssertPlayingRow(int selected)
            {
                Render(window);
                Assert.Equal(selected, list.SelectedIndex);
                for (var index = 0; index < songs.Length; index++)
                {
                    var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index));
                    Assert.Equal(index == selected, row.IsSelected);
                    var title = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == songs[index].Title);
                    Assert.Same(primary, title.Foreground);
                    if (index == selected)
                    {
                        // The existing theme paints the full selected row, not the song title.
                        Assert.Contains(row.GetVisualDescendants().OfType<global::Avalonia.Controls.Presenters.ContentPresenter>(),
                            presenter => presenter.Background is ISolidColorBrush brush && brush.Color.A > 0);
                    }
                }
                Assert.Equal(selected >= 0 ? songs[selected].Path : null,
                    list.SelectedItem is IndexedTrack current ? current.Track.Path : null);
            }
            AssertPlayingRow(0);
            playback.Play(songs[1]);
            AssertPlayingRow(1);
            Save(window, $"row-highlight-{width}-{sidebarWidth}.png");
            // Home/album occurrence IDs can differ from the library identity.
            playback.Play(songs[1] with { Id = "section-daily-1" });
            AssertPlayingRow(1);
            var calls = playback.PlayCalls;
            // A rebuilt item source must reselect the new wrapper without playing it.
            model.SelectedTracks.RemoveAt(1);
            model.SelectedTracks.Insert(1, songs[1] with { Album = "updated metadata" });
            AssertPlayingRow(1);
            Assert.Equal(calls, playback.PlayCalls);
            playback.Play(songs[1] with { Id = "other-provider:1", Path = "online://other-provider/1" });
            AssertPlayingRow(-1);
            playback.Stop();
            AssertPlayingRow(-1);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void PropertiesAndOnlineConversionContainActualMetadata()
    {
        var track = Songs()[0] with { BitrateKbps = 960, SampleRateHz = 96000, Channels = 2, Codec = "FLAC", FileSizeBytes = 32 * 1024 * 1024 };
        var content = new TrackPropertiesPage(new TrackPropertiesViewModel(track), () => { });
        var window = CreateWindow(content);
        try
        {
            var values = content.GetVisualDescendants().OfType<SelectableTextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains(track.Title, values); Assert.Contains(track.Path, values);
            Assert.Contains("960 kbps", values); Assert.Contains("96 kHz", values); Assert.Contains("FLAC", values);
            var online = TrackContextMenu.ToTrack(new HomeTrackModel("测试", "歌手", "专辑", "03:30", "netease", null, ProviderTrackId: "123"))!;
            Assert.Equal(210, online.DurationSeconds); Assert.Equal("online://netease/123", online.Path);
        }
        finally { window.Close(); }
    }

    private static TrackModel[] Songs() => Enumerable.Range(0, 3).Select(i => new TrackModel("song" + i, "online://netease/" + i, "测试歌曲 " + i, "测试歌手", "测试专辑", "03:30", null, IsRemote: true, Provider: "netease", OnlineProviderTrackId: i.ToString())).ToArray();
    private static MenuItem Item(ContextMenu menu, string name) => menu.Items.OfType<MenuItem>().Single(x => x.Name == name);
    private static Window CreateWindow(Control content)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush")) Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root) { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Content = content, Width = 1000, Height = 700, RequestedThemeVariant = ThemeVariant.Dark, Background = Brushes.Black };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show(); Render(window); return window;
    }
    private static Point Position(Control control, TopLevel root, double x = .5) => control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * .5), root)!.Value;
    private static void Click(Control control, double x = .5)
    {
        var root = TopLevel.GetTopLevel(control)!; var point = Position(control, root, x);
        root.MouseMove(point); root.MouseDown(point, MouseButton.Left); root.MouseUp(point, MouseButton.Left); Render(root);
    }
    private static void RightClick(Window window, Control row, double x)
    {
        var p = Position(row, window, x); window.MouseMove(p); window.MouseDown(p, MouseButton.Right); window.MouseUp(p, MouseButton.Right); Render(window);
    }
    private static void Render(TopLevel window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static async Task Until(Window window, Func<bool> condition)
    { for (var i = 0; i < 80 && !condition(); i++) { await Task.Delay(20); Render(window); } Assert.True(condition()); }
    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output); using var frame = window.CaptureRenderedFrame(); frame?.Save(System.IO.Path.Combine(output, name));
    }
    private sealed class MenuData : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PrismWave-menu-test-" + Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(_directory, "playlists.json");
        public UserPlaylistStore Store { get; }
        public List<(string Action, string Id)> Calls { get; } = [];
        public MenuData() { Directory.CreateDirectory(_directory); Store = new UserPlaylistStore(Path); }
        public TrackMenuActions Actions(TrackModel t)
        {
            void Call(string action) => Calls.Add((action, t.Id));
            return new(() => Call("PlayTrack"), () => Call("AddToQueue"), () => Call("PlayNext"),
                () => { Call("FavoriteTrack"); return Task.CompletedTask; }, () => { Call("AddToLibrary"); return Task.CompletedTask; },
                () => Call("ViewAlbum"), () => Call("ViewArtist"), () => Call("OpenLocation"),
                () => { Call("RemoveLibrary"); return Task.CompletedTask; }, () => { Call("TrackProperties"); return Task.CompletedTask; },
                Store, () => Task.FromResult<string?>(null), false, false, false);
        }
        public void Dispose() { foreach (var file in Directory.EnumerateFiles(_directory)) File.Delete(file); Directory.Delete(_directory); }
    }
    private sealed class HomeStub : IOnlineHomeService
    {
        public HomeSectionModel TopPlaylist => new("test", "测试", "", []);
        public IReadOnlyList<HomeSectionModel> Sections => []; public IReadOnlyList<AlbumModel> Albums => [];
        public DateTimeOffset GeneratedAt => DateTimeOffset.UtcNow; public bool RecommendationsUnavailable => false;
        public bool RecommendationsPendingGeneration => false; public string? SourceDescription => "test"; public bool IsRefreshing => false; public string? Error => null;
        public event EventHandler? HomeChanged { add { } remove { } }
        public Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<HomeTrackModel>> LoadAlbumTracksAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<HomeTrackModel>>([]);
    }
    private sealed class PlaybackStub : IPlaybackService
    {
        public int PlayCalls { get; set; } public TrackModel? CurrentTrack { get; private set; } public IReadOnlyList<TrackModel> Queue { get; private set; } = [];
        public PlaybackMode Mode => PlaybackMode.Loop; public PlaybackStatus Status => PlaybackStatus.Paused;
        public double Volume => .5; public double PositionSeconds => 0; public double DurationSeconds => 210;
        public bool IsLoading => false; public bool IsPlaying => false; public string? Error => null;
        public event EventHandler? StateChanged;
        public void Play(TrackModel t, IReadOnlyList<TrackModel>? q = null) { PlayCalls++; CurrentTrack = t; Queue = q ?? [t]; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Stop() { CurrentTrack = null; StateChanged?.Invoke(this, EventArgs.Empty); } public void TogglePlayPause() { } public void Next() { } public void Previous() { }
        public void CycleMode() { } public void SetVolume(double value) { } public void Seek(double value) { }
        public void PlayFromQueue(TrackModel track) { } public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { } public void ClearQueue() { }
    }
    private sealed class LibraryStub(TrackModel[] tracks) : ILibraryService
    {
        public int FavoriteCalls { get; private set; }
        public IReadOnlyList<TrackModel> Tracks => tracks; public IReadOnlyList<string> Folders => [];
        public IReadOnlyList<AlbumModel> Albums => [new("album", "测试专辑", "测试歌手", tracks.Length, null)];
        public IReadOnlyList<ArtistModel> Artists => []; public IReadOnlyList<TrackModel> Favorites => [];
        public bool IsScanning => false; public string? Error => null; public event EventHandler? LibraryChanged { add { } remove { } }
        public Task AddFolderAsync(string path) => Task.CompletedTask; public Task RemoveFolderAsync(string path) => Task.CompletedTask;
        public Task RescanAsync() => Task.CompletedTask; public Task ToggleFavoriteAsync(TrackModel t) { FavoriteCalls++; return Task.CompletedTask; }
        public Task PersistTrackOrderAsync(IReadOnlyList<TrackModel> t) => Task.CompletedTask;
        public Task PersistFavoriteOrderAsync(IReadOnlyList<TrackModel> t) => Task.CompletedTask;
        public Task RemoveTrackAsync(TrackModel t, bool deleteSourceFile) => Task.CompletedTask;
        public IReadOnlyList<TrackModel> GetAlbumTracks(string id) => tracks; public IReadOnlyList<TrackModel> GetArtistTracks(string name) => tracks;
    }
}
