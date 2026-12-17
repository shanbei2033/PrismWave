using System.Net;
using PrismWave.Avalonia.Controls.Media;
using PrismWave_WinUI.Infrastructure;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class RemoteCoverStoreTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "prismwave-artwork-tests", Guid.NewGuid().ToString("N"));
    private static readonly Uri Cover = new("https://covers.test/album.png");

    [Fact]
    public async Task BatchOfDownloadsWithExistingDiskCacheScansOnce()
    {
        Directory.CreateDirectory(_cache);
        for (var i = 0; i < 1000; i++) File.WriteAllBytes(Path.Combine(_cache, $"{i:X64}.img"), [1]);
        using var handler = new Handler(_ => Task.FromResult(Image()));
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);
        var before = GC.GetTotalAllocatedBytes(true);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 48; i++) await store.GetAsync(new Uri(Cover, $"{i}.png"));
        output.WriteLine($"48 downloads: {timer.Elapsed.TotalMilliseconds:F2} ms, {GC.GetTotalAllocatedBytes(true) - before} B");
        Assert.Equal(1048, Directory.GetFiles(_cache, "*.img").Length);
        Assert.Equal(1, store.DirectoryScans);
    }

    [Fact]
    public async Task ConcurrentWritesTrimOldestFirstAndLeaveRoomForMoreDownloads()
    {
        Directory.CreateDirectory(_cache);
        var oldest = Path.Combine(_cache, "oldest.img");
        var newer = Path.Combine(_cache, "newer.img");
        File.WriteAllBytes(oldest, new byte[128]);
        File.SetLastWriteTimeUtc(oldest, DateTime.UtcNow.AddDays(-2));
        File.WriteAllBytes(newer, new byte[890]);
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow.AddDays(-1));
        using var handler = new Handler(_ => Task.FromResult(Image()));
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache, cacheBudget: 1024);
        await store.GetAsync(Cover);
        Assert.True(File.Exists(oldest));
        await Task.WhenAll(Enumerable.Range(0, 24).Select(i => store.GetAsync(new Uri(Cover, $"{i}.jpg"))));
        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(newer));
        Assert.Equal(2, store.DirectoryScans);
        Assert.Equal(965, new DirectoryInfo(_cache).GetFiles("*.img").Sum(file => file.Length));
        Assert.Empty(Directory.GetFiles(_cache, "*.tmp"));
    }

    [Fact]
    public async Task InvalidatedCoverIsNotCountedTwiceWhenBudgetIsTight()
    {
        using var handler = new Handler(_ => Task.FromResult(Image()));
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache, cacheBudget: 6);
        await store.GetAsync(Cover);
        await store.GetAsync(new Uri(Cover, "second.png"));
        store.Invalidate(Cover);
        await store.GetAsync(Cover);
        Assert.Equal(2, Directory.GetFiles(_cache, "*.img").Length);
        Assert.Equal(3, handler.Requests);
    }

    private static readonly Uri AudiusCover = new(
        "https://audius-nodes.com/content/baeaaaiqsedfvdb2cjgi4q4j7srfbqeqkraanxybuuhkg64kvo6znqxwhqmr6c/1000x1000.jpg");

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
    [InlineData("404")]
    [InlineData("502")]
    [InlineData("timeout")]
    [InlineData("html")]
    [InlineData("invalid-jpeg")]
    [InlineData("truncated-png")]
    [InlineData("short-read")]
    public async Task AudiusSkipsFailedNodeAndCachesOnlyValidMirror(string failure)
    {
        var jpeg = EncodeCover(SkiaSharp.SKEncodedImageFormat.Jpeg);
        var requests = new List<Uri>();
        using var handler = new Handler(request =>
        {
            requests.Add(request.RequestUri!);
            if (requests.Count > 1) return Task.FromResult(Image(jpeg, "image/jpeg"));
            return Task.FromResult(failure switch
            {
                "404" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "502" => new HttpResponseMessage(HttpStatusCode.BadGateway),
                "timeout" => throw new TaskCanceledException("TLS handshake timed out"),
                "html" => Image("<html>unavailable</html>"u8.ToArray(), "text/html"),
                "invalid-jpeg" => Image([1, 2, 3], "image/jpeg"),
                "truncated-png" => Image(EncodeCover(SkiaSharp.SKEncodedImageFormat.Png)[..45], "image/png"),
                "short-read" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([1]) { Headers = { ContentLength = 100 } }
                },
                _ => throw new ArgumentOutOfRangeException(nameof(failure))
            });
        });
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);
        Assert.Equal(jpeg, await store.GetAsync(AudiusCover));
        Assert.Equal(AudiusArtwork.GetCandidates(AudiusCover).Take(2), requests);
        var file = Assert.Single(Directory.GetFiles(_cache, "*.img"));
        Assert.Equal(jpeg, await File.ReadAllBytesAsync(file));
        Assert.Equal(jpeg, await new RemoteCoverStore(client, _cache).GetAsync(AudiusCover));
        Assert.Equal(2, handler.Requests);
        store.Invalidate(AudiusCover);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task AudiusSharesInFlightMirrorAndAcceptsGenericImageContent()
    {
        var jpeg = EncodeCover(SkiaSharp.SKEncodedImageFormat.Jpeg);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new Handler(async request =>
        {
            if (request.RequestUri == AudiusCover) return new HttpResponseMessage(HttpStatusCode.BadGateway);
            await gate.Task;
            return Image(jpeg, "application/octet-stream");
        });
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);
        var pending = Enumerable.Range(0, 16).Select(_ => store.GetAsync(AudiusCover)).ToArray();
        gate.SetResult();
        Assert.All(await Task.WhenAll(pending), image => Assert.Equal(jpeg, image));
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task AudiusLimitsStalledNodesAndGivesEachMirrorItsOwnTimeout()
    {
        var clock = new RequestClock();
        var requests = new List<Uri>();
        using var handler = new Handler((request, token) =>
        {
            requests.Add(request.RequestUri!);
            Assert.False(token.IsCancellationRequested);
            clock.Expire();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The node timeout did not cancel the HTTP request.");
        });
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache, clock);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetAsync(AudiusCover));
        Assert.Equal(AudiusArtwork.GetCandidates(AudiusCover).Take(3), requests);
        Assert.Equal(new[] { 2.0, 4.5, 4.5 }, clock.Timeouts);
        Assert.False(Directory.Exists(_cache));
    }

    [Fact]
    public async Task AudiusMovesToSecondMirrorWhenFirstMirrorStallsAfterHeaders()
    {
        var clock = new RequestClock();
        var jpeg = EncodeCover(SkiaSharp.SKEncodedImageFormat.Jpeg);
        var attempts = 0;
        using var handler = new Handler(_ => Task.FromResult(++attempts switch
        {
            1 => new HttpResponseMessage(HttpStatusCode.BadGateway),
            2 => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledBody(clock)) },
            _ => Image(jpeg, "image/jpeg")
        }));
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache, clock);
        Assert.Equal(jpeg, await store.GetAsync(AudiusCover));
        Assert.Equal(new[] { 2.0, 4.5, 4.5 }, clock.Timeouts);
        Assert.Equal(3, handler.Requests);
    }

    [Fact]
    public async Task AudiusTriesSmallerArtworkWhenOriginalAndMirrorLackFullSize()
    {
        var jpeg = EncodeCover(SkiaSharp.SKEncodedImageFormat.Jpeg);
        using var handler = new Handler(request => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/480x480.jpg", StringComparison.Ordinal)
                ? Image(jpeg, "image/jpeg")
                : new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);
        Assert.Equal(jpeg, await store.GetAsync(AudiusCover));
        Assert.Equal(3, handler.Requests);
    }

    [Fact]
    public async Task AudiusInvalidReplicasAreNotCachedAndCanBeRequestedAgain()
    {
        var jpeg = EncodeCover(SkiaSharp.SKEncodedImageFormat.Jpeg);
        var recovered = false;
        using var handler = new Handler(_ => Task.FromResult(recovered ? Image(jpeg) : Image()));
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.GetAsync(AudiusCover));
        Assert.Equal(3, handler.Requests);
        Assert.False(Directory.Exists(_cache));
        recovered = true;
        Assert.Equal(jpeg, await store.GetAsync(AudiusCover));
        Assert.Equal(4, handler.Requests);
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
        var encoded = EncodeCover(SkiaSharp.SKEncodedImageFormat.Png);
        using var handler = new Handler(_ => Task.FromResult(Image(encoded)));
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

    private static byte[] EncodeCover(SkiaSharp.SKEncodedImageFormat format)
    {
        using var bitmap = new SkiaSharp.SKBitmap(8, 8);
        bitmap.Erase(SkiaSharp.SKColors.Coral);
        using var encoded = bitmap.Encode(format, 100);
        return encoded.ToArray();
    }

    private static HttpResponseMessage Image(byte[]? bytes = null, string? mediaType = null)
    {
        var content = new ByteArrayContent(bytes ?? [1, 2, 3]);
        if (mediaType is not null) content.Headers.ContentType = new(mediaType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    public void Dispose()
    {
        if (Directory.Exists(_cache)) Directory.Delete(_cache, true);
        if (File.Exists(_cache)) File.Delete(_cache);
    }

    private sealed class StalledBody(RequestClock clock) : MemoryStream(new byte[1])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Assert.False(cancellationToken.IsCancellationRequested);
            clock.Expire();
            Assert.True(cancellationToken.IsCancellationRequested);
            return ValueTask.FromCanceled<int>(cancellationToken);
        }
    }

    // Fire the current request deadline on demand without sleeping in the tests.
    private sealed class RequestClock : TimeProvider
    {
        private Action? _expire;
        public List<double> Timeouts { get; } = [];
        public void Expire() => _expire!.Invoke();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timeouts.Add(dueTime.TotalSeconds);
            _expire = () => callback(state);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, period);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : this((request, _) => responder(request)) { }

        private int _requests;
        public int Requests => _requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref _requests);
            return respond(request, token);
        }
    }
}
