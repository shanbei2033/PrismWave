using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Views.Library;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Library;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class AlbumCardTests
{
    [AvaloniaTheory]
    [InlineData(980, 216)]
    [InlineData(980, 64)]
    [InlineData(1180, 216)]
    [InlineData(1180, 64)]
    [InlineData(1440, 216)]
    [InlineData(1440, 64)]
    [InlineData(1920, 216)]
    [InlineData(1920, 64)]
    public void LongMetadataStaysInsideCardsAtNormalWindowWidths(int width, int sidebarWidth)
    {
        var (page, _, _) = CreatePage();
        var window = CreateWindow(page, width - sidebarWidth);
        window.Show();
        try
        {
            Render(window);
            AssertCardTextBounds(page);
            if (width == 980 && sidebarWidth == 216 &&
                Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(evidence, "album-cards-normal.png"));
            }
            // Resize the retained page and switch the sidebar width.
            window.Width = width - (sidebarWidth == 216 ? 64 : 216);
            Render(window);
            AssertCardTextBounds(page);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CoverTitleMetadataAndEmptyCardSpaceEachOpenOnlyTheirAlbum()
    {
        var (page, vm, navigation) = CreatePage();
        var window = CreateWindow(page, 764);
        window.Show();
        try
        {
            Render(window);
            var cards = Cards(page).OrderBy(card => card.Bounds.Y).ThenBy(card => card.Bounds.X).ToArray();
            Assert.True(cards.Length >= 3);
            foreach (var card in cards.Take(3))
            {
                var title = Text(card, "albumTitle");
                var artist = Text(card, "albumArtist");
                var points = new[]
                {
                    new Point(84, 75),
                    title.TranslatePoint(new Point(10, title.Bounds.Height / 2), card)!.Value,
                    artist.TranslatePoint(new Point(5, artist.Bounds.Height / 2), card)!.Value,
                    new Point(84, 161),
                    new Point(3, 212),
                    new Point(164, 212)
                };
                foreach (var point in points)
                {
                    var before = navigation.Count;
                    Click(window, card.TranslatePoint(point, window)!.Value);
                    Assert.Equal(before + 1, navigation.Count);
                    Assert.Same(card.Tag, vm.SelectedAlbum);
                }
            }
            var first = cards[0];
            var second = cards[1];
            var firstRight = first.TranslatePoint(new Point(first.Bounds.Width, 100), window)!.Value;
            var secondLeft = second.TranslatePoint(new Point(0, 100), window)!.Value;
            var clicks = navigation.Count;
            Click(window, new Point((firstRight.X + secondLeft.X) / 2, firstRight.Y));
            Assert.Equal(clicks, navigation.Count);
            first.Focus();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            Assert.Equal(clicks + 1, navigation.Count);
            Assert.Same(first.Tag, vm.SelectedAlbum);
            Assert.IsType<FAMenuFlyout>(first.ContextFlyout);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CardsRemainCorrectAfterVirtualizedScrollAndFiltering()
    {
        var (page, vm, navigation) = CreatePage();
        var window = CreateWindow(page, 764);
        window.Show();
        try
        {
            Render(window);
            var scroll = page.GetVisualDescendants().OfType<ScrollViewer>()
                .Single(view => view.Content is ItemsRepeater);
            scroll.Offset = new Vector(0, 600);
            Render(window);
            AssertCardTextBounds(page);
            scroll.Offset = default;
            vm.SearchQuery = "Internet Yamero";
            Render(window);
            var card = Assert.Single(Cards(page));
            var title = Text(card, "albumTitle");
            Click(window, title.TranslatePoint(new Point(20, title.Bounds.Height / 2), window)!.Value);
            Assert.Equal(1, navigation.Count);
            Assert.Equal("album-2", vm.SelectedAlbum?.Id);
        }
        finally { window.Close(); }
    }

    private static void AssertCardTextBounds(AlbumsPage page)
    {
        var cards = Cards(page).ToArray();
        Assert.NotEmpty(cards);
        foreach (var card in cards)
        {
            var title = Text(card, "albumTitle");
            var artist = Text(card, "albumArtist");
            foreach (var text in new[] { title, artist })
            {
                var origin = text.TranslatePoint(default, card)!.Value;
                Assert.InRange(origin.X, 0, card.Bounds.Width);
                Assert.True(origin.X + text.Bounds.Width <= card.Bounds.Width + 0.5);
                Assert.InRange(origin.Y, 158, card.Bounds.Height);
                Assert.True(origin.Y + text.Bounds.Height <= card.Bounds.Height + 0.5);
                Assert.True(text.TextLayout.Width <= text.Bounds.Width + 0.5);
            }
            Assert.True(Assert.Single(artist.TextLayout.TextLines).HasCollapsed);
            var titleBottom = title.TranslatePoint(new Point(0, title.Bounds.Height), card)!.Value.Y;
            Assert.True(titleBottom < artist.TranslatePoint(default, card)!.Value.Y);
        }
    }

    private static IEnumerable<Button> Cards(AlbumsPage page) => page.GetVisualDescendants()
        .OfType<Button>().Where(card => card.Classes.Contains("albumCard") && card.Bounds.Width > 0
            && page.FindControl<ItemsRepeater>("AlbumsRepeater")!.GetElementIndex(card) >= 0);
    private static TextBlock Text(Button card, string className) => card.GetVisualDescendants()
        .OfType<TextBlock>().Single(text => text.Classes.Contains(className));
    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
    private static void Click(Window window, Point point)
    {
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
    private static Window CreateWindow(AlbumsPage page, double width)
    {
        var window = new Window { Width = width, Height = 620, Content = page,
            Background = new SolidColorBrush(Color.Parse("#1D1D22")), RequestedThemeVariant = ThemeVariant.Dark };
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
            { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        window.Styles.Add(new StyleInclude(root)
            { Source = new Uri(root, "Themes/MacControls.axaml") });
        return window;
    }
    private static (AlbumsPage Page, AlbumsViewModel ViewModel, NavigationCounter Navigation) CreatePage()
    {
        var albums = Enumerable.Range(0, 40).Select(index => new AlbumModel("album-" + index,
            index == 2 ? "Internet Yamero - Single" : "Bohemian Rhapsody 精选专辑与完整收藏版本 " + index,
            "超てんちゃん, NEEDY GIRL OVERDOSE, KOTOKO, Aiobahn, 陈奕迅 & Grover Washington, Jr.",
            index % 9 + 1, null)).ToArray();
        var vm = new AlbumsViewModel(new LibraryStub(albums), new PlaybackStub());
        var navigation = new NavigationCounter();
        return (new AlbumsPage(vm, () => navigation.Count++), vm, navigation);
    }
    private sealed class NavigationCounter { public int Count { get; set; } }
    private sealed class LibraryStub(IReadOnlyList<AlbumModel> albums) : ILibraryService
    {
        public IReadOnlyList<AlbumModel> Albums => albums;
        public IReadOnlyList<TrackModel> Tracks => [];
        public IReadOnlyList<string> Folders => [];
        public IReadOnlyList<ArtistModel> Artists => [];
        public IReadOnlyList<TrackModel> Favorites => [];
        public bool IsScanning => false;
        public string? Error => null;
        public event EventHandler? LibraryChanged { add { } remove { } }
        public Task AddFolderAsync(string folder) => Task.CompletedTask;
        public Task RemoveFolderAsync(string folder) => Task.CompletedTask;
        public Task RescanAsync() => Task.CompletedTask;
        public Task ToggleFavoriteAsync(TrackModel track) => Task.CompletedTask;
        public Task PersistTrackOrderAsync(IReadOnlyList<TrackModel> tracks) => Task.CompletedTask;
        public Task PersistFavoriteOrderAsync(IReadOnlyList<TrackModel> tracks) => Task.CompletedTask;
        public Task RemoveTrackAsync(TrackModel track, bool deleteSourceFile) => Task.CompletedTask;
        public IReadOnlyList<TrackModel> GetAlbumTracks(string id) => [];
        public IReadOnlyList<TrackModel> GetArtistTracks(string name) => [];
    }
    private sealed class PlaybackStub : IPlaybackService
    {
        public TrackModel? CurrentTrack => null;
        public IReadOnlyList<TrackModel> Queue => [];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Idle;
        public double Volume => 1;
        public double PositionSeconds => 0;
        public double DurationSeconds => 0;
        public bool IsLoading => false;
        public bool IsPlaying => false;
        public string? Error => null;
        public event EventHandler? StateChanged { add { } remove { } }
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { }
        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void SetVolume(double volume) { }
        public void Seek(double seconds) { }
        public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }
    }
}