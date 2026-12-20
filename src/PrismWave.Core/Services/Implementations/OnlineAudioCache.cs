using System.Buffers;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class OnlineAudioCache : IOnlineAudioCache, IDisposable
{
    public const long DefaultMaximumBytes = 5L * 1024 * 1024 * 1024;
    private readonly ISettingsService _settingsService;
    private readonly HttpClient _httpClient;
    private readonly object _gate = new();
    private readonly HashSet<string> _activeKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _ownsHttpClient;
    private long _reservedBytes;
    private long _cacheRevision;

    public OnlineAudioCache(ISettingsService settingsService, HttpClient? httpClient = null)
    {
        _settingsService = settingsService;
        _httpClient = httpClient ?? new HttpClient();
        _ownsHttpClient = httpClient is null;
        _settingsService.SettingsChanged += SettingsService_SettingsChanged;
        Refresh();
    }

    public OnlineAudioCacheStatus Status { get; private set; } = new(
        string.Empty,
        0,
        DefaultMaximumBytes,
        0,
        false);

    public event EventHandler? CacheChanged;

    public TrackModel? TryGetCachedTrack(TrackModel track)
    {
        if (!track.IsRemote)
        {
            return null;
        }

        var key = CreateTrackKey(track, _settingsService.Current.OnlineQualityPreference);
        var file = FindCacheFile(key);
        if (file is null || file.Length <= 0)
        {
            return null;
        }

        StartupLog.Write($"playback.cache.hit: key={key}, title=\"{track.Title}\", bytes={file.Length}");
        return track with
        {
            PlaybackUrl = new Uri(file.FullName).AbsoluteUri,
            PlaybackHeaders = null,
            BackupSourceName = null,
            OnlineCandidateKey = $"cache:{key}"
        };
    }

    public async Task CacheAsync(
        TrackModel track,
        OnlinePlaybackResolution resolution,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested || !track.IsRemote
            || !Uri.TryCreate(resolution.PlaybackUrl, UriKind.Absolute, out var source)
            || (source.Scheme != Uri.UriSchemeHttp && source.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        // Some providers fall back to a lower bitrate. Never promote that
        // response to the higher quality requested in settings.
        var preference = _settingsService.Current.OnlineQualityPreference;
        var key = CreateTrackKey(track, resolution.Quality > preference ? resolution.Quality : preference);
        long cacheRevision;
        lock (_gate)
        {
            if (_activeKeys.Contains(key) || FindCacheFile(key) is not null || Status.IsAtCapacity)
            {
                return;
            }

            _activeKeys.Add(key);
            cacheRevision = _cacheRevision;
        }

        var directory = ResolveDirectory();
        var extension = GetSafeExtension(source.AbsolutePath);
        var finalPath = Path.Combine(directory, $"{key}{extension}");
        var temporaryPath = $"{finalPath}.{Guid.NewGuid():N}.tmp";
        long reservation = 0;
        byte[]? buffer = null;
        try
        {
            Directory.CreateDirectory(directory);
            cancellationToken.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Get, source);
            foreach (var header in resolution.PlaybackHeaders ?? new Dictionary<string, string>())
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();
            var headers = response.Content.Headers;
            if (response.StatusCode != System.Net.HttpStatusCode.OK || headers.ContentRange is not null
                || headers.ContentType?.MediaType is { } mediaType
                    && !mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
                    && !mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase)
                    && !mediaType.Equals("video/mp4", StringComparison.OrdinalIgnoreCase))
                return;

            long writeLimit;
            lock (_gate)
            {
                if (cacheRevision != _cacheRevision)
                {
                    return;
                }

                var available = Math.Max(0, Status.MaximumBytes - Status.CurrentBytes - _reservedBytes);
                var contentLength = response.Content.Headers.ContentLength;
                if (available == 0 || contentLength is > 0 && contentLength > available)
                {
                    StartupLog.Write($"playback.cache.skipped-capacity: title=\"{track.Title}\"");
                    return;
                }

                reservation = contentLength is > 0 ? contentLength.Value : available;
                writeLimit = reservation;
                _reservedBytes += reservation;
            }

            if (writeLimit == 0)
            {
                StartupLog.Write($"playback.cache.skipped-capacity: title=\"{track.Title}\"");
                return;
            }

            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            long written = 0;
            while (true)
            {
                var read = await input.ReadAsync(buffer.AsMemory(0, 64 * 1024), cancellationToken);
                if (read == 0)
                {
                    break;
                }

                written += read;
                if (written > writeLimit)
                {
                    StartupLog.Write($"playback.cache.aborted-capacity: title=\"{track.Title}\"");
                    return;
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            await output.FlushAsync(cancellationToken);
            output.Close();
            if (written > 0 && (response.Content.Headers.ContentLength is not long length || written == length))
            {
                lock (_gate)
                {
                    if (cacheRevision != _cacheRevision || cancellationToken.IsCancellationRequested)
                    {
                        return;
                    }

                    if (written > Status.MaximumBytes - Status.CurrentBytes) return;
                    File.Move(temporaryPath, finalPath, overwrite: true);
                    var total = Status.CurrentBytes + written;
                    Status = Status with { CurrentBytes = total, FileCount = Status.FileCount + 1, IsAtCapacity = total >= Status.MaximumBytes };
                    _reservedBytes -= reservation;
                    reservation = 0;
                }

                CacheChanged?.Invoke(this, EventArgs.Empty);
                StartupLog.Write($"playback.cache.saved: key={key}, title=\"{track.Title}\", bytes={written}");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is HttpRequestException
            or IOException
            or UnauthorizedAccessException)
        {
            StartupLog.Write($"playback.cache.failed: title=\"{track.Title}\", error={exception.Message}");
        }
        finally
        {
            if (buffer is not null) ArrayPool<byte>.Shared.Return(buffer);
            TryDelete(temporaryPath);
            lock (_gate)
            {
                _activeKeys.Remove(key);
                _reservedBytes = Math.Max(0, _reservedBytes - reservation);
            }
        }
    }

    public void Invalidate(TrackModel cachedTrack)
    {
        if (!Uri.TryCreate(cachedTrack.PlaybackSource, UriKind.Absolute, out var source)
            || source.Scheme != Uri.UriSchemeFile
            || !IsWithinCacheDirectory(source.LocalPath)
            || !IsOwnedFinalCacheFile(source.LocalPath))
        {
            return;
        }

        TryDelete(source.LocalPath);
        StartupLog.Write($"playback.cache.invalidated: title=\"{cachedTrack.Title}\"");
        Refresh();
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _cacheRevision++;
        }

        var directory = ResolveDirectory();
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory).Where(IsOwnedCacheFile))
            {
                cancellationToken.ThrowIfCancellationRequested();
                TryDelete(file);
            }
        }

        StartupLog.Write("playback.cache.cleared");
        Refresh();
        return Task.CompletedTask;
    }

    public void Refresh()
    {
        // Publish a consistent count even if another load finishes during a scan.
        lock (_gate) ScanDirectory();
        CacheChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ScanDirectory()
    {
        var directory = ResolveDirectory();
        long bytes = 0;
        var count = 0;
        try
        {
            if (Directory.Exists(directory))
            {
                foreach (var info in new DirectoryInfo(directory).EnumerateFiles())
                {
                    if (!IsOwnedFinalCacheFile(info.Name)) continue;
                    bytes += Math.Max(0, info.Length);
                    count++;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StartupLog.Write($"playback.cache.scan-failed: {exception.Message}");
        }

        var maximum = Math.Max(0, _settingsService.Current.OnlineCacheMaximumBytes);
        Status = new OnlineAudioCacheStatus(
            directory,
            bytes,
            maximum,
            count,
            maximum == 0 || bytes >= maximum);
    }

    public void Dispose()
    {
        _settingsService.SettingsChanged -= SettingsService_SettingsChanged;
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private void SettingsService_SettingsChanged(object? sender, EventArgs e)
    {
        if (Status.DirectoryPath != ResolveDirectory())
        {
            lock (_gate) _cacheRevision++;
            Refresh();
        }
        else if (Status.MaximumBytes != Math.Max(0, _settingsService.Current.OnlineCacheMaximumBytes)) Refresh();
    }

    private FileInfo? FindCacheFile(string key)
    {
        var directory = ResolveDirectory();
        try
        {
            return !Directory.Exists(directory)
                ? null
                : Directory.EnumerateFiles(directory, $"{key}.*")
                    .Where(IsOwnedFinalCacheFile)
                    .Select(path => new FileInfo(path))
                    .FirstOrDefault(file => file.Length > 0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StartupLog.Write($"playback.cache.lookup-failed: {exception.Message}");
            return null;
        }
    }

    private string ResolveDirectory()
    {
        var configured = _settingsService.Current.OnlineCacheDirectory?.Trim();
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PrismWave",
                "WinUI",
                "audio_cache")
            : Path.GetFullPath(configured);
    }

    private bool IsWithinCacheDirectory(string path)
    {
        var directory = Path.GetFullPath(ResolveDirectory())
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(path);
        return candidate.StartsWith(directory, StringComparison.OrdinalIgnoreCase);
    }

    private static string CreateTrackKey(TrackModel track, OnlineQualityPreference preference)
    {
        var identity = string.Join("|", new[]
        {
            // Legacy entries may contain a different mix cached under the original title.
            "mix-v2", track.Path,
            Normalize(track.Title),
            Normalize(track.Artist),
            Normalize(track.Album),
            Math.Round(track.DurationSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture)
        });
        if (preference != OnlineQualityPreference.Lossless) identity += "|" + preference;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static string Normalize(string value) => string.Join(
        ' ',
        value.Trim().ToLowerInvariant().Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries));

    private static string GetSafeExtension(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension is ".mp3" or ".m4a" or ".aac" or ".flac" or ".ogg" or ".wav" or ".opus"
            ? extension
            : ".audio";
    }

    private static bool IsOwnedCacheFile(string path) =>
        IsOwnedFinalCacheFile(path) || IsOwnedTemporaryCacheFile(path);

    private static bool IsOwnedFinalCacheFile(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return IsSupportedCacheExtension(extension)
            && IsSha256Key(Path.GetFileNameWithoutExtension(path));
    }

    private static bool IsOwnedTemporaryCacheFile(string path)
    {
        var name = Path.GetFileName(path);
        if (!name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var withoutTmp = name[..^4];
        var guidSeparator = withoutTmp.LastIndexOf('.');
        if (guidSeparator <= 0
            || !Guid.TryParseExact(withoutTmp[(guidSeparator + 1)..], "N", out _))
        {
            return false;
        }

        return IsOwnedFinalCacheFile(withoutTmp[..guidSeparator]);
    }

    private static bool IsSupportedCacheExtension(string extension) =>
        extension is ".mp3" or ".m4a" or ".aac" or ".flac" or ".ogg" or ".wav" or ".opus" or ".audio";

    private static bool IsSha256Key(string value) =>
        value.Length == 64 && value.All(Uri.IsHexDigit);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
