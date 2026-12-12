using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Lyrics;
using PrismWave.Avalonia.Controls.Media;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using Xunit;
using Xunit.Abstractions;

namespace PrismWave.Avalonia.Tests;

public sealed class MemoryFootprintTests(ITestOutputHelper output)
{
    private static object? Field(object? instance, Type type, string name) => type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)!.GetValue(instance);
    private static Bitmap Pixel(int size = 2) => new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
    private static void ResetCache()
    {
        ((System.Collections.IDictionary)Field(null, typeof(CoverBitmapCache), "Map")!).Clear();
        var lru = Field(null, typeof(CoverBitmapCache), "Lru")!;
        lru.GetType().GetMethod("Clear")!.Invoke(lru, null);
        typeof(CoverBitmapCache).GetField("_bytes", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, 0L);
    }

    [AvaloniaFact]
    public void CoverCacheRetainsAtMost32MiBAnd512EntriesWithoutDisposingVisibleImages()
    {
        ResetCache();
        try
        {
            var visible = Pixel(512);
            CoverBitmapCache.Put("visible", 512, visible);
            for (var i = 0; i < 95; i++) CoverBitmapCache.Put("memory-" + i, 512, Pixel(512));
            var bytes = (long)Field(null, typeof(CoverBitmapCache), "_bytes")!;
            output.WriteLine($"cover-cache-retained-bytes={bytes}");
            using var encoded = new MemoryStream();
            visible.Save(encoded); // Eviction must not dispose an image still displayed elsewhere.
            Assert.True(encoded.Length > 0);
            Assert.True(bytes <= 32L * 1024 * 1024, $"Retained {bytes} bytes");
            ResetCache();
            for (var i = 0; i < 1000; i++) CoverBitmapCache.Put("tiny-" + i, 128, Pixel());
            var count = ((System.Collections.IDictionary)Field(null, typeof(CoverBitmapCache), "Map")!).Count;
            output.WriteLine($"cover-cache-tiny-entry-count={count}");
            Assert.InRange(count, 1, 512);
            Assert.True(CoverBitmapCache.TryGet("tiny-999", 128, out _));
        }
        finally { ResetCache(); }
    }

    [AvaloniaFact]
    public async Task CoverLoadWorkersBoundPeakConcurrencyAndCacheHitsStillBypassQueue()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0; var peak = 0;
        async Task<Bitmap?> Load()
        {
            var current = Interlocked.Increment(ref active);
            int previous;
            do { previous = Volatile.Read(ref peak); } while (current > previous && Interlocked.CompareExchange(ref peak, current, previous) != previous);
            try { await release.Task; return Pixel(); }
            finally { Interlocked.Decrement(ref active); }
        }
        var key = Guid.NewGuid().ToString();
        var requests = Enumerable.Range(0, 24).Select(i => CoverBitmapCache.GetOrLoadAsync(key + i, 128, Load)).ToArray();
        await Task.Delay(150);
        var observed = peak;
        CoverBitmapCache.Put(key + "cached", 128, Pixel());
        var hit = CoverBitmapCache.GetOrLoadAsync(key + "cached", 128, () => throw new Exception("Cache hit must not load"));
        Assert.True(hit.IsCompletedSuccessfully);
        release.SetResult();
        await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(10));
        output.WriteLine($"peak-cover-load-workers={observed}");
        Assert.InRange(observed, 1, 4);
    }

    [AvaloniaFact]
    public async Task RecycledConsumersSkipQueuedLoadsButDoNotCancelOtherConsumers()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = 0;
        async Task<Bitmap?> Block()
        {
            if (Interlocked.Increment(ref running) == 4) started.TrySetResult();
            await release.Task;
            return Pixel();
        }
        var prefix = Guid.NewGuid().ToString();
        var blockers = Enumerable.Range(0, 4).Select(i => CoverBitmapCache.GetOrLoadAsync(prefix + i, 128, Block)).ToArray();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var abandonedLoads = 0;
            using var abandoned = new CancellationTokenSource();
            var discarded = CoverBitmapCache.GetOrLoadAsync(prefix + "abandoned", 128, () => { abandonedLoads++; return Task.FromResult<Bitmap?>(Pixel()); }, abandoned.Token);
            abandoned.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => discarded);
            // A new request with the same source must not inherit the abandoned generation.
            var replacement = CoverBitmapCache.GetOrLoadAsync(prefix + "abandoned", 128, () => Task.FromResult<Bitmap?>(Pixel()));
            using var first = new CancellationTokenSource();
            using var second = new CancellationTokenSource();
            var sharedLoads = 0;
            Task<Bitmap?> Shared() { sharedLoads++; return Task.FromResult<Bitmap?>(Pixel()); }
            var cancelled = CoverBitmapCache.GetOrLoadAsync(prefix + "shared", 128, Shared, first.Token);
            var retained = CoverBitmapCache.GetOrLoadAsync(prefix + "shared", 128, Shared, second.Token);
            first.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            release.SetResult();
            await Task.WhenAll(blockers).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(await replacement.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.NotNull(await retained.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(0, abandonedLoads);
            Assert.Equal(1, sharedLoads);
        }
        finally { release.TrySetResult(); await Task.WhenAll(blockers).WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [AvaloniaFact]
    public async Task UnattachedControlsDoNotStartUncachedDecodesAndAttachStillLoads()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        using (var image = Pixel()) image.Save(path);
        var control = new StableCoverImage { SourcePath = path, DecodeMaxEdge = 128 };
        var window = new Window { Content = control };
        try
        {
            await Task.Delay(100);
            Assert.False(CoverBitmapCache.TryGet(path, 128, out _));
            window.Show();
            for (var i = 0; i < 200 && (control.Children.Count != 1 || ((Image)control.Children[0]).Source is null); i++)
                await Task.Delay(10);
            Assert.NotNull(((Image)Assert.Single(control.Children)).Source);
        }
        finally { window.Close(); File.Delete(path); }
    }

    [AvaloniaFact]
    public void LazyLyricsHighlightRendersIdenticallyToEagerLayoutAndRebuildsAfterHiding()
    {
        global::Avalonia.Media.FormattedText Text(global::Avalonia.Media.IBrush brush) => new("中文 lyrics with wrapping and karaoke", System.Globalization.CultureInfo.InvariantCulture,
            global::Avalonia.Media.FlowDirection.LeftToRight, new global::Avalonia.Media.Typeface("Segoe UI"), 30, brush) { MaxTextWidth = 350 };
        var eager = new LyricsLinePresenter();
        eager.SetContent(Text(global::Avalonia.Media.Brushes.Gray), Text(global::Avalonia.Media.Brushes.White), 100, "中文 lyrics with wrapping and karaoke");
        var lazy = new LyricsLinePresenter();
        var lazySetter = typeof(LyricsLinePresenter).GetMethod("SetContent", BindingFlags.Instance | BindingFlags.NonPublic,
            null, new[] { typeof(global::Avalonia.Media.FormattedText), typeof(Func<global::Avalonia.Media.FormattedText>), typeof(double), typeof(string) }, null)!;
        lazySetter.Invoke(lazy, new object[] { Text(global::Avalonia.Media.Brushes.Gray), (Func<global::Avalonia.Media.FormattedText>)(() => Text(global::Avalonia.Media.Brushes.White)), 100d, "中文 lyrics with wrapping and karaoke" });
        var window = new Window { Width = 400, Height = 130, Background = global::Avalonia.Media.Brushes.Black };
        byte[] Capture(LyricsLinePresenter line)
        {
            window.Content = line;
            line.ApplyState(0, 1, 1, 0, .45, 1);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            using var encoded = new MemoryStream(); frame.Save(encoded);
            using var pixels = SkiaSharp.SKBitmap.Decode(encoded.ToArray());
            return pixels.Bytes;
        }
        try
        {
            window.Show();
            var expected = Capture(eager);
            Assert.Equal(expected, Capture(lazy));
            Assert.NotNull(Field(lazy, typeof(LyricsLinePresenter), "_highlightText"));
            lazy.IsVisible = false;
            Assert.Null(Field(lazy, typeof(LyricsLinePresenter), "_highlightText"));
            lazy.IsVisible = true;
            Assert.Equal(expected, Capture(lazy));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void LyricsHighlightLayoutsAreLazyAndDetachedStageReleasesTextLayouts()
    {
        var lyrics = Enumerable.Range(0, 600).Select(i => new LyricLineModel(i * 3, "00:00", $"第 {i} 行 Long lyrics for layout memory measurement")).ToArray();
        var stage = new LyricsStage { InactiveLineBlurEnabled = false };
        var window = new Window { Width = 720, Height = 720, Content = stage };
        try
        {
            window.Show();
            var retainedBefore = GC.GetTotalMemory(forceFullCollection: true);
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            stage.SetLyrics(lyrics, 1);
            stage.UpdatePlaybackSample(0, false, LyricsPositionUpdateKind.TrackChanged);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs();
            var presenters = stage.Children.OfType<LyricsLinePresenter>().ToArray();
            Assert.Equal(600, presenters.Length);
            var baseCount = presenters.Count(p => Field(p, typeof(LyricsLinePresenter), "_baseText") is not null);
            var highlightCount = presenters.Count(p => Field(p, typeof(LyricsLinePresenter), "_highlightText") is not null);
            output.WriteLine($"lyrics-base-layouts={baseCount}, lyrics-highlight-layouts={highlightCount}");
            output.WriteLine($"lyrics-layout-allocated-bytes={GC.GetAllocatedBytesForCurrentThread() - allocatedBefore}");
            output.WriteLine($"lyrics-layout-retained-managed-delta={GC.GetTotalMemory(forceFullCollection: true) - retainedBefore}");
            Assert.InRange(highlightCount, 0, 2);
            window.Content = null;
            Assert.All(presenters, p => Assert.Null(Field(p, typeof(LyricsLinePresenter), "_baseText")));
            window.Content = stage;
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.All(stage.Children.OfType<LyricsLinePresenter>(), p => Assert.NotNull(Field(p, typeof(LyricsLinePresenter), "_baseText")));
        }
        finally { window.Close(); }
    }
}
