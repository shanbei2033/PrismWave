using System.Net;
using PrismWave.Avalonia.Controls.Media;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class RemoteCoverStoreTests : IDisposable
{
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "prismwave-artwork-tests", Guid.NewGuid().ToString("N"));
    private static readonly Uri Cover = new("https://covers.test/album.png");

    [Theory]
    [InlineData("https://api.deezer.com/album/1/image", "https://api.deezer.com/album/1/image?size=xl")]
    [InlineData("https://api.deezer.com/album/1/image?size=big", "https://api.deezer.com/album/1/image?size=big")]
    [InlineData("https://covers.test/image", "https://covers.test/image")]
    public void OnlyUpgradesDeezerDefaultThumbnails(string source, string expected) =>
        Assert.Equal(expected, RemoteCoverStore.Normalize(new Uri(source)).AbsoluteUri);

    [Fact]
    public async Task ConcurrentDownloadsCoalesceAndSurviveNewStoreInstance()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new Handler(async _ => { await gate.Task; return Image(); });
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);
        var tasks = Enumerable.Range(0, 32).Select(_ => store.GetAsync(Cover)).ToArray();
        gate.SetResult();
        var images = await Task.WhenAll(tasks);
        Assert.All(images, image => Assert.Equal(new byte[] { 1, 2, 3 }, image));
        Assert.Equal(1, handler.Requests);
        var reopened = new RemoteCoverStore(client, _cache);
        Assert.Equal(images[0], await reopened.GetAsync(Cover));
        Assert.Equal(1, handler.Requests);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task TransientHttpFailuresAreRetried(int status)
    {
        var attempts = 0;
        using var handler = new Handler(_ => Task.FromResult(++attempts == 1
            ? new HttpResponseMessage((HttpStatusCode)status) : Image()));
        using var client = new HttpClient(handler);
        Assert.Equal(new byte[] { 1, 2, 3 }, await new RemoteCoverStore(client, _cache).GetAsync(Cover));
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task TimeoutIsRetriedAndPermanentFailureCanBeRequestedAgain()
    {
        var attempts = 0;
        using var handler = new Handler(_ => ++attempts switch
        {
            1 => throw new TaskCanceledException("Transient timeout"),
            2 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
            _ => Task.FromResult(Image())
        });
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);
        await Assert.ThrowsAsync<HttpRequestException>(() => store.GetAsync(Cover));
        Assert.Equal(2, handler.Requests);
        Assert.Equal(new byte[] { 1, 2, 3 }, await store.GetAsync(Cover));
        Assert.Equal(3, handler.Requests);
    }

    [Fact]
    public async Task RejectsOversizedResponseBeforeReadingBody()
    {
        var content = new ByteArrayContent(new byte[] { 1 });
        content.Headers.ContentLength = 16 * 1024 * 1024 + 1;
        using var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() => new RemoteCoverStore(client, _cache).GetAsync(Cover));
        Assert.Equal(1, handler.Requests);
        Assert.False(Directory.Exists(_cache));
    }

    [Fact]
    public async Task UnwritableCacheDoesNotDiscardDownloadedImage()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_cache)!);
        await File.WriteAllTextAsync(_cache, "A file occupies the cache directory.");
        using var handler = new Handler(_ => Task.FromResult(Image()));
        using var client = new HttpClient(handler);
        Assert.Equal(new byte[] { 1, 2, 3 }, await new RemoteCoverStore(client, _cache).GetAsync(Cover));
    }

    [global::Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task CorruptDiskArtworkIsReplacedWithinTheSameLoad()
    {
        using var encoded = new MemoryStream();
        using (var bitmap = new SkiaSharp.SKBitmap(8, 8))
        {
            bitmap.Erase(SkiaSharp.SKColors.Coral);
            using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            png.SaveTo(encoded);
        }
        using var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(encoded.ToArray())
        }));
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);
        await store.GetAsync(Cover);
        var cachedFile = Assert.Single(Directory.GetFiles(_cache, "*.img"));
        await File.WriteAllTextAsync(cachedFile, "Invalid image from an interrupted cache write.");
        using var recovered = await StableCoverImage.ReadRemoteBitmapAsync(store, Cover, 64);
        Assert.Equal(8, recovered.PixelSize.Width);
        Assert.Equal(2, handler.Requests);
        using var cached = SkiaSharp.SKBitmap.Decode(await File.ReadAllBytesAsync(cachedFile));
        Assert.NotNull(cached);
        Assert.Equal(SkiaSharp.SKColors.Coral, cached.GetPixel(4, 4));
    }

    private static HttpResponseMessage Image() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) };
    public void Dispose()
    {
        if (Directory.Exists(_cache)) Directory.Delete(_cache, true);
        if (File.Exists(_cache)) File.Delete(_cache);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int _requests;
        public int Requests => _requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref _requests);
            return respond(request);
        }
    }
}
