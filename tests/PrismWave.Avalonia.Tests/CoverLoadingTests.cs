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
