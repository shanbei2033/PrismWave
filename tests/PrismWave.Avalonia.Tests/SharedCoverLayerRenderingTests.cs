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

public sealed class SharedCoverLayerRenderingTests
{
    [AvaloniaFact]
    public async Task FrontAndBackFacesKeepTheArtworkOrientationAndTheEdgeOnFrameRemainsVisible()
    {
        var key = "cover-flight-render-" + Guid.NewGuid().ToString("N");
        using var bitmap = CreateSplitArtwork();
        CoverBitmapCache.Put(key, 420, bitmap);

        var thumbnail = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 10 };
        var artwork = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 18 };
        var small = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 590, 0, 0), Child = thumbnail
        };
        var large = new Border
        {
            Width = 300, Height = 300, CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(500, 200, 0, 0), Child = artwork
        };
        var layer = new SharedCoverLayer
        {
            Width = 560, Height = 560,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative)
        };
        var root = new Grid { Width = 960, Height = 800, Background = global::Avalonia.Media.Brushes.DarkSlateGray };
        root.Children.Add(small);
        root.Children.Add(large);
        root.Children.Add(layer);
        var window = new Window { Width = 960, Height = 800, Background = global::Avalonia.Media.Brushes.Black, Content = root };
        window.Show();

        try
        {
            await Task.Delay(35);
            Render(window);
            Assert.NotNull(thumbnail.Artwork);
            Assert.NotNull(artwork.Artwork);
            using var baseline = Capture(window, "cover-flight-baseline.png");
            layer.Begin(small, thumbnail, large, artwork, 1);
            var participant = (IRevealParticipant)layer;
            participant.DurationMilliseconds(expanding: true, distance: 1);

            participant.Advance(0, 0, 1, .6);
            await Task.Delay(30);
            Render(window);
            using var openingFace = Capture(window, "cover-flight-opening.png");
            AssertRedLeftBlueRight(openingFace, 52, 622, 14);

            // Smoothstep reaches a near-edge-on pose just after the first third.
            participant.Advance(.33, 0, 1, .6);
            Render(window);
            using var edgeOn = Capture(window, "cover-flight-edge.png");
            var arc = 16 * .33 * .33 * .67 * .67;
            var expectedCenter = new Point(52 + 598 * CoverBitmapMotionProgress(.33) + 19 * arc,
                622 - 272 * CoverBitmapMotionProgress(.33) - 24 * arc);
            var edge = Pixel(edgeOn, (int)Math.Round(expectedCenter.X) + 2, (int)Math.Round(expectedCenter.Y));
            var edgeMaximum = Math.Max(edge.Red, Math.Max(edge.Green, edge.Blue));
            var edgeMinimum = Math.Min(edge.Red, Math.Min(edge.Green, edge.Blue));
            Assert.True(edgeMaximum is > 120 and < 255 && edgeMaximum - edgeMinimum > 80,
                $"Expected a shaded edge that carries the cover's color at {expectedCenter}, got {edge}.");

            var backProgress = participant.Advance(.5, 0, 1, .6);
            Render(window);
            using var backFace = Capture(window, "cover-flight-back.png");
            var center = new Point(52 + 598 * .5 + 19, 622 - 272 * .5 - 24);
            AssertRedLeftBlueRight(backFace, (int)Math.Round(center.X), (int)Math.Round(center.Y), 38);

            participant.DurationMilliseconds(expanding: false, distance: backProgress);
            participant.Advance(0, backProgress, 0, .5);
            Render(window);
            using var reversed = Capture(window, "cover-flight-reversed.png");
            AssertSamePixels(backFace, reversed);

            participant.DurationMilliseconds(expanding: true, distance: 1 - backProgress);
            participant.Advance(0, backProgress, 1, .6);
            Render(window);
            using var reopened = Capture(window, "cover-flight-reopened.png");
            AssertSamePixels(backFace, reopened);
            participant.Finish();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task MidFlightReversalKeepsTheExactPoseAndContinuesWithItsMomentum()
    {
        var key = "cover-flight-reversal-" + Guid.NewGuid().ToString("N");
        using var bitmap = CreateSplitArtwork();
        CoverBitmapCache.Put(key, 420, bitmap);

        var thumbnail = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 10 };
        var artwork = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 18 };
        var small = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 590, 0, 0), Child = thumbnail
        };
        var large = new Border
        {
            Width = 300, Height = 300, CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(500, 200, 0, 0), Child = artwork
        };
        var layer = new SharedCoverLayer
        {
            Width = 560, Height = 560,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative)
        };
        var root = new Grid { Width = 960, Height = 800, Background = global::Avalonia.Media.Brushes.DarkSlateGray };
        root.Children.Add(small);
        root.Children.Add(large);
        root.Children.Add(layer);
        var window = new Window { Width = 960, Height = 800, Background = global::Avalonia.Media.Brushes.Black, Content = root };
        window.Show();

        try
        {
            await Task.Delay(35);
            Render(window);
            layer.Begin(small, thumbnail, large, artwork, 1);
            var participant = (IRevealParticipant)layer;
            participant.DurationMilliseconds(expanding: true, distance: 1);
            participant.Advance(.33, 0, 1, .6);
            Render(window);
            using var beforeReverse = Capture(window, "cover-flight-before-reverse.png");

            var progress = CoverBitmapMotionProgress(.33);
            var reverseDuration = participant.DurationMilliseconds(expanding: false, distance: progress);
            participant.Advance(0, progress, 0, reverseDuration / 1000);
            Render(window);
            using var atReverseStart = Capture(window, "cover-flight-at-reverse-start.png");
            AssertSamePixels(beforeReverse, atReverseStart);

            participant.Advance(.01, progress, 0, reverseDuration / 1000);
            Render(window);
            using var afterReverseTick = Capture(window, "cover-flight-after-reverse-tick.png");
            Assert.True(CountPixelDifferences(beforeReverse, afterReverseTick) > 0,
                "Expected the retained pose to continue moving after the direction change.");
            participant.Finish();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReversalAndRetargetDoNotReplayTheLaunchArc()
    {
        var key = "cover-flight-retarget-" + Guid.NewGuid().ToString("N");
        using var bitmap = CreateSplitArtwork();
        CoverBitmapCache.Put(key, 420, bitmap);

        var thumbnail = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 10 };
        var artwork = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 18 };
        var small = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 590, 0, 0), Child = thumbnail
        };
        var large = new Border
        {
            Width = 300, Height = 300, CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(500, 200, 0, 0), Child = artwork
        };
        var layer = new SharedCoverLayer
        {
            Width = 560, Height = 560,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative)
        };
        var root = new Grid { Width = 960, Height = 800, Background = Brushes.DarkSlateGray };
        root.Children.Add(small);
        root.Children.Add(large);
        root.Children.Add(layer);
        var window = new Window { Width = 960, Height = 800, Content = root, Background = Brushes.Black };
        window.Show();

        try
        {
            await Task.Delay(35);
            Render(window);
            Assert.NotNull(thumbnail.Artwork);
            Assert.NotNull(artwork.Artwork);
            layer.Begin(small, thumbnail, large, artwork, 1);
            var participant = (IRevealParticipant)layer;
            participant.DurationMilliseconds(expanding: true, distance: 1);
            var progress = participant.Advance(.33, 0, 1, .6);
            var atReversal = Assert.IsType<SharedCoverLayer.Pose>(layer.Current);

            var reverseDuration = participant.DurationMilliseconds(expanding: false, distance: progress) / 1000;
            participant.Advance(.1, progress, 0, reverseDuration);
            var reversed = Assert.IsType<SharedCoverLayer.Pose>(layer.Current);
            var smallCenter = small.TranslatePoint(
                new Point(small.Bounds.Width / 2, small.Bounds.Height / 2), root)!.Value;
            var expectedCenter = CoverFlightMotion.Hermite(
                atReversal.Center, smallCenter, atReversal.CenterVelocity, reverseDuration, .1);
            Assert.InRange(((Vector)(reversed.Center - expectedCenter.Position)).Length, 0, .0001);

            // A live destination change starts a new segment at the painted pose and
            // carries its velocity without replaying either launch arc.
            var originalSmallCenter = small.TranslatePoint(
                new Point(small.Bounds.Width / 2, small.Bounds.Height / 2), root)!.Value;
            window.Width = 1040;
            root.Width = 1040;
            small.Margin = new Thickness(60, 590, 0, 0);
            Render(window);
            var beforeRetarget = layer.Current!.Value;
            const double retargetAt = .12;
            const double afterRetargetAt = .13;
            participant.Advance(retargetAt, progress, 0, reverseDuration);
            var advancedToRetarget = CoverFlightMotion.Hermite(
                atReversal.Center, originalSmallCenter, atReversal.CenterVelocity, reverseDuration, retargetAt);
            participant.Advance(afterRetargetAt, progress, 0, reverseDuration);
            var afterRetarget = Assert.IsType<SharedCoverLayer.Pose>(layer.Current);
            var movedSmallCenter = small.TranslatePoint(
                new Point(small.Bounds.Width / 2, small.Bounds.Height / 2), root)!.Value;
            var retargetDuration = reverseDuration * (1 - retargetAt);
            var retargetProgress = (afterRetargetAt - retargetAt) / (1 - retargetAt);
            var expectedRetargetCenter = CoverFlightMotion.Hermite(
                advancedToRetarget.Position, movedSmallCenter, advancedToRetarget.Velocity,
                retargetDuration, retargetProgress);
            Assert.InRange(((Vector)(afterRetarget.Center - expectedRetargetCenter.Position)).Length, 0, .0001);
            Assert.InRange(((Vector)(afterRetarget.CenterVelocity - expectedRetargetCenter.Velocity)).Length, 0, .0001);
            Assert.InRange(((Vector)(beforeRetarget.Center - advancedToRetarget.Position)).Length, 0, 4);
            Assert.True(double.IsFinite(afterRetarget.CenterVelocity.X));
            Assert.True(double.IsFinite(afterRetarget.CenterVelocity.Y));
            Assert.True(double.IsFinite(afterRetarget.AngularVelocity));
            participant.Finish();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RepeatedLargeTargetMovesAdvanceThePoseAndStillLandNaturally()
    {
        var key = "cover-flight-moving-target-" + Guid.NewGuid().ToString("N");
        using var bitmap = CreateSplitArtwork();
        CoverBitmapCache.Put(key, 420, bitmap);
        var thumbnail = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 10 };
        var artwork = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 18 };
        var small = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(20, 590, 0, 0), Child = thumbnail
        };
        var large = new Border
        {
            Width = 300, Height = 300, CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(500, 200, 0, 0), Child = artwork
        };
        var layer = new SharedCoverLayer
        {
            Width = 560, Height = 560,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative)
        };
        var root = new Grid { Width = 960, Height = 800, Background = Brushes.DarkSlateGray };
        root.Children.Add(small);
        root.Children.Add(large);
        root.Children.Add(layer);
        var window = new Window { Width = 960, Height = 800, Content = root, Background = Brushes.Black };
        window.Show();

        try
        {
            await Task.Delay(35);
            Render(window);
            Assert.NotNull(thumbnail.Artwork);
            Assert.NotNull(artwork.Artwork);
            layer.Begin(small, thumbnail, large, artwork, 1);
            var participant = (IRevealParticipant)layer;
            participant.DurationMilliseconds(expanding: true, distance: 1);
            var previous = layer.Current;
            for (var frame = 1; frame <= 4; frame++)
            {
                large.Margin = new Thickness(500 + frame * 16, 200, 0, 0);
                Render(window);
                participant.Advance(.14 + frame * .02, 0, 1, .6);
                var current = Assert.IsType<SharedCoverLayer.Pose>(layer.Current);
                Assert.True(previous is null ||
                    ((Vector)(current.Center - previous.Value.Center)).Length > .25,
                    $"Cover center stopped advancing on target move {frame}.");
                Assert.True(previous is null || Math.Abs(current.Angle - previous.Value.Angle) > .05,
                    $"Cover rotation stopped advancing on target move {frame}.");
                previous = current;
                using var sample = Capture(window, $"cover-flight-moving-target-{frame}.png");
            }

            for (var frame = 5; frame <= 50; frame++)
            {
                participant.Advance(Math.Min(1, .14 + frame * .02), 0, 1, .6);
                Render(window);
                if (layer.Current!.Value.Progress >= 1) break;
            }

            var targetCenter = large.TranslatePoint(
                new Point(large.Bounds.Width / 2, large.Bounds.Height / 2), root)!.Value;
            var landed = layer.Current!.Value;
            Assert.InRange(((Vector)(landed.Center - targetCenter)).Length, 0, .0001);
            Assert.Equal(Math.Tau, landed.Angle, 8);
            participant.Finish();
            Render(window);
            Assert.False(layer.Active);
            Assert.Equal(1, small.Opacity);
            Assert.Equal(1, large.Opacity);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SkiaFlightRendersTheRoundedPhysicalSideWithoutHoverProjection()
    {
        var key = "cover-flight-thickness-" + Guid.NewGuid().ToString("N");
        using var transparent = CreateTransparentArtwork();
        CoverBitmapCache.Put(key, 420, transparent);

        var thumbnail = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 10 };
        var artwork = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 420, CornerRadius = 18 };
        var tilt = new CoverTiltPresenter { CornerRadius = new CornerRadius(18), Artwork = artwork, ShadowOnHover = false };
        var plate = tilt.FindControl<Border>("Plate")!;
        var small = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(100, 100, 0, 0), Child = thumbnail
        };
        var large = new Border
        {
            Width = 300, Height = 300, CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(500, 200, 0, 0), Child = tilt
        };
        var layer = new SharedCoverLayer
        {
            Width = 560, Height = 560,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative)
        };
        var background = Color.FromRgb(240, 240, 240);
        var root = new Grid { Width = 960, Height = 800, Background = new SolidColorBrush(background) };
        root.Children.Add(small);
        root.Children.Add(large);
        root.Children.Add(layer);
        var window = new Window { Width = 960, Height = 800, Content = root, Background = new SolidColorBrush(background) };
        window.Show();

        try
        {
            await Task.Delay(35);
            Render(window);
            Assert.NotNull(thumbnail.Artwork);
            Assert.NotNull(artwork.Artwork);
            using var baseline = Capture(window, "cover-flight-thickness-baseline.png");
            Assert.False(tilt.ShadowOnHover);
            Assert.Equal(0, plate.BoxShadow.Count);
            layer.Begin(small, thumbnail, large, artwork, 1);
            Assert.True(tilt.MotionSuppressed);
            Assert.Equal(0, plate.BoxShadow.Count);
            var participant = (IRevealParticipant)layer;
            participant.DurationMilliseconds(expanding: true, distance: 1);
            participant.Advance(0, 0, 1, .6);
            Render(window);
            using var edgeStart = Capture(window, "cover-flight-thickness-front.png");

            var progress = participant.Advance(.33, 0, 1, .6);
            Render(window);
            using var side = Capture(window, "cover-flight-thickness-side.png");
            var sidePose = layer.Current!.Value;
            Assert.True(Math.Abs(sidePose.Angle) > .8 && Math.Abs(sidePose.Angle) < 2.4);
            Assert.True(CountPixelDifferences(edgeStart, side) >= 100,
                "A transparent cover should still render a clearly visible physical side wall.");
            Assert.Equal(0, CountPixelDifferencesOutsideRadius(
                edgeStart, side, sidePose.Center, sidePose.Side * .62 + 3));

            participant.Advance(1, 0, 1, .6);
            Render(window);
            Assert.True(layer.Active);
            participant.Finish();
            Render(window);
            Assert.False(layer.Active);
            Assert.False(tilt.MotionSuppressed);
            Assert.Equal(1, small.Opacity);
            Assert.Equal(1, large.Opacity);
            Assert.Equal(0, plate.BoxShadow.Count);
            using var finished = Capture(window, "cover-flight-thickness-finished.png");
            AssertSamePixels(baseline, finished);
            Assert.True(progress > 0);
        }
        finally { window.Close(); }
    }

    private static int CountPixelDifferencesOutsideRadius(
        SKBitmap first, SKBitmap second, Point center, double radius)
    {
        Assert.Equal(first.Width, second.Width);
        Assert.Equal(first.Height, second.Height);
        var outside = 0;
        var radiusSquared = radius * radius;
        for (var y = 0; y < first.Height; y++)
        for (var x = 0; x < first.Width; x++)
        {
            if (first.GetPixel(x, y) == second.GetPixel(x, y)) continue;
            var dx = x + .5 - center.X;
            var dy = y + .5 - center.Y;
            if (dx * dx + dy * dy > radiusSquared) outside++;
        }
        return outside;
    }

    private static double CoverBitmapMotionProgress(double t) => t * t * (3 - 2 * t);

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

    private static void AssertRedLeftBlueRight(SKBitmap frame, int centerX, int centerY, int offset)
    {
        var left = Pixel(frame, centerX - offset, centerY);
        var right = Pixel(frame, centerX + offset, centerY);
        Assert.True(left.Red > left.Blue * 2, $"Expected the original red left face, got {left}.");
        Assert.True(right.Blue > right.Red * 2, $"Expected the original blue right face, got {right}.");
    }

    private static void AssertSamePixels(SKBitmap expected, SKBitmap actual)
    {
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        for (var y = 0; y < expected.Height; y++)
        for (var x = 0; x < expected.Width; x++)
            Assert.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y));
    }

    private static int CountPixelDifferences(SKBitmap first, SKBitmap second)
    {
        Assert.Equal(first.Width, second.Width);
        Assert.Equal(first.Height, second.Height);
        var changed = 0;
        for (var y = 0; y < first.Height; y++)
        for (var x = 0; x < first.Width; x++)
            if (first.GetPixel(x, y) != second.GetPixel(x, y)) changed++;
        return changed;
    }

    private static SKBitmap Capture(Window window, string name)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name), encoded.ToArray());
        }
        encoded.Position = 0;
        return SKBitmap.Decode(encoded) ?? throw new InvalidOperationException("Could not decode the rendered cover frame.");
    }

    private static SKColor Pixel(SKBitmap bitmap, int x, int y) =>
        bitmap.GetPixel(Math.Clamp(x, 0, bitmap.Width - 1), Math.Clamp(y, 0, bitmap.Height - 1));

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
