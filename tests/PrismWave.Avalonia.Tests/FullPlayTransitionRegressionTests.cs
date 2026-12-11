using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Views.Shell;
using Xunit;
using Xunit.Abstractions;

namespace PrismWave.Avalonia.Tests;

// Exercise shell lifecycle and the actual cached Skia backdrop without App.Services.
public sealed class FullPlayTransitionRegressionTests(ITestOutputHelper output)
{
    [AvaloniaFact]
    public async Task ExitRendersAnIntermediateFrameAndReleasesContentOnlyAfterItFinishes()
    {
        using var surface = await Surface.CreateAsync();
        var page = new Border { Background = Brushes.White };
        await surface.ShowAsync(page);

        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        Assert.False(exit.IsCompleted);
        Assert.True(surface.Overlay.IsVisible);
        Assert.False(surface.Overlay.IsHitTestVisible);
        Assert.Same(page, surface.Host.Content);
        Assert.NotNull(page.Parent);
        await Task.Delay(65);
        surface.Render();
        Assert.InRange(surface.Overlay.Opacity, .001, .999);
        using (var frame = surface.Window.CaptureRenderedFrame())
        {
            Assert.NotNull(frame);
            using var encoded = new MemoryStream();
            frame.Save(encoded);
            encoded.Position = 0;
            using var pixels = SkiaSharp.SKBitmap.Decode(encoded);
            var pixel = pixels.GetPixel(100, 80);
            Assert.InRange(pixel.Red, (byte)1, (byte)254);
        }

        await exit.WaitAsync(TimeSpan.FromSeconds(3));
        surface.AssertClosed(page);
    }

    [AvaloniaFact]
    public async Task ExitDuringAnImmersiveCrossFadeRetainsBothPaintedPages()
    {
        using var surface = await Surface.CreateAsync();
        var first = new Border { Background = Brushes.Red };
        var second = new Border { Background = Brushes.Blue };
        await surface.ShowAsync(first);
        ShellPage.ShowImmersive(surface.Overlay, surface.Host, second);
        var crossFade = surface.Host.TransitionTask;
        Assert.False(crossFade.IsCompleted);
        Assert.Equal(2, surface.Host.Children.Count);

        // Reproduction: start a new immersive page, then exit before its first
        // frame. Clearing host.Content here used to discard the visible first page.
        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        Assert.Same(second, surface.Host.Content);
        Assert.Equal(2, surface.Host.Children.Count);
        Assert.NotNull(first.Parent);
        Assert.NotNull(second.Parent);
        Assert.True(surface.Overlay.IsVisible);
        Assert.Equal(1, surface.Overlay.Opacity);

        await exit.WaitAsync(TimeSpan.FromSeconds(3));
        surface.AssertClosed(first, second);
        await crossFade.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Empty(surface.Host.Children);
    }

    [AvaloniaFact]
    public async Task ImmediateEnterThenExitStillWaitsForTheRevealExit()
    {
        using var surface = await Surface.CreateAsync();
        var page = new Border();
        ShellPage.ShowImmersive(surface.Overlay, surface.Host, page);
        var entry = surface.Overlay.TransitionTask;
        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        Assert.True(entry.IsCompletedSuccessfully);
        Assert.False(exit.IsCompleted);
        Assert.True(surface.Overlay.IsVisible);
        Assert.Same(page, surface.Host.Content);
        Assert.Single(surface.Host.Children);

        await exit.WaitAsync(TimeSpan.FromSeconds(3));
        surface.AssertClosed(page);
    }

