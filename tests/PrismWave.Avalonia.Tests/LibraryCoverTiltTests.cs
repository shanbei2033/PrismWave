using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Views.Shell;
using PrismWave_WinUI.Models;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed partial class TrackContextRoutingTests
{
    [AvaloniaTheory]
    [InlineData("Albums")]
    [InlineData("Artists")]
    public void LibraryCoverLiftsAtCenterTiltsAndSettlesWithoutClipping(string route)
    {
        using var data = new ServicesFixture();
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        data.Services.Albums.FilteredAlbums.Add(new AlbumModel("second", "第二张专辑", "歌手", 2, null));
        data.Services.Artists.FilteredArtists.Add(new ArtistModel("歌手", "歌", 2));
        data.Services.Shell.Navigate(route);
        var shell = new ShellPage();
        var window = WindowFor(shell);
        try
        {
            var covers = shell.GetVisualDescendants().OfType<CoverTiltPresenter>()
                .OrderBy(c => c.TranslatePoint(default, window)!.Value.X).ToArray();
            var cover = covers[0];
            var plate = cover.FindControl<Border>("Plate")!;
            var glare = cover.FindControl<Border>("Glare")!;
            var transform = Assert.IsType<MatrixTransform>(plate.RenderTransform);
            var origin = cover.TranslatePoint(default, window)!.Value;
            var center = new Point(cover.Bounds.Width / 2, cover.Bounds.Height / 2);
            var frames = new Queue<Action<TimeSpan>>();
            cover.AnimationFrameSchedulerOverride = frames.Enqueue;
            var time = TimeSpan.Zero;
            void Settle()
            {
                for (var i = 0; i < 60 && frames.Count > 0; i++)
                {
                    Assert.Single(frames);
                    frames.Dequeue()(time += TimeSpan.FromMilliseconds(16));
                }
                Assert.Empty(frames);
                Render(window);
            }

            MotionPreferences.AnimationsEnabled = true;
            window.MouseMove(cover.TranslatePoint(center, window)!.Value);
            Settle();
            Assert.Equal(Matrix.CreateScale(1.05, 1.05), transform.Matrix);
            Assert.True(plate.BoxShadow[0].OffsetY > 0);
            Assert.Equal(origin, cover.TranslatePoint(default, window)!.Value);
            Assert.Equal(plate.CornerRadius, glare.CornerRadius);

            // Probe the two exposed edges of the first card, past both the button and the grid.
            using var frame = window.CaptureRenderedFrame()!;
            using var stream = new MemoryStream();
            frame.Save(stream);
            using var pixels = SKBitmap.Decode(stream.ToArray());
            SKColor Pixel(double x, double y) => pixels.GetPixel((int)(origin.X + x), (int)(origin.Y + y));
            Assert.Equal(Pixel(center.X, 6), Pixel(center.X, -2));
            Assert.Equal(Pixel(6, center.Y), Pixel(-2, center.Y));
            Assert.NotEqual(Pixel(center.X, 6), Pixel(center.X, -10));
            if (route == "Artists") Assert.Equal(Pixel(-12, 1), Pixel(1, 1));

            window.MouseMove(cover.TranslatePoint(new Point(25, 25), window)!.Value);
            Settle();
            Assert.True(transform.Matrix.M13 < 0 && transform.Matrix.M23 < 0);
            Assert.True(plate.BoxShadow[0].OffsetX > 0 && glare.Opacity > 0);
            var delta = cover.TranslatePoint(center, window)!.Value - plate.TranslatePoint(center, window)!.Value;
            Assert.InRange(((Vector)delta).Length, 0, 0.001);
            Save(window, $"{route}-hover.png");

            window.MouseMove(covers[1].TranslatePoint(center, window)!.Value);
            Assert.Single(frames);
            frames.Dequeue()(time += TimeSpan.FromMilliseconds(16));
            Assert.True(transform.Matrix.M11 > 1);
            for (var i = 0; i < 10; i++) frames.Dequeue()(time += TimeSpan.FromMilliseconds(16));
            Assert.InRange(transform.Matrix.M11, 0.996, 0.999);
            Settle();
            Assert.Equal(Matrix.Identity, transform.Matrix);
            Assert.Equal(0, glare.Opacity);
            Assert.Equal(0, plate.BoxShadow.Count);
            MotionPreferences.AnimationsEnabled = false;
            window.MouseMove(cover.TranslatePoint(center, window)!.Value);
            Assert.Empty(frames);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ReusedLibraryCoverDiscardsThePreviousItemsPendingFrame()
    {
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        var frames = new Queue<Action<TimeSpan>>();
        var cover = new CoverTiltPresenter
        {
            Width = 168, Height = 158, LiftOnHover = true, AnimationFrameSchedulerOverride = frames.Enqueue
        };
        var card = new Button { Classes = { "coverCard" }, Content = cover, DataContext = new AlbumModel("a", "A", "", 1, null) };
        var window = WindowFor(card);
        try
        {
            var plate = cover.FindControl<Border>("Plate")!;
            var transform = Assert.IsType<MatrixTransform>(plate.RenderTransform);
            window.MouseMove(cover.TranslatePoint(new Point(10, 10), window)!.Value);
            frames.Dequeue()(TimeSpan.Zero);
            Assert.True(transform.Matrix.M13 < 0);
            var stale = frames.Dequeue();
            card.DataContext = new AlbumModel("b", "B", "", 1, null);
            Assert.Equal(Matrix.Identity, transform.Matrix);
            Assert.Equal(0, plate.BoxShadow.Count);

            window.MouseMove(cover.TranslatePoint(new Point(140, 140), window)!.Value);
            stale(TimeSpan.FromMilliseconds(16));
            Assert.Equal(Matrix.Identity, transform.Matrix);
            Assert.Single(frames);
            frames.Dequeue()(TimeSpan.FromMilliseconds(16));
            Assert.True(transform.Matrix.M13 > 0);
            MotionPreferences.AnimationsEnabled = false;
            Assert.Equal(Matrix.Identity, transform.Matrix);
        }
        finally { window.Close(); }
    }
}
