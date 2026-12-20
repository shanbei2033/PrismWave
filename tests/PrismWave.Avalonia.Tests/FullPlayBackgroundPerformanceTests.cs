using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;
using SkiaSharp;
using Xunit;
using Colors = Avalonia.Media.Colors;

namespace PrismWave.Avalonia.Tests;

public sealed class FullPlayBackgroundPerformanceTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [AvaloniaFact]
    public void ColorFieldFrameGenerationRecordsSteadyStateAndCoverTransitionCost()
    {
        var pixels = new System.Numerics.Vector3[96 * 96];
        for (var y = 0; y < 96; y++)
        for (var x = 0; x < 96; x++)
        {
            pixels[y * 96 + x] = new System.Numerics.Vector3(x / 95f, y / 95f, (x + y) / 190f);
        }
        var artwork = new FullPlayBackdropArtwork(pixels, new PixelSize(96, 96));
        var palette = new[] { Colors.Coral, Colors.CornflowerBlue, Colors.Gold, Colors.Indigo, Colors.Teal, Colors.Salmon };
        foreach (var transition in new[] { 1d, .5 })
        {
            var bounds = new Rect(0, 0, 1440, 900);
            for (var i = 0; i < 8; i++)
                using (FullPlayColorField.CreateFrame(bounds, artwork, artwork, palette, palette, transition, i / 60d)) { }
            var timings = new List<double>();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 60; i++)
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                using var frame = FullPlayColorField.CreateFrame(bounds, artwork, artwork, palette, palette, transition, i / 60d);
                timings.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            timings.Sort();
            output.WriteLine($"transition={transition:F1}, median={timings[30]:F3}ms, p95={timings[56]:F3}ms, allocation={allocated / 60}B/frame");
            if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                File.WriteAllText(Path.Combine(evidence, $"frame-generation-{transition:F1}.csv"),
                    "ms\n" + string.Join("\n", timings.Select(value => value.ToString("F4", System.Globalization.CultureInfo.InvariantCulture))));
            }
            Assert.All(timings, value => Assert.True(double.IsFinite(value)));
        }
    }


    [AvaloniaFact]
    public async Task WindowFramesDriveHighRefreshUpdatesAndStaleCallbacksCannotRestartAnimation()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prismwave-frame-pacing-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var originalMode = MotionPreferences.Mode;
        var originalPath = MotionPreferences.PersistencePathOverride;
        MotionPreferences.PersistencePathOverride = Path.Combine(folder, "motion.json");
        MotionPreferences.AnimationsEnabled = false;
        var path = Path.Combine(folder, "cover.png");
        using (var cover = new SKBitmap(64, 64))
        {
            cover.Erase(SKColors.Coral);
            using var data = cover.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(path);
            data.SaveTo(file);
        }
        var callbacks = new Queue<Action<TimeSpan>>();
        var backdrop = new FullPlayBackdrop { SourcePath = path, AnimationFrameSchedulerOverride = callbacks.Enqueue };
        var host = new Border { Child = backdrop };
        var window = new Window { Width = 1440, Height = 900, Content = host };
        window.Show();
        try
        {
            await Until(window, () => backdrop.HasCachedFrame && backdrop.PendingFrameCount == 0);
            Assert.Empty(callbacks);
            MotionPreferences.AnimationsEnabled = true;
            await Until(window, () => backdrop.PendingFrameCount == 0);
            // Steady-state ambient flow paces to VSync-aligned ~30 Hz intervals instead of
            // invalidating the entire FullPlay window at 120-180 Hz for sub-1-bit color deltas.
            var steadyBefore = backdrop.FramesBuilt;
            for (var i = 0; i < 8; i++)
            {
                Assert.Single(callbacks);
                callbacks.Dequeue()(TimeSpan.FromSeconds(i / 120d));
                await Until(window, () => backdrop.PendingFrameCount == 0);
                Assert.Single(callbacks);
            }
            Assert.Equal(2, backdrop.FramesBuilt - steadyBefore);
            Assert.False(backdrop.LastFrameBuiltOnUiThread);

            // Cover crossfades must still run unthrottled at full 120 Hz display refresh rate.
            var secondPath = Path.Combine(folder, "cover2.png");
            using (var cover2 = new SKBitmap(64, 64))
            {
                cover2.Erase(SKColors.CornflowerBlue);
                using var data = cover2.Encode(SKEncodedImageFormat.Png, 100);
                using var file = File.Create(secondPath);
                data.SaveTo(file);
            }
            backdrop.SourcePath = secondPath;
            await Until(window, () => backdrop.HasCachedFrame && backdrop.PendingFrameCount == 0);
            for (var i = 0; i < 4; i++)
            {
                Assert.Single(callbacks);
                var before = backdrop.FramesBuilt;
                callbacks.Dequeue()(TimeSpan.FromSeconds((8 + i) / 120d));
                await Until(window, () => backdrop.FramesBuilt > before && backdrop.PendingFrameCount == 0);
                Assert.False(backdrop.LastFrameBuiltOnUiThread);
                Assert.Single(callbacks);
            }
            var oldCallback = callbacks.Dequeue();
            host.IsVisible = false;
            Assert.False(backdrop.IsAnimationRunning);
            host.IsVisible = true;
            Assert.True(backdrop.IsAnimationRunning);
            await Until(window, () => backdrop.PendingFrameCount == 0);
            var visibleFrames = backdrop.FramesBuilt;
            oldCallback(TimeSpan.FromSeconds(1));
            Assert.Equal(visibleFrames, backdrop.FramesBuilt);
            Assert.Equal(0, backdrop.PendingFrameCount);
            Assert.Single(callbacks);
            MotionPreferences.AnimationsEnabled = false;
            var frozen = backdrop.FramesBuilt;
            callbacks.Dequeue()(TimeSpan.FromSeconds(2));
            Assert.Empty(callbacks);
            Assert.False(backdrop.IsAnimationRunning);
            Assert.Equal(frozen, backdrop.FramesBuilt);
            host.Child = null;
            Assert.False(backdrop.HasCachedFrame);
        }
        finally
        {
            window.Close();
            MotionPreferences.Mode = originalMode;
            MotionPreferences.PersistencePathOverride = originalPath;
            Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public async Task FramesBuildOffUiThreadAndStaticRedrawsReuseTheCachedFrame()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prismwave-frame-cache-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var mode = MotionPreferences.Mode;
        var persistence = MotionPreferences.PersistencePathOverride;
        MotionPreferences.PersistencePathOverride = Path.Combine(folder, "motion.json");
        var path = Path.Combine(folder, "cover.png");
        using (var cover = new SKBitmap(96, 96))
        {
            cover.Erase(SKColors.Coral);
            using var data = cover.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(path);
            data.SaveTo(file);
        }
        MotionPreferences.AnimationsEnabled = false;
        var backdrop = new FullPlayBackdrop { SourcePath = path };
        var host = new Border { Child = backdrop };
        var window = new Window { Width = 1440, Height = 900, Content = host };
        window.Show();
        try
        {
            await Until(window, () => backdrop.HasCachedFrame && backdrop.PendingFrameCount == 0);
            Assert.False(backdrop.LastFrameBuiltOnUiThread);
            Assert.False(backdrop.IsAnimationRunning);
            var frames = backdrop.FramesBuilt;
            for (var i = 0; i < 30; i++)
            {
                backdrop.InvalidateVisual();
                Render(window);
            }
            Assert.Equal(frames, backdrop.FramesBuilt);
            Assert.Equal(0, backdrop.PendingFrameCount);
            MotionPreferences.AnimationsEnabled = true;
            await Until(window, () => backdrop.FramesBuilt > frames);
            Assert.False(backdrop.LastFrameBuiltOnUiThread);
            Assert.InRange(backdrop.PendingFrameCount, 0, 1);
            MotionPreferences.AnimationsEnabled = false;
            var frozenFrames = backdrop.FramesBuilt;
            // Reproduce a back-pressure callback queued before the motion switch changed.
            var lateRequest = (Action)Delegate.CreateDelegate(typeof(Action), backdrop,
                typeof(FullPlayBackdrop).GetMethod("RequestFrame",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!);
            Dispatcher.UIThread.Post(lateRequest, DispatcherPriority.Background);
            Render(window);
            await Until(window, () => backdrop.PendingFrameCount == 0);
            await Task.Delay(80);
            Render(window);
            Assert.Equal(frozenFrames, backdrop.FramesBuilt);
            MotionPreferences.AnimationsEnabled = true;
            host.IsVisible = false;
            await Until(window, () => backdrop.PendingFrameCount == 0);
            var hiddenFrames = backdrop.FramesBuilt;
            await Task.Delay(80);
            Render(window);
            Assert.Equal(hiddenFrames, backdrop.FramesBuilt);
            host.IsVisible = true;
            await Until(window, () => backdrop.FramesBuilt > hiddenFrames);
            host.Child = null;
            await Until(window, () => backdrop.PendingFrameCount == 0);
            Assert.False(backdrop.HasCachedFrame);
            Assert.False(backdrop.IsAnimationRunning);
        }
        finally
        {
            window.Close();
            MotionPreferences.Mode = mode;
            MotionPreferences.PersistencePathOverride = persistence;
            Directory.Delete(folder, true);
        }
    }

    [AvaloniaFact]
    public async Task RapidSourceAndSizeChangesDiscardStaleFrames()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prismwave-stale-frame-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "cover.png");
        using (var bitmap = new SKBitmap(64, 64))
        {
            bitmap.Erase(SKColors.CornflowerBlue);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(path);
            data.SaveTo(file);
        }
        var background = new FullPlayBackdrop { SourcePath = path };
        var window = new Window { Width = 480, Height = 300, Content = background };
        window.Show();
        try
        {
            await Until(window, () => background.HasCachedFrame);
            for (var i = 0; i < 8; i++)
            {
                window.Width = 480 + i * 20;
                background.SourcePath = i % 2 == 0 ? null : path;
                Render(window);
                Assert.InRange(background.PendingFrameCount, 0, 1);
            }
            background.SourcePath = null;
            await Until(window, () => background.PendingFrameCount == 0);
            Assert.False(background.IsArtworkLoaded);
            Assert.False(background.HasCachedFrame);
            Assert.False(background.IsAnimationRunning);
        }
        finally { window.Close(); Directory.Delete(folder, true); }
    }

    private static async Task Until(Window window, Func<bool> ready)
    {
        for (var i = 0; i < 150 && !ready(); i++)
        {
            await Task.Delay(10);
            Render(window);
        }
        Assert.True(ready());
    }

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