    [AvaloniaFact]
    public async Task ReopeningAnExitPreservesItsFrameAndTheOldExitCannotClearContent()
    {
        using var surface = await Surface.CreateAsync();
        await surface.ShowAsync(new Border());
        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        await Task.Delay(55);
        surface.Render();
        var opacity = surface.Overlay.Opacity;
        var transform = Assert.IsType<TranslateTransform>(surface.Overlay.RenderTransform);
        var x = transform.X;
        var y = transform.Y;
        Assert.InRange(opacity, .001, .999);

        var reopened = new Border();
        ShellPage.ShowImmersive(surface.Overlay, surface.Host, reopened);
        Assert.Equal(opacity, surface.Overlay.Opacity);
        Assert.Equal(x, transform.X);
        Assert.Equal(y, transform.Y);
        Assert.True(surface.Overlay.IsHitTestVisible);
        await exit.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Same(reopened, surface.Host.Content);
        Assert.True(surface.Overlay.IsExpanded);
        Assert.True(surface.Overlay.IsVisible);

        await surface.Overlay.TransitionTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, surface.Overlay.Opacity);
        Assert.Equal(0, transform.Y);
    }

    [AvaloniaFact]
    public async Task OpenCloseOpenCloseLetsOnlyTheLatestExitReleaseContent()
    {
        using var surface = await Surface.CreateAsync();
        var first = new Border();
        var second = new Border();
        await surface.ShowAsync(first);
        var oldExit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        var oldMotion = surface.Overlay.TransitionTask;
        ShellPage.ShowImmersive(surface.Overlay, surface.Host, second);
        var latestExit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        var latestMotion = surface.Overlay.TransitionTask;
        Assert.NotSame(oldMotion, latestMotion);

        // The old exit resumes while IsExpanded is false again. Checking only
        // IsExpanded would incorrectly clear the second page during this exit.
        await oldExit.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(latestMotion.IsCompleted);
        Assert.True(surface.Overlay.IsVisible);
        Assert.Same(second, surface.Host.Content);
        Assert.NotNull(second.Parent);

        await latestExit.WaitAsync(TimeSpan.FromSeconds(3));
        surface.AssertClosed(first, second);
    }

    [AvaloniaFact]
    public async Task RepeatedExitRequestsShareTheActiveMotionWithoutClearingEarly()
    {
        using var surface = await Surface.CreateAsync();
        var page = new Border();
        await surface.ShowAsync(page);
        var firstExit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        var motion = surface.Overlay.TransitionTask;
        var secondExit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        Assert.Same(motion, surface.Overlay.TransitionTask);
        Assert.False(motion.IsCompleted);
        Assert.Same(page, surface.Host.Content);

        await Task.WhenAll(firstExit, secondExit).WaitAsync(TimeSpan.FromSeconds(3));
        surface.AssertClosed(page);
        await ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        surface.AssertClosed(page);
    }

    [AvaloniaFact]
    public async Task DisabledMotionClosesSynchronouslyAndCanBeEnabledAgain()
    {
        using var preference = new IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var surface = await Surface.CreateAsync(animationsEnabled: null);
        var first = new Border();
        ShellPage.ShowImmersive(surface.Overlay, surface.Host, first);
        Assert.True(surface.Overlay.TransitionTask.IsCompletedSuccessfully);
        Assert.Equal(1, surface.Overlay.Opacity);
        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        Assert.True(exit.IsCompletedSuccessfully);
        surface.AssertClosed(first);

        MotionPreferences.AnimationsEnabled = true;
        var second = new Border();
        ShellPage.ShowImmersive(surface.Overlay, surface.Host, second);
        Assert.False(surface.Overlay.TransitionTask.IsCompleted);
        await surface.Overlay.TransitionTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Same(second, surface.Host.Content);
        Assert.True(surface.Overlay.IsVisible);
        Assert.Equal(1, surface.Overlay.Opacity);
    }

    [AvaloniaFact]
    public async Task DisablingMotionDuringExitSettlesAndClearsWithoutWaitingForAnotherFrame()
    {
        using var preference = new IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        using var surface = await Surface.CreateAsync(animationsEnabled: null);
        var page = new Border();
        await surface.ShowAsync(page);
        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        var motion = surface.Overlay.TransitionTask;
        Assert.False(motion.IsCompleted);
        MotionPreferences.AnimationsEnabled = false;
        Assert.True(motion.IsCompletedSuccessfully);
        Assert.False(surface.Overlay.IsVisible);
        await exit.WaitAsync(TimeSpan.FromSeconds(3));
        surface.AssertClosed(page);
        LateTick(surface.Overlay);
        surface.AssertClosed(page);
    }

    [AvaloniaFact]
    public async Task DisablingMotionDuringEntryCannotLetALateTickRestoreTheOldFrame()
    {
        using var preference = new IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        using var surface = await Surface.CreateAsync(animationsEnabled: null);
        var page = new Border();
        ShellPage.ShowImmersive(surface.Overlay, surface.Host, page);
        var entry = surface.Overlay.TransitionTask;
        Assert.False(entry.IsCompleted);
        MotionPreferences.AnimationsEnabled = false;
        Assert.True(entry.IsCompletedSuccessfully);
        LateTick(surface.Overlay);
        Assert.Equal(1, surface.Overlay.Opacity);
        Assert.Equal(0, Assert.IsType<TranslateTransform>(surface.Overlay.RenderTransform).Y);
        Assert.True(surface.Overlay.IsVisible);
        Assert.True(surface.Overlay.IsHitTestVisible);
        Assert.Same(page, surface.Host.Content);
    }

    [AvaloniaFact]
    public async Task ReopeningBeforeADisabledExitContinuationRunsKeepsTheNewPage()
    {
        using var preference = new IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        using var surface = await Surface.CreateAsync(animationsEnabled: null);
        await surface.ShowAsync(new Border());
        var oldExit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        MotionPreferences.AnimationsEnabled = false;
        MotionPreferences.AnimationsEnabled = true;
        var reopened = new Border();
        ShellPage.ShowImmersive(surface.Overlay, surface.Host, reopened);

        await oldExit.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Same(reopened, surface.Host.Content);
        Assert.True(surface.Overlay.IsExpanded);
        Assert.True(surface.Overlay.IsVisible);
        await surface.Overlay.TransitionTask.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [AvaloniaFact]
    public async Task DisablingTheRevealOverrideSettlesItsCurrentMotionImmediately()
    {
        using var surface = await Surface.CreateAsync();
        ShellPage.ShowImmersive(surface.Overlay, surface.Host, new Border());
        var entry = surface.Overlay.TransitionTask;
        surface.Overlay.AnimationsEnabledOverride = false;
        Assert.True(entry.IsCompletedSuccessfully);
        LateTick(surface.Overlay);
        Assert.Equal(1, surface.Overlay.Opacity);
        Assert.True(surface.Overlay.IsVisible);
        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        Assert.True(exit.IsCompletedSuccessfully);
        surface.AssertClosed();
    }

    [AvaloniaFact]
    public async Task DetachingDuringExitCompletesAndReleasesTheRetainedPage()
    {
        using var surface = await Surface.CreateAsync();
        var page = new Border();
        await surface.ShowAsync(page);
        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        surface.Window.Content = null;
        await exit.WaitAsync(TimeSpan.FromSeconds(3));
        surface.AssertClosed(page);
        LateTick(surface.Overlay);
        surface.AssertClosed(page);
    }

    [AvaloniaFact]
    public async Task CachedFullPlayBackdropInheritsParentOpacityInActualRenderedPixels()
    {
        using var preference = new IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var scene = await BackdropSurface.CreateAsync();
        var surface = scene.Surface;
        var samples = new List<(double Opacity, SkiaSharp.SKColor Pixel)>();
        foreach (var opacity in new[] { 1d, .5, .1, 0 })
        {
            surface.Overlay.Opacity = opacity;
            var pixel = CapturePixel(surface, $"backdrop-parent-alpha-{opacity:0.0}");
            samples.Add((opacity, pixel));
            output.WriteLine($"parent-opacity={opacity:F3}, cached={scene.Backdrop.HasCachedFrame}, RGB=({pixel.Red},{pixel.Green},{pixel.Blue})");
        }
        WriteEvidence("backdrop-parent-opacity.csv", "opacity,r,g,b\n" + string.Join("\n",
            samples.Select(sample => FormattableString.Invariant($"{sample.Opacity:F3},{sample.Pixel.Red},{sample.Pixel.Green},{sample.Pixel.Blue}"))));

        // A fallback rectangle would pass this test even while lease.SkCanvas.DrawImage
        // ignores CurrentOpacity. Require the actual loaded/cached custom draw path.
        Assert.True(scene.Backdrop.IsArtworkLoaded);
        Assert.True(scene.Backdrop.HasCachedFrame);
        Assert.True(samples[0].Pixel.Red + samples[0].Pixel.Green + samples[0].Pixel.Blue > 40);
        foreach (var (opacity, pixel) in samples.Skip(1)) AssertPixelScales(samples[0].Pixel, pixel, opacity);
    }

    [AvaloniaFact]
    public async Task CachedFullPlayBackdropFadesThroughTheWholeExitBeforeVisibilityChanges()
    {
        using var preference = new IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var scene = await BackdropSurface.CreateAsync();
        var surface = scene.Surface;
        surface.Overlay.AnimationsEnabledOverride = true;
        var frames = new ManualFrames(surface.Overlay);
        var baseline = CapturePixel(surface, "backdrop-exit-open");
        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        var samples = new List<(double Time, double Opacity, SkiaSharp.SKColor Pixel)>();
        frames.Tick(0);
        for (var elapsed = 0; elapsed <= 280; elapsed += 10)
        {
            if (elapsed > 0) frames.Tick(10);
            if (elapsed is not (0 or 50 or 100 or 140 or 200 or 240 or 260 or 270 or 280)) continue;
            var pixel = CapturePixel(surface, $"backdrop-exit-{elapsed:000}ms");
            var opacity = surface.Overlay.Opacity;
            samples.Add((elapsed, opacity, pixel));
            output.WriteLine($"exit-ms={elapsed}, opacity={opacity:F5}, visible={surface.Overlay.IsVisible}, RGB=({pixel.Red},{pixel.Green},{pixel.Blue})");
            if (elapsed < 280)
            {
                Assert.True(surface.Overlay.IsVisible);
                Assert.Same(scene.Backdrop, surface.Host.Content);
                Assert.False(exit.IsCompleted);
            }
        }
        WriteEvidence("backdrop-exit-pixels.csv", "ms,opacity,r,g,b\n" + string.Join("\n",
            samples.Select(sample => FormattableString.Invariant($"{sample.Time:F0},{sample.Opacity:F5},{sample.Pixel.Red},{sample.Pixel.Green},{sample.Pixel.Blue}"))));
        foreach (var sample in samples) AssertPixelScales(baseline, sample.Pixel, sample.Opacity, tolerance: 6);
        Assert.InRange(samples.Single(sample => sample.Time == 100).Opacity, .70, .72);
        Assert.InRange(samples.Single(sample => sample.Time == 140).Opacity, .499, .501);
        Assert.InRange(samples.Single(sample => sample.Time == 240).Opacity, .05, .06);
        Assert.InRange(samples.Single(sample => sample.Time == 270).Pixel.Red, (byte)0, (byte)4);
        await exit.WaitAsync(TimeSpan.FromSeconds(3));
        surface.AssertClosed(scene.Backdrop);
    }

    [AvaloniaFact]
    public async Task ALongFrameGapCannotConsumeTheExitWithoutIntermediateRenderedFrames()
    {
        using var surface = await FullPlayTransitionRegressionTests.Surface.CreateAsync(animationsEnabled: false);
        var page = new Border { Background = Brushes.White };
        await surface.ShowAsync(page);
        surface.Overlay.AnimationsEnabledOverride = true;
        var frames = new ManualFrames(surface.Overlay);
        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        frames.Tick(0);
        frames.Tick(1000);
        Assert.True(surface.Overlay.IsVisible);
        Assert.False(exit.IsCompleted);
        Assert.InRange(surface.Overlay.Opacity, .95, .97);
        surface.Render();
        while (!surface.Overlay.TransitionTask.IsCompleted) frames.Tick(20);
        await exit.WaitAsync(TimeSpan.FromSeconds(3));
        surface.AssertClosed(page);
    }

    [AvaloniaFact]
    public async Task OldAnimationFrameCallbacksCannotAdvanceAReopenedReveal()
    {
        using var surface = await FullPlayTransitionRegressionTests.Surface.CreateAsync(animationsEnabled: false);
        await surface.ShowAsync(new Border());
        surface.Overlay.AnimationsEnabledOverride = true;
        var frames = new ManualFrames(surface.Overlay);
        var exit = ShellPage.HideFullPlayAsync(surface.Overlay, surface.Host);
        frames.Tick(0);
        frames.Tick(30);
        var opacity = surface.Overlay.Opacity;
        ShellPage.ShowImmersive(surface.Overlay, surface.Host, surface.Host.Content!);
        // The next tick delivers both the queued old exit callback and the first
        // callback of the new entry. Neither may jump away from the retained frame.
        frames.Tick(1000);
        Assert.Equal(opacity, surface.Overlay.Opacity);
        Assert.True(surface.Overlay.IsVisible);
        await exit.WaitAsync(TimeSpan.FromSeconds(3));
        surface.Overlay.AnimationsEnabledOverride = false;
    }

    private SkiaSharp.SKColor CapturePixel(Surface surface, string name)
    {
        surface.Render();
        using var frame = surface.Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } outputDirectory)
        {
            Directory.CreateDirectory(outputDirectory);
            File.WriteAllBytes(Path.Combine(outputDirectory, name + ".png"), encoded.ToArray());
        }
        encoded.Position = 0;
        using var bitmap = SkiaSharp.SKBitmap.Decode(encoded);
        return bitmap.GetPixel(100, 80);
    }

    private static void AssertPixelScales(SkiaSharp.SKColor opaque, SkiaSharp.SKColor actual, double opacity, int tolerance = 3)
    {
        Assert.True(Math.Abs(actual.Red - opaque.Red * opacity) <= tolerance,
            $"Red at alpha {opacity:F4}: opaque {opaque.Red}, expected {opaque.Red * opacity:F2}, actual {actual.Red}. Custom Skia drawing must apply lease.CurrentOpacity.");
        Assert.True(Math.Abs(actual.Green - opaque.Green * opacity) <= tolerance,
            $"Green at alpha {opacity:F4}: opaque {opaque.Green}, expected {opaque.Green * opacity:F2}, actual {actual.Green}.");
        Assert.True(Math.Abs(actual.Blue - opaque.Blue * opacity) <= tolerance,
            $"Blue at alpha {opacity:F4}: opaque {opaque.Blue}, expected {opaque.Blue * opacity:F2}, actual {actual.Blue}.");
    }

    private static void WriteEvidence(string name, string contents)
    {
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, name), contents);
    }

    private sealed class ManualFrames
    {
        private readonly Queue<Action<TimeSpan>> _callbacks = new();
        private double _milliseconds;
        internal ManualFrames(AnimatedReveal reveal) => reveal.AnimationFrameSchedulerOverride = _callbacks.Enqueue;
        internal void Tick(double milliseconds)
        {
            _milliseconds += milliseconds;
            var pending = _callbacks.Count;
            Assert.True(pending > 0, "The reveal must request its next animation frame.");
            while (pending-- > 0) _callbacks.Dequeue()(TimeSpan.FromMilliseconds(_milliseconds));
        }
    }

    private sealed class BackdropSurface : IDisposable
    {
        private readonly string _cover;
        internal Surface Surface { get; }
        internal FullPlayBackdrop Backdrop { get; }
        private BackdropSurface(Surface surface, FullPlayBackdrop backdrop, string cover)
        {
            Surface = surface;
            Backdrop = backdrop;
            _cover = cover;
        }
        internal static async Task<BackdropSurface> CreateAsync()
        {
            var cover = Path.Combine(Path.GetTempPath(), "prismwave-transition-cover-" + Guid.NewGuid().ToString("N") + ".png");
            using (var bitmap = new SkiaSharp.SKBitmap(64, 64))
            {
                bitmap.Erase(SkiaSharp.SKColors.Coral);
                using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                using var file = File.Create(cover);
                data.SaveTo(file);
            }
            Surface? surface = null;
            try
            {
                surface = await FullPlayTransitionRegressionTests.Surface.CreateAsync(animationsEnabled: false);
                var backdrop = new FullPlayBackdrop { SourcePath = cover };
                await surface.ShowAsync(backdrop);
                for (var attempt = 0; attempt < 150 &&
                     (!backdrop.IsArtworkLoaded || !backdrop.HasCachedFrame || backdrop.PendingFrameCount != 0); attempt++)
                {
                    await Task.Delay(20);
                    surface.Render();
                }
                Assert.True(backdrop.IsArtworkLoaded);
                Assert.True(backdrop.HasCachedFrame);
                Assert.Equal(0, backdrop.PendingFrameCount);
                surface.Render();
                return new BackdropSurface(surface, backdrop, cover);
            }
            catch
            {
                surface?.Dispose();
                File.Delete(cover);
                throw;
            }
        }
        public void Dispose()
        {
            Surface.Dispose();
            File.Delete(_cover);
        }
    }

    private static int MotionRevision(AnimatedReveal reveal) =>
        (int)typeof(AnimatedReveal).GetField("_motionRevision", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(reveal)!;

    private static void Advance(AnimatedReveal reveal, double milliseconds, int revision) =>
        typeof(AnimatedReveal).GetMethod("AdvanceFrame", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(reveal, [TimeSpan.FromMilliseconds(milliseconds), revision]);

    private static void LateTick(AnimatedReveal reveal) => Advance(reveal, 10_000, MotionRevision(reveal));

    private sealed class IsolatedMotionPreference : IDisposable
    {
        private readonly PageMotionMode _original = MotionPreferences.Mode;
        private readonly string? _oldOverride = MotionPreferences.PersistencePathOverride;
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "PrismWave-fullplay-" + Guid.NewGuid().ToString("N"));

        internal IsolatedMotionPreference() =>
            MotionPreferences.PersistencePathOverride = Path.Combine(_directory, "motion.json");

        public void Dispose()
        {
            MotionPreferences.Mode = _original;
            MotionPreferences.PersistencePathOverride = _oldOverride;
            var file = Path.Combine(_directory, "motion.json");
            if (File.Exists(file)) File.Delete(file);
            if (Directory.Exists(_directory)) Directory.Delete(_directory);
        }
    }

    private sealed class Surface : IDisposable
    {
        internal PageTransitionHost Host { get; }
        internal AnimatedReveal Overlay { get; }
        internal Window Window { get; }

        private Surface(bool? animationsEnabled)
        {
            Host = new PageTransitionHost { AnimationsEnabledOverride = animationsEnabled };
            Overlay = new AnimatedReveal
            {
                AnimationsEnabledOverride = animationsEnabled, ClosedOffsetY = 10,
                ExitDuration = TimeSpan.FromMilliseconds(280), Child = Host
            };
            Window = new Window
            {
                Width = 200, Height = 160, Background = Brushes.Black, Content = Overlay
            };
            Window.Show();
        }

        internal static async Task<Surface> CreateAsync(bool? animationsEnabled = true)
        {
            var surface = new Surface(animationsEnabled);
            try
            {
                await Task.Delay(30);
                surface.Render();
                return surface;
            }
            catch
            {
                surface.Dispose();
                throw;
            }
        }

        internal async Task ShowAsync(Control page)
        {
            ShellPage.ShowImmersive(Overlay, Host, page);
            await Overlay.TransitionTask.WaitAsync(TimeSpan.FromSeconds(3));
            Render();
            Assert.True(Host.IsLoaded);
        }

        internal void Render()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        internal void AssertClosed(params Control[] pages)
        {
            Assert.False(Overlay.IsExpanded);
            Assert.False(Overlay.IsVisible);
            Assert.False(Overlay.IsHitTestVisible);
            Assert.Equal(0, Overlay.Opacity);
            Assert.Equal(10, Assert.IsType<TranslateTransform>(Overlay.RenderTransform).Y);
            Assert.Null(Host.Content);
            Assert.Empty(Host.Children);
            foreach (var page in pages) Assert.Null(page.Parent);
        }

        public void Dispose() => Window.Close();
    }
}
