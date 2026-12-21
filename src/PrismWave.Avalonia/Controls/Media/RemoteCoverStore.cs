using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using PrismWave_WinUI.Infrastructure;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>Shares HTTP downloads across decode sizes and retains artwork across app launches.</summary>
internal sealed class RemoteCoverStore(HttpClient client, string cacheDirectory, TimeProvider? clock = null,
    long cacheBudget = 256L * 1024 * 1024)
{
    internal static readonly RemoteCoverStore Shared = new(new HttpClient(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(6),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
        MaxConnectionsPerServer = 6
    }) { Timeout = TimeSpan.FromSeconds(15) }, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismWave", "artwork_cache"));

    private readonly ConcurrentDictionary<string, Lazy<Task<LoadResult>>> _requests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task>> _hdUpgrades = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _bestAvailableConfirmed = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _downloads = new(6);
    private const int MaxImageBytes = 16 * 1024 * 1024;
    private const int AntiThumbnailThresholdPixels = 600;
    private const int MaxConfirmedBestEntries = 512;

    private readonly record struct LoadResult(byte[] Data, bool FromDiskCache);
    private readonly object _diskGate = new();
    private long _estimatedBytes;
    private int _writesUntilScan;
    internal int DirectoryScans { get; private set; }

    // No backoff between nodes. At most 2 + 4.5 + 4.5 seconds of network time per slot.
    private static readonly TimeSpan[] CandidateTimeouts =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4.5), TimeSpan.FromSeconds(4.5)];

    internal static Uri Normalize(Uri source) => ArtworkUrlNormalizer.UpgradeToHd(source);

    internal async Task<byte[]> GetAsync(Uri source, int requestedPixels = 0)
    {
        var uri = Normalize(source);
        var key = uri.AbsoluteUri;
        var request = _requests.GetOrAdd(key, _ => new Lazy<Task<LoadResult>>(() => LoadAsync(uri)));
        try
        {
            var result = await request.Value.ConfigureAwait(false);
            if (result.FromDiskCache && requestedPixels >= AntiThumbnailThresholdPixels)
            {
                MaybeScheduleBackgroundHdUpgrade(uri, CachePath(uri), result.Data, requestedPixels);
            }

            return result.Data;
        }
        finally
        {
            _requests.TryRemove(new KeyValuePair<string, Lazy<Task<LoadResult>>>(key, request));
        }
    }

    internal Task WaitForPendingHdUpgradeAsync(Uri source)
    {
        var key = Normalize(source).AbsoluteUri;
        return _hdUpgrades.TryGetValue(key, out var lazy) ? lazy.Value : Task.CompletedTask;
    }

    internal void Invalidate(Uri uri)
    {
        var normalized = Normalize(uri);
        _bestAvailableConfirmed.TryRemove(normalized.AbsoluteUri, out _);
        try { File.Delete(CachePath(normalized)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string CachePath(Uri uri) => Path.Combine(cacheDirectory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri))) + ".img");

    private async Task<LoadResult> LoadAsync(Uri uri)
    {
        var cachePath = CachePath(uri);
        try
        {
            if (File.Exists(cachePath) && new FileInfo(cachePath).Length is > 0 and <= MaxImageBytes)
            {
                var cached = await File.ReadAllBytesAsync(cachePath).ConfigureAwait(false);
                if (cached.Length is > 0 and <= MaxImageBytes)
                {
                    return new LoadResult(cached, FromDiskCache: true);
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        await _downloads.WaitAsync().ConfigureAwait(false);
        try
        {
            var candidates = AudiusArtwork.GetCandidates(uri);
            var data = candidates.Count > 1
                ? await DownloadFromNodesAsync(candidates).ConfigureAwait(false)
                : await DownloadWithRetriesAsync(uri).ConfigureAwait(false);
            await SaveAsync(cachePath, data).ConfigureAwait(false);
            return new LoadResult(data, FromDiskCache: false);
        }
        finally { _downloads.Release(); }
    }

    private void MaybeScheduleBackgroundHdUpgrade(Uri uri, string cachePath, byte[] cachedBytes, int requestedPixels)
    {
        var key = uri.AbsoluteUri;
        if (_bestAvailableConfirmed.ContainsKey(key) || _hdUpgrades.ContainsKey(key))
        {
            return;
        }

        var oldMaxDim = TryReadMaxDimension(cachedBytes);
        var minAcceptable = Math.Min(requestedPixels, AntiThumbnailThresholdPixels);
        if (oldMaxDim <= 0 || oldMaxDim >= minAcceptable)
        {
            return;
        }

        Lazy<Task>? created = null;
        created = new Lazy<Task>(
            () => Task.Run(async () =>
            {
                try
                {
                    await RunBackgroundHdUpgradeAsync(uri, key, cachePath, oldMaxDim).ConfigureAwait(false);
                }
                finally
                {
                    _hdUpgrades.TryRemove(new KeyValuePair<string, Lazy<Task>>(key, created!));
                }
            }),
            LazyThreadSafetyMode.ExecutionAndPublication);

        var active = _hdUpgrades.GetOrAdd(key, created);
        _ = active.Value;
    }

    private async Task RunBackgroundHdUpgradeAsync(Uri uri, string key, string cachePath, int oldMaxDim)
    {
        await _downloads.WaitAsync().ConfigureAwait(false);
        try
        {
            var candidates = AudiusArtwork.GetCandidates(uri);
            byte[] fresh;
            if (candidates.Count > 1)
            {
                fresh = await DownloadFromNodesAsync(candidates).ConfigureAwait(false);
            }
            else
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15), clock ?? TimeProvider.System);
                fresh = await DownloadAsync(uri, timeout.Token, validateImage: true).ConfigureAwait(false);
            }

            var newMaxDim = TryReadMaxDimension(fresh);
            if (newMaxDim > oldMaxDim)
            {
                await SaveAsync(cachePath, fresh).ConfigureAwait(false);
                CoverBitmapCache.InvalidateMatchingUri(uri);
            }
            else if (newMaxDim > 0)
            {
                // Server returned HTTP 200 with the same or smaller dimensions; mark as best available.
                MarkBestAvailable(key);
            }
        }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            // Definitive 404/410 miss: do not repeatedly hammer a missing HD asset.
            MarkBestAvailable(key);
        }
        catch (Exception)
        {
            // Transient timeout, network error, corrupt payload, 429, or 5xx: NEVER permanently suppress future retries.
        }
        finally
        {
            _downloads.Release();
        }
    }

    private void MarkBestAvailable(string key)
    {
        if (_bestAvailableConfirmed.Count >= MaxConfirmedBestEntries)
        {
            _bestAvailableConfirmed.Clear();
        }

        _bestAvailableConfirmed[key] = 1;
    }

    private static int TryReadMaxDimension(byte[] data)
    {
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            using var codec = SKCodec.Create(stream);
            if (codec is null)
            {
                return 0;
            }

            return Math.Max(codec.Info.Width, codec.Info.Height);
        }
        catch
        {
            return 0;
        }
    }

    private async Task<byte[]> DownloadWithRetriesAsync(Uri uri)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                return await DownloadAsync(uri, timeout.Token, validateImage: false).ConfigureAwait(false);
            }
            catch (Exception error) when (attempt < 2 && IsTransient(error))
            {
                await Task.Delay(attempt == 0 ? 350 : 1000).ConfigureAwait(false);
            }
        }
    }

    private async Task<byte[]> DownloadFromNodesAsync(IReadOnlyList<Uri> candidates)
    {
        var count = Math.Min(candidates.Count, CandidateTimeouts.Length);
        Uri? smallerReplica = null;
        for (var index = 0; ; index++)
        {
            // Reserve the last attempt for a smaller file if the previous node responded
            // but did not have a usable full-size image. Connection failures need a new host.
            var target = index == count - 1 && smallerReplica is not null ? smallerReplica : candidates[index];
            using var timeout = new CancellationTokenSource(CandidateTimeouts[index], clock ?? TimeProvider.System);
            try
            {
                return await DownloadAsync(target, timeout.Token, validateImage: true).ConfigureAwait(false);
            }
            catch (Exception error) when (index + 1 < count && error is HttpRequestException
                or OperationCanceledException or TimeoutException or IOException or InvalidDataException)
            {
                if (index == count - 2 && error is InvalidDataException
                    or HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone })
                {
                    smallerReplica = candidates.Skip(index + 1).FirstOrDefault(candidate =>
                        candidate.Host == target.Host && candidate.AbsolutePath != target.AbsolutePath);
                }
            }
        }
    }

    private async Task<byte[]> DownloadAsync(Uri uri, CancellationToken token, bool validateImage)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("PrismWave/1.0");
        request.Headers.Accept.ParseAdd("image/*");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        if (headers.ContentLength is > MaxImageBytes)
            throw new InvalidDataException("Artwork exceeds the download limit.");
        if (validateImage && headers.ContentType?.MediaType is { } type
            && !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            && !type.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Artwork node returned a non-image response.");

        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var data = await ReadImageBytesAsync(input, headers.ContentLength, token).ConfigureAwait(false);
        if (data.Length == 0) throw new InvalidDataException("Empty artwork response.");
        if (validateImage) ValidateImage(data);
        return data;
    }

    private static void ValidateImage(byte[] data)
    {
        // A truncated JPEG can have valid dimensions. Require a complete decode before caching,
        // using the codec's reduced resolution when available to keep scratch space small.
        using var stream = new MemoryStream(data, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null) throw new InvalidDataException("Unsupported artwork response.");
        var size = codec.GetScaledDimensions(Math.Min(1f, 256f / Math.Max(codec.Info.Width, codec.Info.Height)));
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 4096L * 4096)
            throw new InvalidDataException("Invalid artwork dimensions.");
        var info = new SKImageInfo(size.Width, size.Height);
        using var bitmap = new SKBitmap();
        if (!bitmap.TryAllocPixels(info) || codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Corrupt artwork response.");
    }

    internal static async Task<byte[]> ReadImageBytesAsync(Stream input, long? contentLength, CancellationToken token)
    {
        if (contentLength is > MaxImageBytes) throw new InvalidDataException("Artwork exceeds the download limit.");
        if (contentLength is > 0)
        {
            // A normal HTTP image has a known length: fill the final array directly instead
            // of growing a MemoryStream and making a second full-size ToArray copy (LOH).
            var data = GC.AllocateUninitializedArray<byte>((int)contentLength.Value);
            await input.ReadExactlyAsync(data, token).ConfigureAwait(false);
            var extra = new byte[1];
            if (await input.ReadAsync(extra, token).ConfigureAwait(false) != 0)
                throw new InvalidDataException("Artwork length differs from its declared size.");
            return data;
        }
        using var output = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(0, 32768), token).ConfigureAwait(false)) > 0)
            {
                if (output.Length + read > MaxImageBytes) throw new InvalidDataException("Artwork exceeds the download limit.");
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static bool IsTransient(Exception error) => error is OperationCanceledException
        || error is HttpRequestException { StatusCode: null }
        || error is HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests }
        || error is HttpRequestException http && (int?)http.StatusCode >= 500;

    private async Task SaveAsync(string destination, byte[] data)
    {
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(cacheDirectory);
            await File.WriteAllBytesAsync(temporary, data).ConfigureAwait(false);
            lock (_diskGate)
            {
                File.Move(temporary, destination, true);
                // Replacement and invalidation can only overestimate our own writes. Verify
                // against disk before evicting, and periodically account for other writers.
                _estimatedBytes += data.Length;
                if (--_writesUntilScan <= 0 || _estimatedBytes > cacheBudget) ReconcileCache();
            }
        }
        catch (IOException) { /* A read-only/full disk must not prevent rendering. */ }
        catch (UnauthorizedAccessException) { }
        finally { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private void ReconcileCache()
    {
        _writesUntilScan = 0; // Retry on the next write if enumeration or deletion fails.
        DirectoryScans++;
        var files = new DirectoryInfo(cacheDirectory).GetFiles("*.img");
        var bytes = files.Sum(file => file.Length);
        if (bytes > cacheBudget)
        {
            // Leave room for a batch of covers so a full cache doesn't scan on every write.
            var target = cacheBudget - cacheBudget / 32;
            foreach (var file in files.OrderBy(file => file.LastWriteTimeUtc))
            {
                var length = file.Length;
                file.Delete();
                bytes -= length;
                if (bytes <= target) break;
            }
        }
        _estimatedBytes = bytes;
        _writesUntilScan = 128;
    }
}
