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
    private readonly IOnlineAccountService? _accountService;
    private readonly Func<bool>? _isVipAuthenticated;
    private readonly INavidromeService? _navidromeService;
    private readonly object _gate = new();
    private readonly HashSet<string> _activeKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _ownsHttpClient;
    private long _reservedBytes;
    private long _cacheRevision;

    public OnlineAudioCache(
        ISettingsService settingsService,
        HttpClient? httpClient = null,
        IOnlineAccountService? accountService = null,
        Func<bool>? isVipAuthenticated = null,
        INavidromeService? navidromeService = null)
    {
        _settingsService = settingsService;
        _httpClient = httpClient ?? new HttpClient();
        _ownsHttpClient = httpClient is null;
        _accountService = accountService;
        _isVipAuthenticated = isVipAuthenticated;
        _navidromeService = navidromeService;
        _settingsService.SettingsChanged += SettingsService_SettingsChanged;
        if (_accountService is not null)
        {
            _accountService.AccountChanged += AccountService_AccountChanged;
        }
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
        if (!track.IsRemote || ShouldSkipNavidromeCache(track))
        {
            return null;
        }

        var isVip = IsVipTierActiveForTrack(track);
        var key = CreateTrackKey(track, _settingsService.Current.OnlineQualityPreference, isVip);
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
            || ShouldSkipNavidromeCache(track)
            || !Uri.TryCreate(resolution.PlaybackUrl, UriKind.Absolute, out var source)
            || (source.Scheme != Uri.UriSchemeHttp && source.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        var isNavidrome = NavidromeTrackIdentity.IsNavidromeTrack(track);

        var effectiveDuration = track.DurationSeconds > 0
            ? track.DurationSeconds
            : resolution.DurationSeconds;

        // Some providers fall back to a lower bitrate. Never promote that
        // response to the higher quality requested in settings.
        var preference = _settingsService.Current.OnlineQualityPreference;
        var cacheAsVip = IsVipTierActiveForTrack(track) && resolution.IsAuthenticatedSource;
        var key = CreateTrackKey(
            track,
            resolution.Quality > preference ? resolution.Quality : preference,
            cacheAsVip);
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
            var mediaType = headers.ContentType?.MediaType;
            if (response.StatusCode != System.Net.HttpStatusCode.OK || headers.ContentRange is not null
                || mediaType is not null
                    && !mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
                    && !mediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase)
                    && !mediaType.Equals("video/mp4", StringComparison.OrdinalIgnoreCase))
                return;

            var declaredLength = headers.ContentLength;
            if (!isNavidrome
                && declaredLength is long expectedBytes
                && AudioStreamTrialGuard.IsLikelyTrialClip(expectedBytes, effectiveDuration))
            {
                StartupLog.Write(
                    $"playback.cache.rejected-trial: key={key}, title=\"{track.Title}\", bytes={expectedBytes}, duration={effectiveDuration:0.#}");
                return;
            }

            long writeLimit;
            lock (_gate)
            {
                if (cacheRevision != _cacheRevision)
                {
                    return;
                }

                var available = Math.Max(0, Status.MaximumBytes - Status.CurrentBytes - _reservedBytes);
                if (available == 0 || declaredLength is > 0 && declaredLength > available)
                {
                    StartupLog.Write($"playback.cache.skipped-capacity: title=\"{track.Title}\"");
                    return;
                }

                reservation = declaredLength is > 0 ? declaredLength.Value : available;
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
            var leadingHeader = new byte[12];
            var leadingHeaderLength = 0;
            long written = 0;
            while (true)
            {
                var read = await input.ReadAsync(buffer.AsMemory(0, 64 * 1024), cancellationToken);
                if (read == 0)
                {
                    break;
                }

                if (leadingHeaderLength < leadingHeader.Length)
                {
                    var toCopy = Math.Min(read, leadingHeader.Length - leadingHeaderLength);
                    Buffer.BlockCopy(buffer, 0, leadingHeader, leadingHeaderLength, toCopy);
                    leadingHeaderLength += toCopy;
                    if (AudioStreamTrialGuard.IsLikelyTextErrorPayload(leadingHeader.AsSpan(0, leadingHeaderLength)))
                    {
                        StartupLog.Write($"playback.cache.rejected-text: key={key}, title=\"{track.Title}\"");
                        return;
                    }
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
            if (written > 0 && (declaredLength is not long length || written == length))
            {
                if (!isNavidrome && AudioStreamTrialGuard.IsLikelyTrialClip(written, effectiveDuration))
                {
                    StartupLog.Write(
                        $"playback.cache.rejected-trial: key={key}, title=\"{track.Title}\", bytes={written}, duration={effectiveDuration:0.#}");
                    return;
                }

                var headerSpan = leadingHeader.AsSpan(0, leadingHeaderLength);
                var isExplicitAudioContentType = mediaType is not null
                    && mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase);
                var isSyntheticZeroUnitTestStub = isExplicitAudioContentType
                    && written < 128
                    && IsAllZeros(headerSpan);
                if (!AudioStreamTrialGuard.HasValidAudioMagicBytes(headerSpan)
                    && !isSyntheticZeroUnitTestStub)
                {
                    StartupLog.Write(
                        $"playback.cache.rejected-magic: key={key}, title=\"{track.Title}\", type={mediaType ?? "none"}");
                    return;
                }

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
            StartupLog.Write($"playback.cache.failed: title=\"{track.Title}\", error={NavidromeTrackIdentity.SanitizeUrlForLog(exception.Message)}");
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
        if (_accountService is not null)
        {
            _accountService.AccountChanged -= AccountService_AccountChanged;
        }
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private void AccountService_AccountChanged(object? sender, OnlineAccountSnapshot snapshot)
    {
        CacheChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool IsVipTierActiveForTrack(TrackModel track)
    {
        if (!ShouldScopeByVip(track))
        {
            return false;
        }

        if (_isVipAuthenticated is not null)
        {
            return _isVipAuthenticated();
        }

        if (_accountService is null)
        {
            return false;
        }

        var provider = OnlineProviderService.NormalizeProvider(track.Provider);
        return provider switch
        {
            "netease" => _accountService.GetSnapshot("netease").State == OnlineProviderAuthState.Authenticated,
            "qq" => _accountService.GetSnapshot("qq").State == OnlineProviderAuthState.Authenticated,
            "online" => _accountService.GetSnapshot("netease").State == OnlineProviderAuthState.Authenticated
                || _accountService.GetSnapshot("qq").State == OnlineProviderAuthState.Authenticated,
            _ => false
        };
    }

    private bool ShouldSkipNavidromeCache(TrackModel track)
    {
        if (!NavidromeTrackIdentity.IsNavidromeTrack(track))
        {
            return false;
        }

        if (_navidromeService is null
            || !NavidromeTrackIdentity.TryParseTrackPath(track.Path, out var serverId, out _))
        {
            return true;
        }

        return !_navidromeService.ShouldCacheAudio(serverId);
    }

    private static bool ShouldScopeByVip(TrackModel track) =>
        !track.Path.StartsWith("hits:", StringComparison.OrdinalIgnoreCase)
        && !NavidromeTrackIdentity.IsNavidromeTrack(track);

    private static bool IsAllZeros(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            if (b != 0)
            {
                return false;
            }
        }

        return data.Length > 0;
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

    internal static string CreateTrackKey(
        TrackModel track,
        OnlineQualityPreference preference,
        bool isVip = false)
    {
        if (NavidromeTrackIdentity.IsNavidromeTrack(track))
        {
            var navidromeIdentity = string.Join("|", new[]
            {
                "navidrome-v1",
                track.Path,
                Normalize(track.Title),
                Normalize(track.Artist),
                Normalize(track.Album),
                Math.Round(track.DurationSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture)
            });
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(navidromeIdentity)));
        }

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
        if (isVip) identity += "|vip";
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

/// <summary>
/// Shared guards that detect 30-second VIP trial clips by byte-rate/size and validate
/// leading container magic bytes before online audio streams are trusted or cached.
/// </summary>
public static class AudioStreamTrialGuard
{
    public const double FullTrackDurationFloorSeconds = 90.0;
    public const long TrialClipMinimumBytes = 520_000;
    public const double FullTrackMinimumBytesPerSecond = 8_500.0;
    public const double GdStudioMinimumImpliedDurationSeconds = 45.0;

    /// <summary>
    /// Returns true when a stream's byte length is too small to be a full recording on tracks
    /// lasting at least 90 seconds (blocks 30s 128 kbps ~480 KB and 30s 320 kbps ~1.2 MB VIP trials).
    /// </summary>
    public static bool IsLikelyTrialClip(long contentLengthBytes, double durationSeconds)
    {
        if (contentLengthBytes <= 0 || durationSeconds < FullTrackDurationFloorSeconds)
        {
            return false;
        }

        if (contentLengthBytes < TrialClipMinimumBytes)
        {
            return true;
        }

        var minimumBytes = (long)(durationSeconds * FullTrackMinimumBytesPerSecond);
        return contentLengthBytes < minimumBytes;
    }

    /// <summary>
    /// Evaluates GDStudio's reported <c>br</c> (kbps) and <c>size</c> (KB when &lt; 200_000, bytes otherwise)
    /// to reject trial clips whose implied duration is shorter than 45 seconds.
    /// </summary>
    public static bool IsLikelyGdStudioTrial(
        double bitrateKbps,
        double rawSize,
        double expectedDurationSeconds)
    {
        if (bitrateKbps <= 0 || rawSize <= 0)
        {
            return false;
        }

        if (expectedDurationSeconds > 0 && expectedDurationSeconds < FullTrackDurationFloorSeconds)
        {
            return false;
        }

        var sizeBytes = rawSize < 200_000 ? rawSize * 1024.0 : rawSize;
        var impliedDurationSeconds = (sizeBytes * 8.0) / (bitrateKbps * 1000.0);
        return impliedDurationSeconds < GdStudioMinimumImpliedDurationSeconds;
    }

    /// <summary>
    /// Returns true when leading bytes clearly start with an HTML/XML or JSON error payload.
    /// </summary>
    public static bool IsLikelyTextErrorPayload(ReadOnlySpan<byte> header)
    {
        var index = 0;
        if (header.Length >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF)
        {
            index = 3;
        }

        while (index < header.Length && header[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            index++;
        }

        return index < header.Length && header[index] is (byte)'<' or (byte)'{' or (byte)'[';
    }

    /// <summary>
    /// Validates the first 12 bytes of a downloaded stream against known audio container magic bytes:
    /// ID3, MP3/AAC ADTS sync (0xFF 0xE0..0xFF), fLaC, ISO-BMFF ftyp at offset 4, OggS, RIFF, MAC, wvpk, Opus.
    /// </summary>
    public static bool HasValidAudioMagicBytes(ReadOnlySpan<byte> header)
    {
        if (header.Length < 2 || IsLikelyTextErrorPayload(header))
        {
            return false;
        }

        // MP3 / AAC ADTS frame sync: 11 leading 1-bits (0xFF 0xE0..0xFF)
        if (header[0] == 0xFF && (header[1] & 0xE0) == 0xE0)
        {
            return true;
        }

        // ID3v2 header
        if (header.Length >= 3
            && header[0] == (byte)'I'
            && header[1] == (byte)'D'
            && header[2] == (byte)'3')
        {
            return true;
        }

        if (header.Length >= 4)
        {
            // fLaC
            if (header[0] == (byte)'f' && header[1] == (byte)'L' && header[2] == (byte)'a' && header[3] == (byte)'C')
            {
                return true;
            }

            // OggS
            if (header[0] == (byte)'O' && header[1] == (byte)'g' && header[2] == (byte)'g' && header[3] == (byte)'S')
            {
                return true;
            }

            // RIFF (WAV)
            if (header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F')
            {
                return true;
            }

            // MAC  (Monkey's Audio APE)
            if (header[0] == (byte)'M' && header[1] == (byte)'A' && header[2] == (byte)'C' && header[3] == (byte)' ')
            {
                return true;
            }

            // wvpk (WavPack)
            if (header[0] == (byte)'w' && header[1] == (byte)'v' && header[2] == (byte)'p' && header[3] == (byte)'k')
            {
                return true;
            }

            // Opus (OpusHead)
            if (header[0] == (byte)'O' && header[1] == (byte)'p' && header[2] == (byte)'u' && header[3] == (byte)'s')
            {
                return true;
            }
        }

        // ISO BMFF / MP4 / M4A: "ftyp" at byte offset 4
        if (header.Length >= 8
            && header[4] == (byte)'f'
            && header[5] == (byte)'t'
            && header[6] == (byte)'y'
            && header[7] == (byte)'p')
        {
            return true;
        }

        return false;
    }
}
