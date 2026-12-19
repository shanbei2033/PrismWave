using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class CoverThicknessRenderingTests
{
    private static readonly SKColor Background = SKColors.White;
    private static readonly SKColor ArtworkColor = new(20, 235, 95);

    [AvaloniaFact]
    public async Task RealSkiaFramesShowAContinuousRoundedSideWithoutProjectionInEitherDirection()
    {
        var key = "cover-thickness-" + Guid.NewGuid().ToString("N");
        using var bitmap = CreateArtwork();
        CoverBitmapCache.Put(key, 420, bitmap);

        var thumbnail = new StableCoverImage
        {
            SourcePath = key,
            DecodeMaxEdge = 420,
            CornerRadius = 18
        };
        var artwork = new StableCoverImage
        {
            SourcePath = key,
            DecodeMaxEdge = 420,
            CornerRadius = 18
        };
        var small = new Border
        {
            Width = 300,
            Height = 300,
            CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(330, 250, 0, 0),
            Child = thumbnail
        };
        var large = new Border
        {
            Width = 300,
            Height = 300,
            CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(330, 250, 0, 0),
            Child = artwork
        };
        var layer = new SharedCoverLayer
        {
            Width = 560,
            Height = 560,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative)
        };
        var root = new Grid
        {
            Width = 960,
            Height = 800,
            Background = new SolidColorBrush(Color.FromRgb(Background.Red, Background.Green, Background.Blue))
        };
        root.Children.Add(small);
        root.Children.Add(large);
        root.Children.Add(layer);
        var window = new Window
        {
            Width = 960,
            Height = 800,
            Background = new SolidColorBrush(Color.FromRgb(Background.Red, Background.Green, Background.Blue)),
            Content = root
        };
        window.Show();

        try
        {
            for (var attempt = 0; attempt < 100 && (thumbnail.Artwork is null || artwork.Artwork is null); attempt++)
            {
                await Task.Delay(10);
                Render(window);
            }

            Assert.NotNull(thumbnail.Artwork);
            Assert.NotNull(artwork.Artwork);
            using var baseline = Capture(window, "cover-thickness-baseline.png");
            var openSideDirections = new Dictionary<int, int>();
            var closeSideDirections = new Dictionary<int, int>();

            foreach (var expanding in new[] { true, false })
            foreach (var degrees in new[] { 45, 75, 90, 135 })
            {
                layer.Begin(small, thumbnail, large, artwork, 1);
                var participant = (IRevealParticipant)layer;
                var duration = participant.DurationMilliseconds(expanding, distance: 1) / 1000;
                var targetAngle = degrees * Math.PI / 180;
                if (!expanding) targetAngle = Math.Tau - targetAngle;

                participant.Advance(0, 0, 1, duration);
                Render(window);
                using (var front = CapturePose(
                           window, $"cover-thickness-front-{(expanding ? "open" : "close")}.png", layer,
                           "controlled-color geometry fixture"))
                    AssertNoProjectionOutsideSide(front, new bool[front.Width * front.Height]);

                // Use the real displayed pose as the search result; this deliberately
                // avoids reproducing the production easing or projection equations.
                var t = FindProgressForAngle(layer, participant, targetAngle, expanding, duration);
                participant.Advance(t, 0, 1, duration);
                Render(window);

                var pose = Assert.IsType<SharedCoverLayer.Pose>(layer.Current);
                Assert.InRange(Math.Abs(pose.Angle - targetAngle), 0, .01);
                using var frame = CapturePose(
                    window, $"cover-thickness-{(expanding ? "open" : "close")}-{degrees}.png", layer,
                    "controlled-color geometry fixture");
                var metrics = InspectSideFrame(frame, pose, degrees);

                if (degrees != 90)
                {
                    Assert.NotEqual(0, metrics.SideDirection);
                    (expanding ? openSideDirections : closeSideDirections)[degrees] = metrics.SideDirection;
                }

                participant.Advance(.5, 0, 1, duration);
                Render(window);
                using (var back = CapturePose(
                           window, $"cover-thickness-back-{(expanding ? "open" : "close")}.png", layer,
                           "controlled-color geometry fixture"))
                    AssertNoProjectionOutsideSide(back, new bool[back.Width * back.Height]);

                participant.Finish();
                Render(window);
                Assert.False(layer.Active);
                Assert.Equal(1, small.Opacity);
                Assert.Equal(1, large.Opacity);
                using var finished = Capture(window, $"cover-thickness-finished-{(expanding ? "open" : "close")}-{degrees}.png");
                AssertSamePixels(baseline, finished);
            }

            foreach (var degrees in new[] { 45, 75, 135 })
                Assert.Equal(-openSideDirections[degrees], closeSideDirections[degrees]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TransparentEdgeOnArtworkHasNoFormerContactShadowOutsideTheProjectedSide()
    {
        using var bitmap = CreateTransparentArtwork();
        using var surface = await CreateFlightSurfaceAsync(bitmap);
        using var baseline = Capture(surface.Window, "cover-thickness-transparent-baseline.png");

        surface.Layer.Begin(surface.Small, surface.Thumbnail, surface.Large, surface.Artwork, 1);
        var participant = (IRevealParticipant)surface.Layer;
        var duration = participant.DurationMilliseconds(expanding: true, distance: 1) / 1000;
        participant.Advance(0, 0, 1, duration);
        var t = FindProgressForAngle(surface.Layer, participant, Math.PI / 2, expanding: true, duration);
        participant.Advance(t, 0, 1, duration);
        Render(surface.Window);

        var pose = Assert.IsType<SharedCoverLayer.Pose>(surface.Layer.Current);
        Assert.InRange(Math.Abs(pose.Angle - Math.PI / 2), 0, .01);
        using var edgeOn = CapturePose(
            surface.Window, "cover-thickness-transparent-edge-on.png", surface.Layer,
            "transparent controlled-color geometry fixture");
        var (sideCore, bounds, sidePixels) = FindSideCore(edgeOn);
        Assert.True(sidePixels > pose.Side * 2,
            $"The transparent edge-on cover should still render its physical side; found {sidePixels} side pixels.");

        // At edge-on, transparent artwork contributes no visible face. The only
        // changed pixels should belong to the rasterized wall and its antialiased
        // boundary; this also covers the two former local shadow rectangles.
        AssertUnchangedOutsideDilatedMask(baseline, edgeOn, sideCore, allowance: 3);
        Assert.True(bounds.MaxY - bounds.MinY + 1 >= pose.Side * .7);

        participant.Finish();
        Render(surface.Window);
        using var finished = Capture(surface.Window, "cover-thickness-transparent-finished.png");
        AssertSamePixels(baseline, finished);
    }

    [AvaloniaFact]
    public async Task SideWallContinuesArtworkColorAndReceivesDirectionalLight()
    {
        using var bitmap = CreateArtwork();
        using var surface = await CreateFlightSurfaceAsync(bitmap);
        using var frame = CaptureAtAngle(surface, 90, "cover-thickness-color-lit-edge.png");

        var middleY = Math.Clamp((int)Math.Round(surface.Layer.Current!.Value.Center.Y), 0, frame.Height - 1);
        var sidePixels = Enumerable.Range(0, frame.Width)
            .Select(x => frame.GetPixel(x, middleY))
            .Where(IsSideCore)
            .ToArray();

        Assert.True(sidePixels.Length >= 6,
            $"The edge-on wall should expose its color across the card depth; found {sidePixels.Length} pixels.");
        var meanRed = sidePixels.Average(pixel => pixel.Red);
        var meanGreen = sidePixels.Average(pixel => pixel.Green);
        var meanBlue = sidePixels.Average(pixel => pixel.Blue);
        Assert.True(meanGreen > meanRed * 1.4 && meanGreen > meanBlue * 1.15,
            $"The side should extend the cover's green edge color, got RGB({meanRed:0},{meanGreen:0},{meanBlue:0}).");

        var luminance = sidePixels.Select(pixel =>
            .2126 * pixel.Red + .7152 * pixel.Green + .0722 * pixel.Blue);
        Assert.True(luminance.Max() - luminance.Min() >= 24,
            "The colored side should show a clear lit rim and a darker core across its depth.");
    }

    [AvaloniaFact]
    public async Task RoundedSideClosesAtAllFourCornersAndArtworkOrientationSurvivesFaceBackSwitches()
    {
        using var bitmap = CreateSplitArtwork();
        using var surface = await CreateFlightSurfaceAsync(bitmap);

        // The four quadrants expose each combination of top/bottom rounded corner
        // and front/back face while the physical side is visible.
        foreach (var degrees in new[] { 45, 135, 225, 315 })
        {
            using var frame = CaptureAtAngle(surface, degrees, $"cover-thickness-rounded-corner-{degrees}.png");
            var pose = Assert.IsType<SharedCoverLayer.Pose>(surface.Layer.Current);
            AssertOneConnectedSilhouette(frame, FindForegroundBounds(frame));
            AssertRoundedSideClosure(frame, pose, degrees);
            FinishFlight(surface);
        }

        // The color split is asymmetric, so it catches a mirrored or abruptly
        // switched face texture immediately before and after both front/back changes.
        foreach (var degrees in new[] { 80, 100, 260, 280 })
        {
            using var frame = CaptureAtAngle(surface, degrees, $"cover-thickness-face-back-{degrees}.png");
            var pose = Assert.IsType<SharedCoverLayer.Pose>(surface.Layer.Current);
            AssertSplitArtworkOrientation(frame, pose);
            FinishFlight(surface);
        }

        // Capture tightly around the edge-on switches as well. The silhouette must
        // stay connected and retain a substantial side wall on both sides.
        foreach (var degrees in new[] { 89, 91, 269, 271 })
        {
            using var frame = CaptureAtAngle(surface, degrees, $"cover-thickness-switch-{degrees}.png");
            var pose = Assert.IsType<SharedCoverLayer.Pose>(surface.Layer.Current);
            var (_, _, sidePixels) = FindSideCore(frame);
            Assert.True(sidePixels > pose.Side * 2,
                $"At {degrees}°, the physical wall should remain visible through the face/back switch.");
            AssertOneConnectedSilhouette(frame, FindForegroundBounds(frame));
            FinishFlight(surface);
        }
    }

    [AvaloniaFact]
    public async Task ExistingFullPlayArtworkCanBeInspectedAcrossTheTurn()
    {
        // Optional local visual smoke test. Normal runs stay independent of this
        // machine's screenshot and use the deterministic geometry fixtures above.
        var screenshotPath = Environment.GetEnvironmentVariable("PRISMWAVE_REAL_COVER_SCREENSHOT");
        if (string.IsNullOrWhiteSpace(screenshotPath) || !File.Exists(screenshotPath)) return;

        using var screenshot = SKBitmap.Decode(screenshotPath)
            ?? throw new InvalidOperationException("Could not decode the local FullPlay screenshot.");
        var sourceRect = new SKRect(290, 348, 815, 873);
        Assert.True(screenshot.Width >= sourceRect.Right && screenshot.Height >= sourceRect.Bottom);
        using var artworkPixels = new SKBitmap(420, 420, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(artworkPixels))
        using (var clip = new SKPath())
        using (var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High })
        {
            canvas.Clear(SKColors.Transparent);
            clip.AddRoundRect(new SKRect(0, 0, 420, 420), 16, 16);
            canvas.ClipPath(clip, SKClipOperation.Intersect, true);
            canvas.DrawBitmap(screenshot, sourceRect, new SKRect(0, 0, 420, 420), paint);
        }

        using var encoded = artworkPixels.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("Could not encode the local FullPlay cover crop.");
        using var artwork = new Bitmap(encoded.AsStream());
        using var surface = await CreateFlightSurfaceAsync(artwork);

        foreach (var expanding in new[] { true, false })
        foreach (var degrees in new[] { 45, 75, 90 })
        {
            surface.Layer.Begin(surface.Small, surface.Thumbnail, surface.Large, surface.Artwork, 1);
            var participant = (IRevealParticipant)surface.Layer;
            var from = expanding ? 0d : 1d;
            var to = expanding ? 1d : 0d;
            var duration = participant.DurationMilliseconds(expanding, 1) / 1000;
            var angle = degrees * Math.PI / 180;
            if (!expanding) angle = Math.Tau - angle;
            participant.Advance(0, from, to, duration);
            Render(surface.Window);
            var t = FindProgressForAngle(surface.Layer, participant, angle, expanding, duration);
            participant.Advance(t, from, to, duration);
            Render(surface.Window);
            using var frame = CapturePose(
                surface.Window,
                $"cover-thickness-real-art-{(expanding ? "open" : "close")}-{degrees}.png",
                surface.Layer,
                "cropped existing FullPlay artwork; Headless Skia frame, not live-window capture");
            FinishFlight(surface);
        }
    }

    [AvaloniaFact]
    public async Task RevealScheduleRetainsPixelsThroughReversalAndLandsNaturallyAtProgressOne()
    {
        using var bitmap = CreateArtwork();
        using var surface = await CreateFlightSurfaceAsync(bitmap, withReveal: true);
        var reveal = Assert.IsType<AnimatedReveal>(surface.Reveal);
        var callbacks = new Queue<Action<TimeSpan>>();
        reveal.AnimationFrameSchedulerOverride = callbacks.Enqueue;

        // Save the real settled FullPlay appearance, then close without animation so
        // the following run exercises AnimatedReveal's participant and frame schedule.
        reveal.AnimationsEnabledOverride = false;
        reveal.IsExpanded = true;
        Render(surface.Window);
        using var landedBaseline = Capture(surface.Window, "cover-thickness-reveal-landed-baseline.png");
        reveal.IsExpanded = false;
        Render(surface.Window);
        reveal.AnimationsEnabledOverride = true;

        surface.Layer.Begin(surface.Small, surface.Thumbnail, surface.Large, surface.Artwork, 1);
        reveal.Participant = (IRevealParticipant)surface.Layer;
        reveal.IsExpanded = true;
        Assert.Single(callbacks);

        var timestamp = TimeSpan.Zero;
        AdvanceRevealFrame(callbacks, timestamp);
        Render(surface.Window);
        for (var frame = 0; frame < 7; frame++)
        {
            timestamp += TimeSpan.FromMilliseconds(16);
            AdvanceRevealFrame(callbacks, timestamp);
            Render(surface.Window);
        }

        var beforeReversePose = Assert.IsType<SharedCoverLayer.Pose>(surface.Layer.Current);
        using var beforeReverse = Capture(surface.Window, "cover-thickness-reveal-before-reverse.png");

        reveal.IsExpanded = false;
        timestamp += TimeSpan.FromMilliseconds(16);
        AdvanceRevealFrame(callbacks, timestamp);
        Render(surface.Window);
        var atReverseStartPose = Assert.IsType<SharedCoverLayer.Pose>(surface.Layer.Current);
        using var atReverseStart = Capture(surface.Window, "cover-thickness-reveal-at-reverse-start.png");
        AssertPoseNear(beforeReversePose, atReverseStartPose);
        AssertSamePixels(beforeReverse, atReverseStart);

        timestamp += TimeSpan.FromMilliseconds(16);
        AdvanceRevealFrame(callbacks, timestamp);
        Render(surface.Window);
        var afterReversePose = Assert.IsType<SharedCoverLayer.Pose>(surface.Layer.Current);
        using var afterReverse = Capture(surface.Window, "cover-thickness-reveal-after-reverse-tick.png");
        Assert.NotEqual(atReverseStartPose, afterReversePose);
        Assert.True(CountPixelDifferences(atReverseStart, afterReverse) > 0,
            "The displayed cover should continue moving after the reveal reverses.");

        // Reverse once more and let the actual reveal schedule reach t=1. Settle()
        // must finish the layer and restore the exact settled target pixels.
        reveal.IsExpanded = true;
        timestamp += TimeSpan.FromMilliseconds(16);
        AdvanceRevealFrame(callbacks, timestamp);
        Render(surface.Window);
        using var atReopenStart = Capture(surface.Window, "cover-thickness-reveal-at-reopen-start.png");
        AssertSamePixels(afterReverse, atReopenStart);

        for (var frame = 0; frame < 80 && !reveal.TransitionTask.IsCompleted; frame++)
        {
            timestamp += TimeSpan.FromMilliseconds(16);
            AdvanceRevealFrame(callbacks, timestamp);
            Render(surface.Window);
        }

        Assert.True(reveal.TransitionTask.IsCompletedSuccessfully);
        Assert.Empty(callbacks);
        Assert.False(surface.Layer.Active);
        Assert.Null(surface.Layer.Current);
        Assert.Equal(1, surface.Small.Opacity);
        Assert.Equal(1, surface.Large.Opacity);
        using var landed = Capture(
            surface.Window,
            "cover-thickness-reveal-landed.png",
            "solid-green controlled-color geometry fixture; natural AnimatedReveal t=1 landing; participant Finish restored exact settled target pixels; angular endpoint is one full turn (2π radians)");
        AssertSamePixels(landedBaseline, landed);
    }

    private static double FindProgressForAngle(
        SharedCoverLayer layer,
        IRevealParticipant participant,
        double targetAngle,
        bool expanding,
        double duration)
    {
        var low = 0d;
        var high = .5d;
        for (var iteration = 0; iteration < 24; iteration++)
        {
            var middle = (low + high) / 2;
            participant.Advance(middle, 0, 1, duration);
            var angle = Assert.IsType<SharedCoverLayer.Pose>(layer.Current).Angle;
            if (expanding ? angle < targetAngle : angle > targetAngle)
                low = middle;
            else
                high = middle;
        }

        return (low + high) / 2;
    }

    private static async Task<FlightSurface> CreateFlightSurfaceAsync(Bitmap bitmap, bool withReveal = false)
    {
        var key = "cover-thickness-surface-" + Guid.NewGuid().ToString("N");
        CoverBitmapCache.Put(key, 420, bitmap);
        var thumbnail = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 18 };
        var artwork = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 18 };
        var small = new Border
        {
            Width = 300,
            Height = 300,
            CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(330, 250, 0, 0),
            Child = thumbnail
        };
        var large = new Border
        {
            Width = 300,
            Height = 300,
            CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(500, 200, 0, 0),
            Child = artwork
        };
        var layer = new SharedCoverLayer
        {
            Width = 560,
            Height = 560,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative)
        };
        var root = new Grid
        {
            Width = 960,
            Height = 800,
            Background = new SolidColorBrush(Color.FromRgb(Background.Red, Background.Green, Background.Blue))
        };
        root.Children.Add(small);

        AnimatedReveal? reveal = null;
        if (withReveal)
        {
            var targetRoot = new Grid { Width = 960, Height = 800 };
            targetRoot.Children.Add(large);
            reveal = new AnimatedReveal
            {
                Width = 960,
                Height = 800,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                KeepVisibleWhenCollapsed = true,
                Child = targetRoot
            };
            root.Children.Add(reveal);
        }
        else
        {
            root.Children.Add(large);
        }

        root.Children.Add(layer);
        var window = new Window
        {
            Width = 960,
            Height = 800,
            Background = new SolidColorBrush(Color.FromRgb(Background.Red, Background.Green, Background.Blue)),
            Content = root
        };
        window.Show();

        for (var attempt = 0; attempt < 100 && (thumbnail.Artwork is null || artwork.Artwork is null); attempt++)
        {
            await Task.Delay(10);
            Render(window);
        }

        Assert.NotNull(thumbnail.Artwork);
        Assert.NotNull(artwork.Artwork);
        return new FlightSurface(window, small, large, thumbnail, artwork, layer, reveal);
    }

    private static SKBitmap CaptureAtAngle(FlightSurface surface, int degrees, string name)
    {
        var targetAngle = degrees * Math.PI / 180;
        var expanding = degrees < 180;
        var from = expanding ? 0 : 1;
        var to = expanding ? 1 : 0;
        surface.Layer.Begin(surface.Small, surface.Thumbnail, surface.Large, surface.Artwork, 1);
        var participant = (IRevealParticipant)surface.Layer;
        var duration = participant.DurationMilliseconds(expanding, Math.Abs(to - from)) / 1000;
        participant.Advance(0, from, to, duration);
        Render(surface.Window);
        var t = FindProgressForAngle(surface.Layer, participant, targetAngle, expanding, duration);
        participant.Advance(t, from, to, duration);
        Render(surface.Window);

        var pose = Assert.IsType<SharedCoverLayer.Pose>(surface.Layer.Current);
        Assert.InRange(Math.Abs(pose.Angle - targetAngle), 0, .01);
        return CapturePose(surface.Window, name, surface.Layer, "controlled-color geometry fixture");
    }

    private static void FinishFlight(FlightSurface surface)
    {
        ((IRevealParticipant)surface.Layer).Finish();
        Render(surface.Window);
    }

    private static void AdvanceRevealFrame(Queue<Action<TimeSpan>> callbacks, TimeSpan timestamp)
    {
        var pending = callbacks.Count;
        Assert.True(pending > 0, "The active reveal should have a scheduled animation frame.");
        while (pending-- > 0) callbacks.Dequeue()(timestamp);
    }

    private static void AssertRoundedSideClosure(SKBitmap frame, SharedCoverLayer.Pose pose, int degrees)
    {
        var (sideCore, sideBounds, sidePixels) = FindSideCore(frame);
        Assert.True(sidePixels > pose.Side * 2,
            $"At {degrees}°, expected a physical side wall at all rounded closures; found {sidePixels} side pixels.");

        var middleY = Math.Clamp((int)Math.Round(pose.Center.Y), 0, frame.Height - 1);
        AssertSideAndArtworkTouchOnRow(frame, sideCore, middleY, degrees, "center");
        AssertSideAndArtworkTouchNearEnd(frame, sideCore, sideBounds.MinY, degrees, "upper");
        AssertSideAndArtworkTouchNearEnd(frame, sideCore, sideBounds.MaxY, degrees, "lower");

        var silhouette = FindForegroundBounds(frame);
        var centerWidth = CountForegroundAtRow(frame, middleY);
        Assert.True(CountForegroundAtRow(frame, silhouette.MinY + 4) < centerWidth,
            $"At {degrees}°, the upper rounded corner should taper toward its closed end.");
        Assert.True(CountForegroundAtRow(frame, silhouette.MaxY - 4) < centerWidth,
            $"At {degrees}°, the lower rounded corner should taper toward its closed end.");
    }

    private static void AssertSideAndArtworkTouchOnRow(
        SKBitmap frame, bool[] sideCore, int y, int degrees, string end)
    {
        Assert.True(y >= 0 && y < frame.Height);
        var sideXs = Enumerable.Range(0, frame.Width).Where(x => sideCore[y * frame.Width + x]).ToArray();
        Assert.NotEmpty(sideXs);
        Assert.True(sideXs.Any(sideX =>
        {
            for (var x = 0; x < frame.Width; x++)
                if (IsSplitArtwork(frame.GetPixel(x, y)) && Math.Abs(x - sideX) <= 3) return true;
            return false;
        }), $"At {degrees}°, the side wall must meet the artwork face along the {end} scanline.");
    }

    private static void AssertSideAndArtworkTouchNearEnd(
        SKBitmap frame, bool[] sideCore, int endpointY, int degrees, string end)
    {
        const int cornerBand = 24;
        const int contactAllowance = 3;
        var sidePixels = new List<(int X, int Y)>();
        for (var y = Math.Max(0, endpointY - cornerBand); y <= Math.Min(frame.Height - 1, endpointY + cornerBand); y++)
        for (var x = 0; x < frame.Width; x++)
            if (sideCore[y * frame.Width + x]) sidePixels.Add((x, y));

        var touched = sidePixels.Any(side =>
        {
            for (var dy = -contactAllowance; dy <= contactAllowance; dy++)
            for (var dx = -contactAllowance; dx <= contactAllowance; dx++)
            {
                var x = side.X + dx;
                var y = side.Y + dy;
                if (x < 0 || x >= frame.Width || y < 0 || y >= frame.Height) continue;
                if (IsSplitArtwork(frame.GetPixel(x, y))) return true;
            }
            return false;
        });
        Assert.True(touched,
            $"At {degrees}°, the side wall must close against artwork at the {end} rounded corner.");
    }

    private static void AssertSplitArtworkOrientation(SKBitmap frame, SharedCoverLayer.Pose pose)
    {
        var y = Math.Clamp((int)Math.Round(pose.Center.Y), 0, frame.Height - 1);
        var redXs = new List<int>();
        var blueXs = new List<int>();
        for (var x = 0; x < frame.Width; x++)
        {
            var pixel = frame.GetPixel(x, y);
            if (IsRedArtwork(pixel)) redXs.Add(x);
            if (IsBlueArtwork(pixel)) blueXs.Add(x);
        }

        Assert.NotEmpty(redXs);
        Assert.NotEmpty(blueXs);
        Assert.True(redXs.Max() < blueXs.Min(),
            $"The front/back texture should keep its red-left/blue-right orientation at {pose.Angle * 180 / Math.PI:0.0}°.");
    }

    private static (bool[] Mask, PixelBounds Bounds, int Count) FindSideCore(SKBitmap frame)
    {
        var mask = new bool[frame.Width * frame.Height];
        var minX = frame.Width;
        var minY = frame.Height;
        var maxX = -1;
        var maxY = -1;
        var count = 0;
        for (var y = 0; y < frame.Height; y++)
        for (var x = 0; x < frame.Width; x++)
        {
            if (!IsSideCore(frame.GetPixel(x, y))) continue;
            mask[y * frame.Width + x] = true;
            count++;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }

        Assert.True(count > 0, "Expected solid pixels from the rendered physical side.");
        return (mask, new PixelBounds(minX, minY, maxX, maxY), count);
    }

    private static void AssertUnchangedOutsideDilatedMask(
        SKBitmap expected, SKBitmap actual, bool[] mask, int allowance)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        Assert.Equal(expected.Width * expected.Height, mask.Length);
        var allowed = new bool[mask.Length];
        for (var y = 0; y < actual.Height; y++)
        for (var x = 0; x < actual.Width; x++)
        {
            if (!mask[y * actual.Width + x]) continue;
            for (var dy = -allowance; dy <= allowance; dy++)
            for (var dx = -allowance; dx <= allowance; dx++)
            {
                var nx = x + dx;
                var ny = y + dy;
                if (nx >= 0 && nx < actual.Width && ny >= 0 && ny < actual.Height)
                    allowed[ny * actual.Width + nx] = true;
            }
        }

        for (var y = 0; y < actual.Height; y++)
        for (var x = 0; x < actual.Width; x++)
        {
            if (allowed[y * actual.Width + x]) continue;
            Assert.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y));
        }
    }

    private static int CountPixelDifferences(SKBitmap first, SKBitmap second)
    {
        Assert.Equal(first.Width, second.Width);
        Assert.Equal(first.Height, second.Height);
        var count = 0;
        for (var y = 0; y < first.Height; y++)
        for (var x = 0; x < first.Width; x++)
            if (first.GetPixel(x, y) != second.GetPixel(x, y)) count++;
        return count;
    }

    private static void AssertPoseNear(SharedCoverLayer.Pose expected, SharedCoverLayer.Pose actual)
    {
        Assert.InRange(((Vector)(expected.Center - actual.Center)).Length, 0, 1e-6);
        Assert.InRange(Math.Abs(expected.Side - actual.Side), 0, 1e-6);
        Assert.InRange(Math.Abs(expected.Radius - actual.Radius), 0, 1e-6);
        Assert.InRange(Math.Abs(expected.Angle - actual.Angle), 0, 1e-6);
    }

    private static SideMetrics InspectSideFrame(SKBitmap frame, SharedCoverLayer.Pose pose, int degrees)
    {
        var sideCore = new bool[frame.Width * frame.Height];
        var silhouette = FindForegroundBounds(frame);
        var sideOnLeft = Math.Sin(pose.Angle) * Math.Cos(pose.Angle) > 0;
        var sideRegionMinX = sideOnLeft ? silhouette.MinX : Math.Max(silhouette.MinX, silhouette.MaxX - 22);
        var sideRegionMaxX = sideOnLeft ? Math.Min(silhouette.MaxX, silhouette.MinX + 22) : silhouette.MaxX;
        var coreCount = 0;
        var coreMinY = frame.Height;
        var coreMaxY = -1;
        var coreXSum = 0L;

        for (var y = 0; y < frame.Height; y++)
        for (var x = 0; x < frame.Width; x++)
        {
            if (x < sideRegionMinX || x > sideRegionMaxX) continue;
            if (!IsSideCore(frame.GetPixel(x, y))) continue;
            sideCore[y * frame.Width + x] = true;
            coreCount++;
            coreMinY = Math.Min(coreMinY, y);
            coreMaxY = Math.Max(coreMaxY, y);
            coreXSum += x;
        }

        Assert.True(coreCount > pose.Side * 2,
            $"At {degrees}°, expected a substantial Skia-rendered side wall; found {coreCount} side-tone pixels.");
        Assert.True(coreMaxY - coreMinY + 1 >= pose.Side * .7,
            $"At {degrees}°, the side wall should continue along the rounded cover edge.");

        AssertNoProjectionOutsideSide(frame, sideCore);
        AssertOneConnectedSilhouette(frame, silhouette);

        var middleY = Math.Clamp((int)Math.Round(pose.Center.Y), 0, frame.Height - 1);
        var foregroundRun = FindHorizontalRun(frame, middleY, IsForeground);
        // At exact side-on pose the projected faces have zero visible area, so
        // the full horizontal run is the physical wall itself.
        var artworkWidth = degrees == 90 ? 0 : FindHorizontalRun(frame, middleY, IsArtwork).Width;
        var sideExtension = foregroundRun.Width - artworkWidth;
        var minimumExtension = degrees switch
        {
            45 => 9,
            75 => 11,
            90 => 12,
            _ => 9
        };
        Assert.True(sideExtension >= minimumExtension,
            $"At {degrees}°, the rendered side must extend at least {minimumExtension}px beyond the artwork face; " +
            $"Skia measured {foregroundRun.Width}px total and {artworkWidth}px of artwork.");

        var centerSidePixels = 0;
        for (var x = 0; x < frame.Width; x++)
            if (sideCore[middleY * frame.Width + x]) centerSidePixels++;
        var minimumSolidCore = degrees == 90 ? 8 : Math.Max(2, minimumExtension - 1);
        Assert.True(centerSidePixels >= minimumSolidCore,
            $"At {degrees}°, the center scanline should contain a visible slab, got {centerSidePixels} solid side pixels.");
        var centerSideXs = Enumerable.Range(0, frame.Width)
            .Where(x => sideCore[middleY * frame.Width + x])
            .ToArray();
        Assert.True(centerSideXs[^1] - centerSideXs[0] + 1 <= 22,
            $"At {degrees}°, the center scanline side wall should stay a narrow physical slab, got {centerSideXs[^1] - centerSideXs[0] + 1}px.");

        var centerWidth = foregroundRun.Width;
        if (degrees != 90)
        {
            var upperCornerWidth = CountForegroundAtRow(frame, silhouette.MinY + 4);
            var lowerCornerWidth = CountForegroundAtRow(frame, silhouette.MaxY - 4);
            Assert.True(upperCornerWidth < centerWidth,
                $"At {degrees}°, the upper rounded side corner should taper ({upperCornerWidth}px vs {centerWidth}px).");
            Assert.True(lowerCornerWidth < centerWidth,
                $"At {degrees}°, the lower rounded side corner should taper ({lowerCornerWidth}px vs {centerWidth}px).");
        }

        var sideCenterX = coreXSum / (double)coreCount;
        var direction = Math.Abs(sideCenterX - pose.Center.X) < 4
            ? 0
            : Math.Sign(sideCenterX - pose.Center.X);
        return new SideMetrics(direction);
    }

    private static void AssertNoProjectionOutsideSide(SKBitmap frame, bool[] sideCore)
    {
        var nearSide = new bool[sideCore.Length];
        const int allowance = 3;
        for (var y = 0; y < frame.Height; y++)
        for (var x = 0; x < frame.Width; x++)
        {
            if (!sideCore[y * frame.Width + x]) continue;
            for (var dy = -allowance; dy <= allowance; dy++)
            for (var dx = -allowance; dx <= allowance; dx++)
            {
                var nx = x + dx;
                var ny = y + dy;
                if (nx >= 0 && nx < frame.Width && ny >= 0 && ny < frame.Height)
                    nearSide[ny * frame.Width + nx] = true;
            }
        }

        for (var y = 0; y < frame.Height; y++)
        for (var x = 0; x < frame.Width; x++)
        {
            var pixel = frame.GetPixel(x, y);
            if (!IsNeutralProjectionTone(pixel) || nearSide[y * frame.Width + x]) continue;
            Assert.Fail($"Unexpected neutral dark pixel at ({x},{y}) outside the solid side wall: {pixel}.");
        }
    }

    private static void AssertOneConnectedSilhouette(SKBitmap frame, PixelBounds bounds)
    {
        var visited = new bool[frame.Width * frame.Height];
        var queue = new Queue<int>();
        var components = 0;

        for (var y = bounds.MinY; y <= bounds.MaxY; y++)
        for (var x = bounds.MinX; x <= bounds.MaxX; x++)
        {
            var start = y * frame.Width + x;
            if (visited[start] || !IsForeground(frame.GetPixel(x, y))) continue;
            components++;
            Assert.True(components == 1,
                $"The projected artwork and rounded side should form one connected silhouette; found component {components}.");
            visited[start] = true;
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                var currentX = current % frame.Width;
                var currentY = current / frame.Width;
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    var nx = currentX + dx;
                    var ny = currentY + dy;
                    if (nx < bounds.MinX || nx > bounds.MaxX || ny < bounds.MinY || ny > bounds.MaxY)
                        continue;
                    var next = ny * frame.Width + nx;
                    if (visited[next] || !IsForeground(frame.GetPixel(nx, ny))) continue;
                    visited[next] = true;
                    queue.Enqueue(next);
                }
            }
        }

        Assert.Equal(1, components);
        for (var y = bounds.MinY; y <= bounds.MaxY; y++)
        {
            var runs = 0;
            var inRun = false;
            for (var x = bounds.MinX; x <= bounds.MaxX; x++)
            {
                var foreground = IsForeground(frame.GetPixel(x, y));
                if (foreground && !inRun) runs++;
                inRun = foreground;
            }
            Assert.Equal(1, runs);
        }
    }

    private static PixelBounds FindForegroundBounds(SKBitmap frame)
    {
        var minX = frame.Width;
        var minY = frame.Height;
        var maxX = -1;
        var maxY = -1;
        for (var y = 0; y < frame.Height; y++)
        for (var x = 0; x < frame.Width; x++)
        {
            if (!IsForeground(frame.GetPixel(x, y))) continue;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }

        Assert.True(maxX >= minX && maxY >= minY, "Expected a rendered cover silhouette.");
        return new PixelBounds(minX, minY, maxX, maxY);
    }

    private static HorizontalRun FindHorizontalRun(SKBitmap frame, int y, Func<SKColor, bool> predicate)
    {
        var minX = frame.Width;
        var maxX = -1;
        for (var x = 0; x < frame.Width; x++)
        {
            if (!predicate(frame.GetPixel(x, y))) continue;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
        }
        Assert.True(maxX >= minX, $"Expected a visible scanline at y={y}.");
        return new HorizontalRun(minX, maxX);
    }

    private static int CountForegroundAtRow(SKBitmap frame, int y)
    {
        var count = 0;
        for (var x = 0; x < frame.Width; x++)
            if (IsForeground(frame.GetPixel(x, y))) count++;
        return count;
    }

    private static bool IsForeground(SKColor pixel) =>
        pixel.Red < 250 || pixel.Green < 250 || pixel.Blue < 250;

    private static bool IsArtwork(SKColor pixel) =>
        Math.Abs(pixel.Red - ArtworkColor.Red) <= 4 &&
        Math.Abs(pixel.Green - ArtworkColor.Green) <= 4 &&
        Math.Abs(pixel.Blue - ArtworkColor.Blue) <= 4;

    private static bool IsSideCore(SKColor pixel)
    {
        var minimum = Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue));
        var maximum = Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue));
        if (minimum > 20 && maximum < 175 && maximum - minimum <= 36)
            return true;

        if (pixel.Green > 60 && pixel.Green < 250 &&
            pixel.Green > pixel.Red * 1.35 && pixel.Green > pixel.Blue * 1.15 &&
            (Math.Abs(pixel.Red - ArtworkColor.Red) +
             Math.Abs(pixel.Green - ArtworkColor.Green) +
             Math.Abs(pixel.Blue - ArtworkColor.Blue) > 20))
            return true;

        var tintedRedSide = pixel.Red > 64 && pixel.Red > pixel.Green * 1.6 &&
                            pixel.Red > pixel.Blue * 1.6 &&
                            (pixel.Red < 245 || pixel.Green > 0 || pixel.Blue > 0);
        var tintedBlueSide = pixel.Blue > 64 && pixel.Blue > pixel.Red * 1.6 &&
                             pixel.Blue > pixel.Green * 1.3 &&
                             (pixel.Blue < 245 || pixel.Red > 0 || pixel.Green > 0);
        return tintedRedSide || tintedBlueSide;
    }

    private static bool IsNeutralProjectionTone(SKColor pixel)
    {
        var minimum = Math.Min(pixel.Red, Math.Min(pixel.Green, pixel.Blue));
        var maximum = Math.Max(pixel.Red, Math.Max(pixel.Green, pixel.Blue));
        return minimum < 235 && maximum < 250 && maximum - minimum <= 10;
    }

    private static Bitmap CreateArtwork()
    {
        using var source = new SKBitmap(420, 420);
        source.Erase(ArtworkColor);
        using var data = source.Encode(SKEncodedImageFormat.Png, 100);
        return new Bitmap(data.AsStream());
    }

    private static Bitmap CreateTransparentArtwork()
    {
        using var source = new SKBitmap(new SKImageInfo(420, 420, SKColorType.Bgra8888, SKAlphaType.Premul));
        source.Erase(SKColors.Transparent);
        using var data = source.Encode(SKEncodedImageFormat.Png, 100);
        return new Bitmap(data.AsStream());
    }

    private static Bitmap CreateSplitArtwork()
    {
        using var source = new SKBitmap(420, 420);
        using var canvas = new SKCanvas(source);
        canvas.Clear(SKColors.Red);
        using var blue = new SKPaint { Color = SKColors.Blue };
        canvas.DrawRect(210, 0, 210, 420, blue);
        using var data = source.Encode(SKEncodedImageFormat.Png, 100);
        return new Bitmap(data.AsStream());
    }

    private static bool IsSplitArtwork(SKColor pixel) => IsRedArtwork(pixel) || IsBlueArtwork(pixel);

    private static bool IsRedArtwork(SKColor pixel) =>
        pixel.Red > 150 && pixel.Red > pixel.Green * 1.6 && pixel.Red > pixel.Blue * 1.6;

    private static bool IsBlueArtwork(SKColor pixel) =>
        pixel.Blue > 150 && pixel.Blue > pixel.Red * 1.6 && pixel.Blue > pixel.Green * 1.3;

    private static SKBitmap CapturePose(
        Window window,
        string name,
        SharedCoverLayer layer,
        string fixtureLabel = "controlled-color geometry fixture")
    {
        var pose = Assert.IsType<SharedCoverLayer.Pose>(layer.Current);
        var state = FormattableString.Invariant(
            $"fixture={fixtureLabel}; angleRadians={pose.Angle:R}; angleDegrees={pose.Angle * 180 / Math.PI:R}; progress={pose.Progress:R}; centerX={pose.Center.X:R}; centerY={pose.Center.Y:R}; side={pose.Side:R}");
        return Capture(window, name, state);
    }

    private static SKBitmap Capture(Window window, string name, string? state = null)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name), encoded.ToArray());
            if (state is not null)
                File.WriteAllText(Path.ChangeExtension(Path.Combine(folder, name), ".txt"), state);
        }
        encoded.Position = 0;
        return SKBitmap.Decode(encoded) ?? throw new InvalidOperationException("Could not decode the rendered frame.");
    }

    private static void AssertSamePixels(SKBitmap expected, SKBitmap actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        for (var y = 0; y < expected.Height; y++)
        for (var x = 0; x < expected.Width; x++)
            Assert.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y));
    }

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private readonly record struct PixelBounds(int MinX, int MinY, int MaxX, int MaxY);
    private readonly record struct HorizontalRun(int MinX, int MaxX)
    {
        public int Width => MaxX - MinX + 1;
    }
    private readonly record struct SideMetrics(int SideDirection);

    private sealed class FlightSurface(
        Window window,
        Border small,
        Border large,
        StableCoverImage thumbnail,
        StableCoverImage artwork,
        SharedCoverLayer layer,
        AnimatedReveal? reveal) : IDisposable
    {
        internal Window Window { get; } = window;
        internal Border Small { get; } = small;
        internal Border Large { get; } = large;
        internal StableCoverImage Thumbnail { get; } = thumbnail;
        internal StableCoverImage Artwork { get; } = artwork;
        internal SharedCoverLayer Layer { get; } = layer;
        internal AnimatedReveal? Reveal { get; } = reveal;

        public void Dispose() => Window.Close();
    }
}
