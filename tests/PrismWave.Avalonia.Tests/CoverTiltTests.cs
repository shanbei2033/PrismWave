using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class CoverTiltTests
{
    [Fact]
    public void CenterStaysFixedAndPressureShortensOnlyTheNearMouseSide()
    {
        var size = new Size(420, 420);
        var center = new Point(210, 210);
        Assert.Equal(Matrix.Identity, CoverTiltMotion.Project(CoverTiltMotion.PressureAt(center, size), size));
        foreach (var x in new[] { -210, 0, 210 })
        foreach (var y in new[] { -210, 0, 210 })
        {
            if (x == 0 && y == 0) continue;
            var offset = new Vector(x, y);
            var pressure = CoverTiltMotion.PressureAt(center + offset, size);
            Assert.Equal(offset.Length / (210 * Math.Sqrt(2)), pressure.Length, 10);
            var transform = CoverTiltMotion.Project(pressure, size);
            Assert.Equal(default, transform.Transform(new Point()));
            Assert.True(((Vector)transform.Transform((Point)offset)).Length < offset.Length);
            Assert.True(((Vector)transform.Transform((Point)(-offset))).Length > offset.Length);
            var pivotAxis = new Point(-y, x);
            Assert.InRange(((Vector)(transform.Transform(pivotAxis) - pivotAxis)).Length, 0, 0.001);
        }
    }

    [Theory]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(144)]
    public void FollowsReversesAndReboundsOnceAtDifferentFrameRates(int rate)
    {
        var motion = new CoverTiltMotion();
        var target = new Vector(0.6, 0.8);
        var step = 1d / rate;
        for (var i = 0; i < Math.Round(rate * 0.15); i++) motion.Advance(target, false, step);
        Assert.InRange(motion.Position.Length, 0.93, 0.97);
        var before = motion.Position;
        motion.Advance(-target, false, step);
        Assert.InRange((motion.Position - before).Length, 0, 0.21);
        for (var i = 0; i < rate && motion.Advance(-target, false, step); i++) { }
        Assert.Equal(-target, motion.Position);
        var peak = 0d;
        var frames = 0;
        while (motion.Advance(default, true, step))
        {
            peak = Math.Max(peak, motion.Position * target);
            Assert.True(++frames < rate * 0.34);
        }
        Assert.InRange(peak, 0.048, 0.054);
        Assert.Equal(default, motion.Position);
    }

    [AvaloniaFact]
    public void FixedMouseSurfaceTiltsRenderedPixelsAndResetsOnExitDisableAndDetach()
    {
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        var frames = new Queue<Action<TimeSpan>>();
        var cover = new CoverTiltPresenter { Width = 420, Height = 420, AnimationFrameSchedulerOverride = frames.Enqueue };
        var plate = cover.FindControl<Border>("Plate")!;
        var glare = cover.FindControl<Border>("Glare")!;
        Assert.IsType<Panel>(plate.Child).Background = Brushes.Crimson;
        var transform = Assert.IsType<MatrixTransform>(plate.RenderTransform);
        var window = new Window { Width = 520, Height = 520, Content = new Grid { Children = { cover } }, Background = Brushes.White };
        var time = TimeSpan.Zero;
        void Settle()
        {
            for (var i = 0; i < 60 && frames.Count > 0; i++)
            {
                Assert.Single(frames);
                frames.Dequeue()(time += TimeSpan.FromMilliseconds(16));
            }
            Assert.Empty(frames);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        window.Show();
        try
        {
            Settle();
            window.MouseMove(new Point(53, 53));
            Settle();
            Assert.True(transform.Matrix.M13 < 0 && transform.Matrix.M23 < 0);
            Assert.True(cover.IsPointerOver);
            Assert.InRange(glare.Opacity, 0.07, 0.08);
            Assert.True(plate.BoxShadow[0].OffsetX > 0 && plate.BoxShadow[0].OffsetY > 0);
            using var frame = window.CaptureRenderedFrame()!;
            if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
                frame.Save(Path.Combine(folder, "tilt-pixels.png"));
            }
            using var stream = new MemoryStream();
            frame.Save(stream);
            using var pixels = SKBitmap.Decode(stream.ToArray());
            // The pressed corner has receded and the opposite edge projects beyond the 420 DIP box.
            Assert.True(pixels.GetPixel(54, 100).Green > 150);
            Assert.True(pixels.GetPixel(472, 420).Green < 80);

            var taps = 0;
            cover.DoubleTapped += (_, _) => taps++;
            for (var i = 0; i < 2; i++)
            {
                window.MouseDown(new Point(53, 53), MouseButton.Left);
                window.MouseUp(new Point(53, 53), MouseButton.Left);
            }
            Assert.Equal(1, taps);
            window.MouseMove(new Point(10, 10));
            Assert.Single(frames);
            frames.Dequeue()(time += TimeSpan.FromMilliseconds(16));
            window.MouseMove(new Point(460, 460));
            Settle();
            Assert.True(transform.Matrix.M13 > 0 && transform.Matrix.M23 > 0);
            window.MouseMove(new Point(10, 10));
            Settle();
            Assert.Equal(Matrix.Identity, transform.Matrix);
            Assert.Equal(0, glare.Opacity);
            Assert.Equal(0, plate.BoxShadow.Count);
            window.MouseMove(new Point(100, 100));
            frames.Dequeue()(time += TimeSpan.FromMilliseconds(16));
            MotionPreferences.AnimationsEnabled = false;
            Assert.Equal(Matrix.Identity, transform.Matrix);
            Settle();
            window.MouseMove(new Point(220, 320));
            Assert.Empty(frames);
            MotionPreferences.AnimationsEnabled = true;
            window.MouseMove(new Point(130, 230));
            Assert.Single(frames);
            window.Content = null;
            Settle();
            Assert.Equal(Matrix.Identity, transform.Matrix);
        }
        finally { window.Close(); }
    }
}
