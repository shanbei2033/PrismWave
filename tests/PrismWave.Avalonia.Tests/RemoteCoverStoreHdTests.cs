using System.Net;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PrismWave.Avalonia.Controls.Media;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class RemoteCoverStoreHdTests : IDisposable
{
    private readonly string _cache = Path.Combine(
        Path.GetTempPath(),
        "prismwave-hd-cover-tests",
        Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(
        "https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/100x100bb.jpg",
        "https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/1200x1200bb.jpg")]
    [InlineData(
        "https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/1500x1500bb.jpg",
        "https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/1500x1500bb.jpg")]
    [InlineData(
        "https://p1.music.126.net/abc/cover.jpg?param=130y130",
        "https://p1.music.126.net/abc/cover.jpg")]
    [InlineData(
        "https://p1.music.126.net/abc/cover.jpg?param=130y130&auth_key=signed",
        "https://p1.music.126.net/abc/cover.jpg?param=130y130&auth_key=signed")]
    [InlineData(
        "https://y.gtimg.cn/music/photo_new/T002R300x300M000001abc.jpg",
        "https://y.gtimg.cn/music/photo_new/T002R800x800M000001abc.jpg")]
    [InlineData(
        "https://api.deezer.com/album/42/image",
        "https://api.deezer.com/album/42/image?size=xl")]
    [InlineData(
        "https://e-cdns-images.dzcdn.net/images/cover/xyz/250x250-000000-80-0-0.jpg",
        "https://e-cdns-images.dzcdn.net/images/cover/xyz/1000x1000-000000-80-0-0.jpg")]
    [InlineData(
        "https://imge.kugou.com/stdmusic/{size}/20230101/cover.jpg",
        "https://imge.kugou.com/stdmusic/480/20230101/cover.jpg")]
    [InlineData(
        "https://img4.kuwo.cn/star/albumcover/120/12/34/56.jpg",
        "https://img4.kuwo.cn/star/albumcover/500/12/34/56.jpg")]
    public void Normalize_DelegatesToArtworkUrlNormalizer(string raw, string expected)
    {
        Assert.Equal(expected, RemoteCoverStore.Normalize(new Uri(raw)).AbsoluteUri);
    }

    [Fact]
    public async Task LowResCachedThumbnail_ReturnsImmediatelyWithoutFlashAndUpgradesDiskAtomicallyInBackground()
    {
        var thumbBytes = EncodePng(256, 256, SKColors.SlateGray);
        var hdBytes = EncodePng(800, 800, SKColors.DeepSkyBlue);
        var source = new Uri("https://is1-ssl.mzstatic.com/image/thumb/Music/v4/11/22/100x100bb.jpg");

        var call = 0;
        var seenUrls = new List<string>();
        using var handler = new Handler(request =>
        {
            seenUrls.Add(request.RequestUri!.AbsoluteUri);
            var payload = Interlocked.Increment(ref call) == 1 ? thumbBytes : hdBytes;
            return Task.FromResult(ImageResponse(payload));
        });
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);

        // 1. List row populates cache with a 256px image under the HD-normalized cache key.
        var initial = await store.GetAsync(source, requestedPixels: 256);
        Assert.Equal(thumbBytes, initial);
        Assert.Equal(1, handler.Requests);
        Assert.Equal("https://is1-ssl.mzstatic.com/image/thumb/Music/v4/11/22/1200x1200bb.jpg", seenUrls[0]);

        // 2. FullPlay (1024px >= 600px) returns cached 256px immediately (0-flash) and triggers background HD upgrade.
        var immediate = await store.GetAsync(source, requestedPixels: 1024);
        Assert.Equal(thumbBytes, immediate);
        await store.WaitForPendingHdUpgradeAsync(source);

        Assert.Equal(2, handler.Requests);
        Assert.Empty(Directory.GetFiles(_cache, "*.tmp"));

        // 3. Subsequent read gets the atomically upgraded 800x800 image from disk without another HTTP call.
        var upgraded = await store.GetAsync(source, requestedPixels: 1024);
        Assert.Equal(hdBytes, upgraded);
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task BackgroundHdUpgrade_TransientFailureDoesNotPermanentlySuppressRetry()
    {
        var thumbBytes = EncodePng(256, 256, SKColors.Coral);
        var hdBytes = EncodePng(900, 900, SKColors.MediumSeaGreen);
        var source = new Uri("https://covers.test/transient-upgrade.png");

        var attempt = 0;
        using var handler = new Handler(_ =>
        {
            return Interlocked.Increment(ref attempt) switch
            {
                1 => Task.FromResult(ImageResponse(thumbBytes)),
                2 => throw new TaskCanceledException("Simulated transient timeout"),
                _ => Task.FromResult(ImageResponse(hdBytes))
            };
        });
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);

        // Seed 256px cache.
        Assert.Equal(thumbBytes, await store.GetAsync(source, requestedPixels: 256));

        // First large-surface request triggers background upgrade which times out -> cached bytes preserved, NOT suppressed.
        Assert.Equal(thumbBytes, await store.GetAsync(source, requestedPixels: 1024));
        await store.WaitForPendingHdUpgradeAsync(source);
        Assert.Equal(2, handler.Requests);

        // Second large-surface request MUST retry background upgrade and overwrite with 900x900.
        Assert.Equal(thumbBytes, await store.GetAsync(source, requestedPixels: 1024));
        await store.WaitForPendingHdUpgradeAsync(source);
        Assert.Equal(3, handler.Requests);

        Assert.Equal(hdBytes, await store.GetAsync(source, requestedPixels: 1024));
    }

    [Fact]
    public async Task BackgroundHdUpgrade_SameSizeOr404MarksBestAvailableWithoutOverwriting()
    {
        var thumbBytes = EncodePng(300, 300, SKColors.Orange);
        var sameSizeBytes = EncodePng(300, 300, SKColors.Purple);
        var sourceSame = new Uri("https://covers.test/best-same.png");
        var source404 = new Uri("https://covers.test/best-404.png");

        var sameCalls = 0;
        var notFoundCalls = 0;
        using var handler = new Handler(request =>
        {
            if (request.RequestUri == sourceSame)
            {
                var payload = Interlocked.Increment(ref sameCalls) == 1 ? thumbBytes : sameSizeBytes;
                return Task.FromResult(ImageResponse(payload));
            }

            return Interlocked.Increment(ref notFoundCalls) == 1
                ? Task.FromResult(ImageResponse(thumbBytes))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);

        // Same-size 200: does NOT overwrite disk and suppresses redundant background fetches.
        Assert.Equal(thumbBytes, await store.GetAsync(sourceSame, requestedPixels: 256));
        Assert.Equal(thumbBytes, await store.GetAsync(sourceSame, requestedPixels: 1024));
        await store.WaitForPendingHdUpgradeAsync(sourceSame);
        Assert.Equal(2, sameCalls);
        Assert.Equal(thumbBytes, await store.GetAsync(sourceSame, requestedPixels: 1024));
        await store.WaitForPendingHdUpgradeAsync(sourceSame);
        Assert.Equal(2, sameCalls);

        // Definitive 404: preserves cached bytes and suppresses redundant retries.
        Assert.Equal(thumbBytes, await store.GetAsync(source404, requestedPixels: 256));
        Assert.Equal(thumbBytes, await store.GetAsync(source404, requestedPixels: 1024));
        await store.WaitForPendingHdUpgradeAsync(source404);
        Assert.Equal(2, notFoundCalls);
        Assert.Equal(thumbBytes, await store.GetAsync(source404, requestedPixels: 1024));
        await store.WaitForPendingHdUpgradeAsync(source404);
        Assert.Equal(2, notFoundCalls);
    }

    [AvaloniaFact]
    public async Task BackgroundHdUpgrade_RejectsTruncatedCorruptHdPayloadAndInvalidatesBitmapCacheOnSuccess()
    {
        var thumbBytes = EncodePng(256, 256, SKColors.SlateBlue);
        var hdBytes = EncodePng(800, 800, SKColors.Gold);
        var truncatedHdBytes = hdBytes[..Math.Min(64, hdBytes.Length - 16)];
        var rawSource = new Uri($"https://is1-ssl.mzstatic.com/image/thumb/Music/{Guid.NewGuid():N}/100x100bb.jpg");
        var hdSource = RemoteCoverStore.Normalize(rawSource);

        var attempt = 0;
        using var handler = new Handler(_ =>
        {
            return Interlocked.Increment(ref attempt) switch
            {
                1 => Task.FromResult(ImageResponse(thumbBytes)),
                2 => Task.FromResult(ImageResponse(truncatedHdBytes)),
                _ => Task.FromResult(ImageResponse(hdBytes))
            };
        });
        using var client = new HttpClient(handler);
        var store = new RemoteCoverStore(client, _cache);

        // Seed 256px disk cache + RAM CoverBitmapCache entry under raw source URL.
        Assert.Equal(thumbBytes, await store.GetAsync(rawSource, requestedPixels: 256));
        var staleRamBitmap = new WriteableBitmap(new PixelSize(2, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        CoverBitmapCache.Put(rawSource.AbsoluteUri, 1600, staleRamBitmap);
        Assert.True(CoverBitmapCache.TryGet(rawSource.AbsoluteUri, 1600, out _));

        // Attempt 2 returns truncated corrupt HD bytes -> MUST NOT overwrite valid 256px disk file or suppress retry.
        Assert.Equal(thumbBytes, await store.GetAsync(rawSource, requestedPixels: 1024));
        await store.WaitForPendingHdUpgradeAsync(rawSource);
        Assert.Equal(2, handler.Requests);

        // Attempt 3 returns valid 800x800 HD bytes -> overwrites disk AND invalidates stale RAM CoverBitmapCache entry.
        Assert.Equal(thumbBytes, await store.GetAsync(rawSource, requestedPixels: 1024));
        await store.WaitForPendingHdUpgradeAsync(rawSource);
        Assert.Equal(3, handler.Requests);
        Assert.Equal(hdBytes, await store.GetAsync(hdSource, requestedPixels: 1024));
        Assert.False(CoverBitmapCache.TryGet(rawSource.AbsoluteUri, 1600, out _));
    }

    private static byte[] EncodePng(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static HttpResponseMessage ImageResponse(byte[] bytes) =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes)
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png") }
            }
        };

    public void Dispose()
    {
        if (Directory.Exists(_cache))
        {
            Directory.Delete(_cache, true);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int _requests;
        public int Requests => _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            return respond(request);
        }
    }
}
