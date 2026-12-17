using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PrismWave.Avalonia.Controls.Media;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class CoverLoadingTests
{
    [AvaloniaFact]
    public void DetachReleasesCoverAndReattachRestoresCachedImage()
    {
        var source = "https://covers.test/" + Guid.NewGuid();
        var bitmap = Pixel();
        CoverBitmapCache.Put(source, 1600, bitmap);
        var control = new StableCoverImage { SourcePath = source };
        var window = new Window { Content = control };
        try
        {
            window.Show();
            Assert.Same(bitmap, Assert.IsType<Image>(Assert.Single(control.Children)).Source);
            window.Content = null;
            Assert.Null(Assert.IsType<Image>(Assert.Single(control.Children)).Source);
            var replacement = Pixel();
            CoverBitmapCache.Put(source + "-new", 1600, replacement);
            control.SourcePath = source + "-new";
            Assert.Null(Assert.IsType<Image>(Assert.Single(control.Children)).Source);
            window.Content = control;
            Assert.Same(replacement, Assert.IsType<Image>(Assert.Single(control.Children)).Source);
            control.SourcePath = source;
            Assert.Same(bitmap, Assert.IsType<Image>(Assert.Single(control.Children)).Source);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FadeCompletionReleasesPreviousCoverWithoutAnotherSourceChange()
    {
        var source = "https://covers.test/" + Guid.NewGuid();
        var previous = Pixel();
        CoverBitmapCache.Put(source, 1600, previous);
        var control = new StableCoverImage { SourcePath = source };
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        using (var bitmap = new SKBitmap(10, 10))
        using (var data = bitmap.Encode(SKEncodedImageFormat.Png, 100))
            await File.WriteAllBytesAsync(file, data.ToArray());
        var window = new Window { Content = control };
        try
        {
            window.Show();
            control.SourcePath = file;
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Assert.IsType<Image>(control.Children[0]).Source == previous && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            var image = Assert.IsType<Image>(Assert.Single(control.Children));
            Assert.NotNull(image.Source);
            Assert.NotSame(previous, image.Source);
        }
        finally { window.Close(); File.Delete(file); }
    }

    [AvaloniaFact]
    public void UnchangedRoundedClipReusesGeometryAndUpdatesForRadiusOrSize()
    {
        var control = new StableCoverImage { CornerRadius = 12 };
        control.Measure(new Size(100, 100));
        control.Arrange(new Rect(0, 0, 100, 100));
        var clip = control.Clip;
        Assert.NotNull(clip);
        control.InvalidateArrange();
        control.Arrange(new Rect(0, 0, 100, 100));
        Assert.Same(clip, control.Clip);
        control.CornerRadius = 20;
        Assert.NotSame(clip, control.Clip);
        clip = control.Clip;
        control.Arrange(new Rect(0, 0, 120, 100));
        Assert.NotSame(clip, control.Clip);
        control.CornerRadius = 0;
        Assert.Null(control.Clip);
    }

    private static Bitmap Pixel() => new WriteableBitmap(new PixelSize(2, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

    [AvaloniaFact]
    public async Task ConcurrentRequestsShareBackgroundLoadAndRetryFailure()
    {
        var key = Guid.NewGuid().ToString();
        var release = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        var ranOnUi = true;
        Task<Bitmap?> Load()
        {
            Interlocked.Increment(ref count);
            ranOnUi = global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess();
            return release.Task;
        }
        var requests = Enumerable.Range(0, 24).Select(_ => CoverBitmapCache.GetOrLoadAsync(key, 128, Load)).ToArray();
        Assert.All(requests, request => Assert.Same(requests[0], request));
        release.SetResult(null);
        await Task.WhenAll(requests);
        Assert.Equal(1, count);
        Assert.False(ranOnUi);
        var bitmap = Pixel();
        Assert.Same(bitmap, await CoverBitmapCache.GetOrLoadAsync(key, 128, () => Task.FromResult<Bitmap?>(bitmap)));
        Assert.Same(bitmap, await CoverBitmapCache.GetOrLoadAsync(key, 128, () => throw new InvalidOperationException("Must use cache")));
    }

    [AvaloniaTheory]
    [InlineData(800, 200, 100, 100, 25)]
    [InlineData(200, 800, 100, 25, 100)]
    [InlineData(40, 20, 100, 40, 20)]
    public void DecoderBoundsLongestEdgeWithoutUpscaling(int width, int height, int maxEdge, int expectedWidth, int expectedHeight)
    {
        using var original = new SKBitmap(width, height);
        original.Erase(SKColors.DarkCyan);
        using var encoded = original.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = new MemoryStream(encoded.ToArray());
        using var decoded = StableCoverImage.DecodeBitmap(stream, maxEdge);
        Assert.Equal(new PixelSize(expectedWidth, expectedHeight), decoded.PixelSize);
        Assert.True(stream.CanRead);
    }

    [AvaloniaFact]
    public void ControlReloadsOnSizeAndCaseSensitiveSourceChanges()
    {
        var source = "https://covers.test/" + Guid.NewGuid() + "/Cover.png";
        var smaller = source.Replace("Cover.png", "cover.png");
        var first = Pixel(); var second = Pixel(); var third = Pixel();
        CoverBitmapCache.Put(source, 128, first);
        CoverBitmapCache.Put(source, 256, second);
        CoverBitmapCache.Put(smaller, 256, third);
        var control = new StableCoverImage { DecodeMaxEdge = 128, SourcePath = source };
        var image = Assert.IsType<Image>(Assert.Single(control.Children));
        Assert.Same(first, image.Source);
        control.DecodeMaxEdge = 256;
        Assert.Same(second, image.Source);
        control.SourcePath = smaller;
        Assert.Same(third, image.Source);
    }
}
