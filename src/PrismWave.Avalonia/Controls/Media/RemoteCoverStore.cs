using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>Shares HTTP downloads across decode sizes and retains artwork across app launches.</summary>
internal sealed class RemoteCoverStore(HttpClient client, string cacheDirectory)
{
    internal static readonly RemoteCoverStore Shared = new(new HttpClient(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(6),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
        MaxConnectionsPerServer = 6
    }) { Timeout = TimeSpan.FromSeconds(15) }, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismWave", "artwork_cache"));

    private readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> _requests = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _downloads = new(6);
    private const int MaxImageBytes = 16 * 1024 * 1024;
    private const long CacheBudget = 256L * 1024 * 1024;

    internal static Uri Normalize(Uri source)
    {
        // Deezer's default redirect returns a 120px thumbnail, even on large album surfaces.
        if (source.Host.Equals("api.deezer.com", StringComparison.OrdinalIgnoreCase)
            && source.AbsolutePath.EndsWith("/image", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(source.Query))
            return new UriBuilder(source) { Query = "size=xl" }.Uri;
        return source;
    }

    internal async Task<byte[]> GetAsync(Uri source)
    {
        var uri = Normalize(source);
        var key = uri.AbsoluteUri;
        var request = _requests.GetOrAdd(key, _ => new Lazy<Task<byte[]>>(() => LoadAsync(uri)));
        try { return await request.Value.ConfigureAwait(false); }
        finally { _requests.TryRemove(new KeyValuePair<string, Lazy<Task<byte[]>>>(key, request)); }
    }

    internal void Invalidate(Uri uri)
    {
        try { File.Delete(CachePath(Normalize(uri))); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string CachePath(Uri uri) => Path.Combine(cacheDirectory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri))) + ".img");

    private async Task<byte[]> LoadAsync(Uri uri)
    {
        var cachePath = CachePath(uri);
        try
        {
            if (File.Exists(cachePath) && new FileInfo(cachePath).Length is > 0 and <= MaxImageBytes)
            {
                var cached = await File.ReadAllBytesAsync(cachePath).ConfigureAwait(false);
                if (cached.Length is > 0 and <= MaxImageBytes) return cached;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        await _downloads.WaitAsync().ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.UserAgent.ParseAdd("PrismWave/1.0");
                    request.Headers.Accept.ParseAdd("image/*");
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength is > MaxImageBytes)
                        throw new InvalidDataException("Artwork exceeds the download limit.");
                    await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    var data = await ReadImageBytesAsync(input, response.Content.Headers.ContentLength, timeout.Token).ConfigureAwait(false);
                    if (data.Length == 0) throw new InvalidDataException("Empty artwork response.");
                    await SaveAsync(cachePath, data).ConfigureAwait(false);
                    return data;
                }
                catch (Exception error) when (attempt < 2 && IsTransient(error))
                {
                    await Task.Delay(attempt == 0 ? 350 : 1000).ConfigureAwait(false);
                }
            }
        }
        finally { _downloads.Release(); }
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
            File.Move(temporary, destination, true);
            // Trimming only runs after a download, never on the UI thread or on a cache hit.
            var files = new DirectoryInfo(cacheDirectory).GetFiles("*.img");
            var bytes = files.Sum(file => file.Length);
            foreach (var file in files.OrderBy(file => file.LastWriteTimeUtc))
            {
                if (bytes <= CacheBudget) break;
                var length = file.Length;
                file.Delete();
                bytes -= length;
            }
        }
        catch (IOException) { /* A read-only/full disk must not prevent rendering. */ }
        catch (UnauthorizedAccessException) { }
        finally { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
