using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Views.Library;
using PrismWave.Avalonia.Views.Library.Dialogs;
using PrismWave_WinUI.Models;
using SkiaSharp;
using Xunit;
using Button = Avalonia.Controls.Button;

namespace PrismWave.Avalonia.Tests;

public sealed partial class TrackContextRoutingTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlaylistArtworkLiftsTiltsAndReturnsInGalleryAndDetail(bool collage)
    {
        using var data = new ServicesFixture(4);
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var store = data.Services.Playlists;
        var list = await store.CreateAsync("悬停歌单", data.Songs[0]);
        if (collage)
        {
            foreach (var track in data.Songs.Skip(1)) await store.AddAsync(list.Id, track);
            await store.SetCoverAsync(list.Id, data.Songs);
        }
        var page = new PlaylistsPage();
        var window = WindowFor(page);
        try
        {
            async Task CheckHover(PlaylistArtwork art, bool inGallery)
            {
                await Until(window, () => art.IsEffectivelyVisible && art.Background is ImageBrush);
                Assert.Equal(list.Id, art.Playlist!.Id);
                var cover = Assert.Single(art.GetVisualAncestors().OfType<CoverTiltPresenter>());
                var plate = cover.FindControl<Border>("Plate")!;
                var transform = Assert.IsType<MatrixTransform>(plate.RenderTransform);
                var origin = cover.TranslatePoint(default, window)!.Value;
                var frames = new Queue<Action<TimeSpan>>();
                cover.AnimationFrameSchedulerOverride = frames.Enqueue;
                var time = TimeSpan.Zero;
                void Move(double x, double y)
                {
                    window.MouseMove(new Point(origin.X + x, origin.Y + y));
                    for (var i = 0; i < 60 && frames.Count > 0; i++)
                        frames.Dequeue()(time += TimeSpan.FromMilliseconds(16));
                    Assert.Empty(frames);
                    Render(window);
                }

                MotionPreferences.AnimationsEnabled = true;
                Move(cover.Bounds.Width / 2, cover.Bounds.Height / 2);
                Assert.Equal(Matrix.CreateScale(1.05, 1.05), transform.Matrix);
                if (inGallery && collage)
                {
                    // A missing cover gives a solid tile: the lifted edges should still be visible outside the card.
                    using var frame = window.CaptureRenderedFrame()!;
                    using var stream = new MemoryStream();
                    frame.Save(stream);
                    using var pixels = SKBitmap.Decode(stream.ToArray());
                    SKColor Pixel(int x, int y) => pixels.GetPixel((int)origin.X + x, (int)origin.Y + y);
                    Assert.Equal(Pixel(40, 6), Pixel(40, -2));
                    Assert.Equal(Pixel(6, 40), Pixel(-2, 40));
                }
                Move(12, 12);
                Assert.True(transform.Matrix.M13 < 0 && transform.Matrix.M23 < 0);
                Assert.True(plate.BoxShadow[0].OffsetX > 0);
                Move(-10, -10);
                Assert.Equal(Matrix.Identity, transform.Matrix);
                Assert.Equal(0, plate.BoxShadow.Count);
                MotionPreferences.AnimationsEnabled = false;
            }

            var card = page.GetVisualDescendants().OfType<Button>().Single(b => b.Tag is UserPlaylist);
            var artwork = card.GetVisualDescendants().OfType<PlaylistArtwork>().Single();
            await CheckHover(artwork, inGallery: true);
            Click(artwork);
            await CheckHover(page.FindControl<PlaylistArtwork>("DetailArtwork")!, inGallery: false);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task MyPlaylistMenuRenamesChangesCoverAndDeletes()
    {
        using var data = new ServicesFixture(5);
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var store = data.Services.Playlists;
        var created = await store.CreateAsync("旧歌单", data.Songs[0]);
        foreach (var track in data.Songs.Skip(1)) await store.AddAsync(created.Id, track);
        var page = new PlaylistsPage();
        var window = WindowFor(page);
        try
        {
            Button Card() => page.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Classes.Contains("playlistCard") && b.Tag is UserPlaylist);
            FAMenuFlyout OpenCardMenu()
            {
                var card = Card();
                RightClick(window, card);
                var flyout = Assert.IsType<FAMenuFlyout>(card.ContextFlyout);
                Assert.True(flyout.IsOpen);
                return flyout;
            }

            var flyout = OpenCardMenu();
            Assert.Equal(new[] { "重命名歌单", "更改歌单封面", "删除歌单" },
                flyout.Items.OfType<MenuFlyoutItem>().Select(item => item.Text));
            Click(flyout.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == "重命名歌单"));
            await Until(window, () => window.GetVisualDescendants().OfType<ContentDialog>().Any());
            var renameDialog = window.GetVisualDescendants().OfType<ContentDialog>().Single();
            var input = renameDialog.GetVisualDescendants().OfType<TextBox>().Single();
            Assert.Equal("旧歌单", input.Text);
            input.Text = "新歌单"; Render(window);
            Click(renameDialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "保存"));
            await Until(window, () => store.Playlists.Any(p => p.Name == "新歌单"));
            Assert.Equal("新歌单", Assert.Single(store.Playlists).Name);

            Click(Card());
            Assert.True(page.FindControl<Grid>("Detail")!.IsVisible);
            var more = page.FindControl<Button>("DetailMore")!;
            Click(more);
            var detailFlyout = Assert.IsType<FAMenuFlyout>(more.Flyout);
            Assert.Equal(new[] { "重命名歌单", "更改歌单封面", "删除歌单" },
                detailFlyout.Items.OfType<MenuFlyoutItem>().Select(item => item.Text));
            Click(detailFlyout.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == "更改歌单封面"));
            await Until(window, () => window.GetVisualDescendants().OfType<PlaylistCoverDialog>().Any());
            var coverView = window.GetVisualDescendants().OfType<PlaylistCoverDialog>().Single();
            var coverDialog = window.GetVisualDescendants().OfType<ContentDialog>().Single();
            Assert.True(coverView.FindControl<RadioButton>("DefaultOption")!.IsChecked);
            Assert.True(coverView.FindControl<RadioButton>("CollageOption")!.IsEnabled);
            coverView.FindControl<RadioButton>("CollageOption")!.IsChecked = true;
            Render(window);
            Assert.True(coverDialog.IsPrimaryButtonEnabled);
            var choices = coverView.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Tag is PlaylistCoverTrackChoice).ToArray();
            var firstChoice = choices.First();
            Assert.True(((PlaylistCoverTrackChoice)firstChoice.Tag!).IsSelected);
            Click(firstChoice);
            Assert.False(((PlaylistCoverTrackChoice)firstChoice.Tag!).IsSelected);
            Assert.False(coverDialog.IsPrimaryButtonEnabled);
            Click(firstChoice);
            Assert.True(((PlaylistCoverTrackChoice)firstChoice.Tag!).IsSelected);
            Assert.True(coverDialog.IsPrimaryButtonEnabled);
            Save(window, "Playlist-cover-collage-dialog.png");
            Click(coverDialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "保存"));
            await Until(window, () => store.Playlists.Single().Cover is not null);
            Assert.Equal(4, store.Playlists.Single().CollageTracks.Count);
            Assert.True(page.FindControl<PlaylistArtwork>("DetailArtwork")!.Playlist!.Cover is not null);

            Click(page.FindControl<Button>("BackButton")!);
            flyout = OpenCardMenu();
            Click(flyout.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == "删除歌单"));
            await Until(window, () => window.GetVisualDescendants().OfType<ContentDialog>().Any());
            var deleteDialog = window.GetVisualDescendants().OfType<ContentDialog>().Single();
            Assert.Contains(deleteDialog.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text?.Contains("歌单中的歌曲和音乐库文件不会被删除") == true);
            Click(deleteDialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "删除"));
            await Until(window, () => store.Playlists.Count == 0);
            Assert.Empty(store.Playlists);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task PlaylistWithoutFourSongsCannotUseACollageCover()
    {
        using var data = new ServicesFixture(3);
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var store = data.Services.Playlists;
        var created = await store.CreateAsync("三首歌", data.Songs[0]);
        await store.AddAsync(created.Id, data.Songs[1]);
        await store.AddAsync(created.Id, data.Songs[2]);
        var page = new PlaylistsPage();
        var window = WindowFor(page);
        try
        {
            var card = page.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Classes.Contains("playlistCard") && b.Tag is UserPlaylist);
            RightClick(window, card);
            var flyout = Assert.IsType<FAMenuFlyout>(card.ContextFlyout);
            Click(flyout.Items.OfType<MenuFlyoutItem>().Single(item => item.Text == "更改歌单封面"));
            await Until(window, () => window.GetVisualDescendants().OfType<PlaylistCoverDialog>().Any());
            var view = window.GetVisualDescendants().OfType<PlaylistCoverDialog>().Single();
            Assert.False(view.FindControl<RadioButton>("CollageOption")!.IsEnabled);
            Assert.True(view.FindControl<TextBlock>("LimitHint")!.IsVisible);
            window.GetVisualDescendants().OfType<ContentDialog>().Single().Hide();
            Render(window);
            Assert.Null(store.Playlists.Single().Cover);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task EnteringAndLeavingPlaylistDetailAnimatesThenSettles()
    {
        using var data = new ServicesFixture(2);
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        var store = data.Services.Playlists;
        var created = await store.CreateAsync("动画歌单", data.Songs[0]);
        await store.AddAsync(created.Id, data.Songs[1]);
        var page = new PlaylistsPage();
        var window = WindowFor(page);
        try
        {
            var card = page.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Classes.Contains("playlistCard") && b.Tag is UserPlaylist);
            var galleryReveal = page.FindControl<AnimatedReveal>("GalleryReveal")!;
            var detailReveal = page.FindControl<AnimatedReveal>("DetailReveal")!;
            var frames = new Queue<Action<TimeSpan>>();
            galleryReveal.AnimationFrameSchedulerOverride = callback => frames.Enqueue(callback);
            detailReveal.AnimationFrameSchedulerOverride = callback => frames.Enqueue(callback);
            double time = 0;
            void Pump()
            {
                time += 40;
                var due = frames.Count;
                for (var i = 0; i < due && frames.Count > 0; i++)
                    frames.Dequeue()(TimeSpan.FromMilliseconds(time));
            }
            void Finish()
            {
                for (var i = 0; i < 40 && (!detailReveal.TransitionTask.IsCompleted ||
                                            !galleryReveal.TransitionTask.IsCompleted); i++) Pump();
                Assert.True(detailReveal.TransitionTask.IsCompleted);
                Assert.True(galleryReveal.TransitionTask.IsCompleted);
                Render(window);
            }

            Click(card);
            Assert.True(detailReveal.IsExpanded);
            Assert.False(galleryReveal.IsExpanded);
            Assert.False(detailReveal.TransitionTask.IsCompleted);
            Assert.False(galleryReveal.TransitionTask.IsCompleted);
            Pump(); Pump(); Pump();
            Assert.InRange(detailReveal.Opacity, .001, .999);
            Assert.InRange(galleryReveal.Opacity, .001, .999);
            Finish();
            Assert.Equal(1, detailReveal.Opacity);
            Assert.False(page.FindControl<Grid>("Gallery")!.IsVisible);
            Assert.True(page.FindControl<Grid>("Detail")!.IsVisible);

            Click(page.FindControl<Button>("BackButton")!);
            Assert.True(galleryReveal.IsExpanded);
            Assert.False(detailReveal.IsExpanded);
            Assert.False(detailReveal.TransitionTask.IsCompleted);
            Pump(); Pump(); Pump();
            Assert.InRange(galleryReveal.Opacity, .001, .999);
            Assert.InRange(detailReveal.Opacity, .001, .999);
            Finish();
            Assert.Equal(1, galleryReveal.Opacity);
            Assert.True(page.FindControl<Grid>("Gallery")!.IsVisible);
            Assert.False(page.FindControl<Grid>("Detail")!.IsVisible);
        }
        finally { window.Close(); }
    }
}
