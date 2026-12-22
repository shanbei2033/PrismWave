using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class HitsService : IHitsService
{
    private static readonly Uri DefaultLatestManifestUri = new(
        "https://raw.githubusercontent.com/shanbei2033/prismwave-hits/main/latest.json");
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ReuseInterval = TimeSpan.FromMinutes(15);

    private static readonly (Uri Uri, TimeSpan Stagger)[] DefaultCloudCatalogMirrors =
    [
        (new Uri("https://cdn.jsdelivr.net/gh/shanbei2033/prismwave-hits@main/radio/radio-catalog-v1.json"), TimeSpan.Zero),
        (new Uri("https://fastly.jsdelivr.net/gh/shanbei2033/prismwave-hits@main/radio/radio-catalog-v1.json"), TimeSpan.Zero),
        (new Uri("https://raw.githubusercontent.com/shanbei2033/prismwave-hits/main/radio/radio-catalog-v1.json"), TimeSpan.FromMilliseconds(250))
    ];

    private static readonly HashSet<string> DefaultAllowedCloudHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "cdn.jsdelivr.net",
        "fastly.jsdelivr.net",
        "raw.githubusercontent.com"
    };

    private static readonly TimeSpan CloudCatalogTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan CloudCatalogTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ClockSkewTolerance = TimeSpan.FromMinutes(5);
    private const int MaxCloudCatalogBytes = 2 * 1024 * 1024;
    private const int MinCloudChannelCount = 4;
    private const int MinCloudTrackCount = 50;

    internal static string DefaultCloudCatalogCachePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PrismWave",
        "radio",
        "radio-catalog-v1.json");

    private static readonly HttpClient DefaultCloudHttpClient = CreateDefaultCloudHttpClient();

    private readonly SemaphoreSlim _cloudSyncGate = new(1, 1);
    private readonly ISettingsService? _settingsService;
    private readonly bool _useLegacyRemoteManifest;
    private readonly bool _autoCloudSyncOnRefresh;
    private readonly bool _hasCustomUtcNow;
    private readonly string _cloudCachePath;
    private readonly HttpClient _cloudHttpClient;
    private readonly (Uri Uri, TimeSpan Stagger)[] _cloudCatalogMirrors;
    private readonly HashSet<string> _allowedCloudHosts;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly HttpClient? _httpClient;
    private readonly Uri? _latestManifestUri;
    private readonly string? _cacheDirectory;
    private PrismRadioCatalogEngine _catalogEngine;
    private HitsStateSnapshot _current = HitsStateSnapshot.Idle;
    private string _currentChannelId;
    private long _lastCloudSyncUtcTicks;
    private HitsScheduleData? _schedule;
    private DateTime _lastFetched;

    public HitsService()
        : this(settingsService: null, catalogEngine: null)
    {
    }

    public HitsService(
        ISettingsService? settingsService = null,
        PrismRadioCatalogEngine? catalogEngine = null)
        : this(
            settingsService: settingsService,
            catalogEngine: catalogEngine,
            cloudCachePath: DefaultCloudCatalogCachePath,
            cloudHttpClient: null,
            cloudCatalogUrls: null,
            utcNow: null,
            enableAutoCloudSyncOnRefresh: catalogEngine is null)
    {
    }

    internal HitsService(
        ISettingsService? settingsService,
        PrismRadioCatalogEngine? catalogEngine,
        string? cloudCachePath,
        HttpClient? cloudHttpClient,
        IReadOnlyList<string>? cloudCatalogUrls = null,
        Func<DateTimeOffset>? utcNow = null)
        : this(
            settingsService: settingsService,
            catalogEngine: catalogEngine,
            cloudCachePath: cloudCachePath,
            cloudHttpClient: cloudHttpClient,
            cloudCatalogUrls: cloudCatalogUrls,
            utcNow: utcNow,
            enableAutoCloudSyncOnRefresh: true)
    {
    }

    private HitsService(
        ISettingsService? settingsService,
        PrismRadioCatalogEngine? catalogEngine,
        string? cloudCachePath,
        HttpClient? cloudHttpClient,
        IReadOnlyList<string>? cloudCatalogUrls,
        Func<DateTimeOffset>? utcNow,
        bool enableAutoCloudSyncOnRefresh)
    {
        _settingsService = settingsService;
        _useLegacyRemoteManifest = false;
        _autoCloudSyncOnRefresh = enableAutoCloudSyncOnRefresh;
        _hasCustomUtcNow = utcNow is not null;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _cloudCachePath = cloudCachePath ?? DefaultCloudCatalogCachePath;
        _cloudHttpClient = cloudHttpClient ?? DefaultCloudHttpClient;

        if (cloudCatalogUrls is null)
        {
            _cloudCatalogMirrors = DefaultCloudCatalogMirrors;
            _allowedCloudHosts = DefaultAllowedCloudHosts;
        }
        else
        {
            var mirrors = new List<(Uri Uri, TimeSpan Stagger)>(cloudCatalogUrls.Count);
            var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < cloudCatalogUrls.Count; i++)
            {
                var rawUrl = cloudCatalogUrls[i];
                if (Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsedUri)
                    && string.Equals(parsedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(parsedUri.Host))
                {
                    var stagger = i >= 2 ? TimeSpan.FromMilliseconds(250) : TimeSpan.Zero;
                    mirrors.Add((parsedUri, stagger));
                    hosts.Add(parsedUri.Host);
                }
            }

            _cloudCatalogMirrors = mirrors.ToArray();
            _allowedCloudHosts = hosts;
        }

        if (catalogEngine is not null)
        {
            _catalogEngine = catalogEngine;
            _lastCloudSyncUtcTicks = 0L;
        }
        else
        {
            var (bootEngine, bootSyncUtc) = LoadBootCatalogEngine(_cloudCachePath);
            _catalogEngine = bootEngine;
            _lastCloudSyncUtcTicks = bootSyncUtc == DateTimeOffset.MinValue ? 0L : bootSyncUtc.UtcTicks;
        }

        _currentChannelId = _catalogEngine.ResolveChannel(_settingsService?.Current.RadioChannelId).Id;
    }

    public HitsService(HttpClient httpClient, Uri latestManifestUri, string cacheDirectory)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(latestManifestUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);

        _httpClient = httpClient;
        _latestManifestUri = latestManifestUri;
        _cacheDirectory = cacheDirectory;
        _useLegacyRemoteManifest = true;
        _autoCloudSyncOnRefresh = false;
        _hasCustomUtcNow = false;
        _utcNow = () => DateTimeOffset.UtcNow;
        _cloudCachePath = DefaultCloudCatalogCachePath;
        _cloudHttpClient = DefaultCloudHttpClient;
        _cloudCatalogMirrors = DefaultCloudCatalogMirrors;
        _allowedCloudHosts = DefaultAllowedCloudHosts;
        _catalogEngine = PrismRadioCatalogEngine.Default;
        _currentChannelId = PrismRadioCatalogEngine.DefaultChannelId;
    }

    public HitsStateSnapshot Current => Volatile.Read(ref _current);
    public IReadOnlyList<PrismRadioChannelModel> Channels => Volatile.Read(ref _catalogEngine).Channels;
    public string CurrentChannelId => Volatile.Read(ref _currentChannelId);
    internal PrismRadioCatalogEngine ActiveCatalogEngine => Volatile.Read(ref _catalogEngine);
    internal DateTimeOffset LastCloudSyncUtc
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastCloudSyncUtcTicks);
            return ticks <= 0L ? DateTimeOffset.MinValue : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    public event EventHandler? StateChanged;

    public async Task RefreshAsync(
        DateTimeOffset? nowUtc = null,
        CancellationToken cancellationToken = default)
    {
        var now = (nowUtc ?? _utcNow()).ToUniversalTime();
        cancellationToken.ThrowIfCancellationRequested();
        if (!_useLegacyRemoteManifest)
        {
            var engine = Volatile.Read(ref _catalogEngine);
            var channelId = Volatile.Read(ref _currentChannelId);
            var snapshot = engine.CreateSnapshot(
                channelId,
                now,
                _settingsService?.Current.Language);
            Publish(snapshot);
            StartupLog.Write(
                $"hits.radio.ready: channel={snapshot.ChannelId}, edition={snapshot.EditionDate}, tracks={snapshot.Tracks.Count}, slot={snapshot.CurrentTrack?.Slot}");
            if (_autoCloudSyncOnRefresh && ShouldAttemptCloudSync(force: false))
            {
                _ = Task.Run(() => ObserveBackgroundAsync(RefreshCloudCatalogIfNeededAsync(force: false)));
            }

            return;
        }

        var today = Edition(now);
        if (_schedule?.EditionDate == today && IsFresh(_lastFetched))
        {
            ApplyPosition(now, usingCache: true);
            return;
        }
        Publish(Current with
        {
            Status = HitsStatusKind.Loading,
            Description = "Loading the HITS schedule...",
            CurrentUtcTime = now,
            IsRefreshing = true,
            Error = null
        });

        var cached = await LoadCachedBundleAsync(now, cancellationToken);
        var modified = cached?.Schedule.EditionDate == today
            ? File.GetLastWriteTimeUtc(Path.Combine(_cacheDirectory!, $"{today}.json"))
            : DateTime.MinValue;
        HitsBundle? bundle = cached;
        HitsServiceException? remoteError = null;
        if (cached is not null && IsFresh(modified))
        {
            _lastFetched = modified;
        }
        else
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(modified != DateTime.MinValue ? TimeSpan.FromMilliseconds(500) : RequestTimeout);
            try
            {
                bundle = await LoadRemoteBundleAsync(now, budget.Token);
                await SaveCacheAsync(bundle, cancellationToken);
                _lastFetched = DateTime.UtcNow;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                remoteError = new HitsServiceException(HitsStatusKind.CloudTimeout, "HITS refresh timed out.");
            }
            catch (HitsServiceException exception)
            {
                remoteError = exception;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (bundle is null)
        {
            var status = remoteError?.Status ?? HitsStatusKind.Unavailable;
            Publish(new HitsStateSnapshot(
                status,
                DescribeFailure(status),
                string.Empty,
                now,
                Array.Empty<HitsScheduleItemModel>(),
                null,
                null,
                0,
                false,
                false,
                remoteError?.Message));
            StartupLog.Write($"hits.refresh.failed: status={status}, error={remoteError?.Message}");
            return;
        }

        _schedule = bundle.Schedule;
        ApplyPosition(nowUtc is null ? DateTimeOffset.UtcNow : now, bundle.UsingCache);
        StartupLog.Write($"hits.refresh.ready: edition={_schedule.EditionDate}, tracks={_schedule.Tracks.Count}, cache={bundle.UsingCache}");
    }

    private static bool IsFresh(DateTime modified) => modified <= DateTime.UtcNow && DateTime.UtcNow - modified < ReuseInterval;
    private static string Edition(DateTimeOffset now) => now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task<bool> RefreshCloudCatalogIfNeededAsync(
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        if (_useLegacyRemoteManifest
            || cancellationToken.IsCancellationRequested
            || !ShouldAttemptCloudSync(force)
            || _cloudCatalogMirrors.Length == 0)
        {
            return false;
        }

        var acquired = false;
        try
        {
            acquired = await _cloudSyncGate.WaitAsync(0, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (!acquired)
        {
            return false;
        }

        try
        {
            if (cancellationToken.IsCancellationRequested || !ShouldAttemptCloudSync(force))
            {
                return false;
            }

            using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            raceCts.CancelAfter(CloudCatalogTimeout);

            var pending = new List<Task<CloudCatalogFetchResult?>>(_cloudCatalogMirrors.Length);
            for (var i = 0; i < _cloudCatalogMirrors.Length; i++)
            {
                var mirror = _cloudCatalogMirrors[i];
                pending.Add(FetchValidCloudCatalogAsync(mirror.Uri, mirror.Stagger, raceCts.Token));
            }

            CloudCatalogFetchResult? winner = null;
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(completed);

                CloudCatalogFetchResult? result;
                try
                {
                    result = await completed.ConfigureAwait(false);
                }
                catch
                {
                    result = null;
                }

                if (result is null)
                {
                    continue;
                }

                winner = result;
                await raceCts.CancelAsync().ConfigureAwait(false);
                foreach (var remaining in pending)
                {
                    _ = ObserveAsync(remaining);
                }

                break;
            }

            if (winner is null || cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            var syncNow = _utcNow().ToUniversalTime();
            await TryWriteCatalogAtomicallyAsync(
                _cloudCachePath,
                winner.CleanUtf8,
                syncNow,
                _hasCustomUtcNow,
                cancellationToken).ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            Volatile.Write(ref _catalogEngine, winner.Engine);
            Interlocked.Exchange(ref _lastCloudSyncUtcTicks, syncNow.UtcTicks);

            var resolvedChannelId = winner.Engine.ResolveChannel(Volatile.Read(ref _currentChannelId)).Id;
            Volatile.Write(ref _currentChannelId, resolvedChannelId);

            var snapshot = winner.Engine.CreateSnapshot(
                resolvedChannelId,
                syncNow,
                _settingsService?.Current.Language);
            Publish(snapshot);

            StartupLog.Write(
                $"hits.radio.cloudSyncReady: host={winner.SourceUri.Host}, tracks={winner.Engine.Catalog.Tracks.Count}, channel={resolvedChannelId}");
            return true;
        }
        catch (Exception exception)
        {
            StartupLog.Write($"hits.radio.cloudSyncFailed: {exception.Message}");
            return false;
        }
        finally
        {
            _cloudSyncGate.Release();
        }
    }

    public Task<HitsStateSnapshot> SelectChannelAsync(
        string channelId,
        CancellationToken cancellationToken = default)
        => SelectChannelAsync(channelId, nowUtc: null, cancellationToken: cancellationToken);

    public async Task<HitsStateSnapshot> SelectChannelAsync(
        string channelId,
        DateTimeOffset? nowUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var engine = Volatile.Read(ref _catalogEngine);
        var resolved = engine.ResolveChannel(channelId);
        Volatile.Write(ref _currentChannelId, resolved.Id);

        var now = (nowUtc ?? _utcNow()).ToUniversalTime();
        var snapshot = engine.CreateSnapshot(
            resolved.Id,
            now,
            _settingsService?.Current.Language);
        Publish(snapshot);

        if (_settingsService is not null
            && !string.Equals(_settingsService.Current.RadioChannelId, resolved.Id, StringComparison.Ordinal))
        {
            await _settingsService.SaveAsync(_settingsService.Current with { RadioChannelId = resolved.Id })
                .ConfigureAwait(false);
        }

        StartupLog.Write(
            $"hits.radio.channelSelected: channel={resolved.Id}, edition={snapshot.EditionDate}, slot={snapshot.CurrentTrack?.Slot}");
        return snapshot;
    }

    public void UpdatePosition(DateTimeOffset nowUtc)
    {
        if (!_useLegacyRemoteManifest)
        {
            if (Current.Status == HitsStatusKind.Idle)
            {
                return;
            }

            var engine = Volatile.Read(ref _catalogEngine);
            var channelId = Volatile.Read(ref _currentChannelId);
            var snapshot = engine.CreateSnapshot(
                channelId,
                nowUtc,
                _settingsService?.Current.Language);
            Publish(snapshot);
            return;
        }

        if (_schedule is null)
        {
            return;
        }

        ApplyPosition(nowUtc.ToUniversalTime(), Current.UsingCache);
    }

    private static HttpClient CreateDefaultCloudHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        return new HttpClient(handler, disposeHandler: true);
    }

    private bool ShouldAttemptCloudSync(bool force)
    {
        if (_settingsService is not null && !_settingsService.Current.OnlineModeEnabled)
        {
            return false;
        }

        if (force)
        {
            return true;
        }

        var lastSyncTicks = Interlocked.Read(ref _lastCloudSyncUtcTicks);
        if (lastSyncTicks <= 0L)
        {
            return true;
        }

        var now = _utcNow().ToUniversalTime();
        var lastSync = new DateTimeOffset(lastSyncTicks, TimeSpan.Zero);
        if (lastSync > now + ClockSkewTolerance)
        {
            return true;
        }

        return now - lastSync >= CloudCatalogTtl;
    }

    private (PrismRadioCatalogEngine Engine, DateTimeOffset LastSyncUtc) LoadBootCatalogEngine(string cachePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(cachePath) && File.Exists(cachePath))
            {
                var fileInfo = new FileInfo(cachePath);
                if (fileInfo.Length is > 0 and <= MaxCloudCatalogBytes)
                {
                    var bytes = File.ReadAllBytes(cachePath);
                    if (TryParseAndValidateCatalog(bytes, out var cachedEngine, out _))
                    {
                        var lastWriteUtc = new DateTimeOffset(fileInfo.LastWriteTimeUtc, TimeSpan.Zero);
                        var now = _utcNow().ToUniversalTime();
                        var effectiveSyncUtc = lastWriteUtc > now + ClockSkewTolerance
                            ? DateTimeOffset.MinValue
                            : lastWriteUtc;
                        StartupLog.Write(
                            $"hits.radio.bootCacheHit: tracks={cachedEngine!.Catalog.Tracks.Count}, path={cachePath}");
                        return (cachedEngine, effectiveSyncUtc);
                    }
                }

                StartupLog.Write($"hits.radio.bootCacheInvalid: fallback=embedded, path={cachePath}");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            StartupLog.Write($"hits.radio.bootCacheReadFailed: {exception.Message}");
        }

        return (PrismRadioCatalogEngine.Default, DateTimeOffset.MinValue);
    }

    private async Task<CloudCatalogFetchResult?> FetchValidCloudCatalogAsync(
        Uri uri,
        TimeSpan stagger,
        CancellationToken cancellationToken)
    {
        if (!IsAllowedCloudUri(uri))
        {
            return null;
        }

        try
        {
            if (stagger > TimeSpan.Zero)
            {
                await Task.Delay(stagger, cancellationToken).ConfigureAwait(false);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.UserAgent.ParseAdd("PrismWave/HITS (+https://github.com/shanbei2033/PrismWave)");

            using var response = await _cloudHttpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var finalUri = response.RequestMessage?.RequestUri ?? uri;
            if (!IsAllowedCloudUri(finalUri))
            {
                StartupLog.Write($"hits.radio.cloudRedirectBlocked: from={uri.Host}, to={finalUri}");
                return null;
            }

            var rawBytes = await ReadContentBytesWithLimitAsync(
                response.Content,
                MaxCloudCatalogBytes,
                cancellationToken).ConfigureAwait(false);
            if (rawBytes is null)
            {
                return null;
            }

            if (!TryParseAndValidateCatalog(rawBytes, out var engine, out var cleanUtf8))
            {
                return null;
            }

            return new CloudCatalogFetchResult(uri, cleanUtf8, engine!);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    private bool IsAllowedCloudUri(Uri uri)
        => uri.IsAbsoluteUri
            && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(uri.Host)
            && _allowedCloudHosts.Contains(uri.Host);

    private static async Task<byte[]?> ReadContentBytesWithLimitAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long declaredLength && declaredLength > maxBytes)
        {
            return null;
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var initialCapacity = content.Headers.ContentLength is long length && length > 0 && length <= maxBytes
            ? (int)length
            : 65_536;
        using var buffer = new MemoryStream(initialCapacity);
        var chunk = new byte[16_384];
        long totalRead = 0;

        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return totalRead == 0 ? null : buffer.ToArray();
    }

    internal static bool TryParseAndValidateCatalog(
        ReadOnlySpan<byte> rawBytes,
        out PrismRadioCatalogEngine? engine,
        out byte[] cleanUtf8)
    {
        engine = null;
        cleanUtf8 = Array.Empty<byte>();

        if (rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF)
        {
            rawBytes = rawBytes[3..];
        }

        if (rawBytes.Length is 0 or > MaxCloudCatalogBytes)
        {
            return false;
        }

        PrismRadioCatalogEngine parsed;
        try
        {
            parsed = PrismRadioCatalogEngine.Parse(rawBytes);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }

        var catalog = parsed.Catalog;
        if (catalog.SchemaVersion != 1
            || !string.Equals(catalog.ScheduleAlgorithm, PrismRadioCatalogEngine.ScheduleAlgorithmId, StringComparison.Ordinal)
            || catalog.Channels is null
            || catalog.Channels.Count < MinCloudChannelCount
            || catalog.Tracks is null
            || catalog.Tracks.Count < MinCloudTrackCount)
        {
            return false;
        }

        var seenChannelIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var channel in catalog.Channels)
        {
            if (channel is null
                || string.IsNullOrWhiteSpace(channel.Id)
                || HasForbiddenIdentifier(channel.Id)
                || !seenChannelIds.Add(channel.Id))
            {
                return false;
            }
        }

        var seenTrackIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var track in catalog.Tracks)
        {
            if (track is null
                || string.IsNullOrWhiteSpace(track.Id)
                || string.IsNullOrWhiteSpace(track.Title)
                || string.IsNullOrWhiteSpace(track.Artist)
                || track.DurationMs <= 0
                || track.Channels is null
                || track.Channels.Count == 0
                || track.Dayparts is null
                || HasForbiddenIdentifier(track.Id)
                || !seenTrackIds.Add(track.Id))
            {
                return false;
            }
        }

        engine = parsed;
        cleanUtf8 = rawBytes.ToArray();
        return true;
    }

    private static bool HasForbiddenIdentifier(string identifier)
        => identifier.Contains("audius", StringComparison.OrdinalIgnoreCase)
            || identifier.Contains("://", StringComparison.Ordinal)
            || identifier.Contains("http:", StringComparison.OrdinalIgnoreCase)
            || identifier.Contains("https:", StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> TryWriteCatalogAtomicallyAsync(
        string cachePath,
        byte[] utf8Bytes,
        DateTimeOffset syncUtc,
        bool stampCustomTimestamp,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(cachePath))
        {
            return false;
        }

        string? temporaryPath = null;
        try
        {
            var directory = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            temporaryPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(temporaryPath, utf8Bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, cachePath, overwrite: true);
            temporaryPath = null;

            if (stampCustomTimestamp)
            {
                try
                {
                    File.SetLastWriteTimeUtc(cachePath, syncUtc.UtcDateTime);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
                {
                }
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or OperationCanceledException)
        {
            StartupLog.Write($"hits.radio.cloudCacheWriteFailed: {exception.Message}");
            return false;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                TryDeleteTemporaryFile(temporaryPath);
            }
        }
    }

    private static void TryDeleteTemporaryFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static async Task ObserveBackgroundAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            StartupLog.Write($"hits.radio.cloudSyncUnhandled: {exception.Message}");
        }
    }

    private async Task<HitsBundle> LoadRemoteBundleAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var today = Edition(now);
        // The published HITS repository has one immutable path per UTC edition.
        // Skip the manifest RTT, but retain discovery when that layout is unavailable.
        if (_latestManifestUri == DefaultLatestManifestUri)
        {
            var daily = new Uri(_latestManifestUri!, $"schedules/{today}.json");
            var descriptor = JsonSerializer.Serialize(new { active_edition_date = today, schedule_url = daily.AbsoluteUri });
            try
            {
                using var direct = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                direct.CancelAfter(TimeSpan.FromSeconds(4));
                return await FetchBestAsync(daily, text => Bundle(descriptor, text, today), direct.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            catch (HitsServiceException) { }
        }

        var manifestText = await FetchBestAsync(WithCacheBust(_latestManifestUri!), text => { ParseManifest(text); return text; }, cancellationToken);
        var manifest = ParseManifest(manifestText);
        var candidates = new List<(Uri Uri, string Edition)>();
        if (!string.Equals(today, manifest.ActiveEditionDate, StringComparison.Ordinal))
        {
            candidates.Add((ReplaceFileName(manifest.ScheduleUri, $"{today}.json"), today));
        }

        candidates.Add((manifest.ScheduleUri, manifest.ActiveEditionDate));
        HitsServiceException? lastError = null;
        foreach (var candidate in candidates.Distinct())
        {
            try
            {
                return await FetchBestAsync(WithCacheBust(candidate.Uri),
                    text => Bundle(manifestText, text, candidate.Edition), cancellationToken);
            }
            catch (HitsServiceException exception)
            {
                lastError = exception;
            }
        }

        throw lastError ?? new HitsServiceException(HitsStatusKind.Unavailable, "No HITS schedule was available.");
    }

    private static HitsBundle Bundle(string manifest, string text, string edition)
    {
        var data = ParseSchedule(text);
        if (data.EditionDate != edition || data.Tracks.Count == 0 && data.OffAirWindows.Count == 0)
            throw new FormatException("HITS schedule has no programme or the wrong edition.");
        return new HitsBundle(manifest, text, data, false);
    }

    private async Task<HitsBundle?> LoadCachedBundleAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(_cacheDirectory!, "latest.json");
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            var manifestText = await File.ReadAllTextAsync(manifestPath, cancellationToken);
            var manifest = ParseManifest(manifestText);
            var today = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (var edition in new[] { today, manifest.ActiveEditionDate }.Distinct(StringComparer.Ordinal))
            {
                var schedulePath = Path.Combine(_cacheDirectory!, $"{edition}.json");
                if (!File.Exists(schedulePath))
                {
                    continue;
                }

                var scheduleText = await File.ReadAllTextAsync(schedulePath, cancellationToken);
                return Bundle(manifestText, scheduleText, edition) with { UsingCache = true };
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
        {
            StartupLog.Write($"hits.cache.readFailed: {exception.Message}");
        }

        return null;
    }

    private async Task SaveCacheAsync(HitsBundle bundle, CancellationToken cancellationToken)
    {
        try
        {
            var cacheDirectory = _cacheDirectory!;
            Directory.CreateDirectory(cacheDirectory);
            await WriteAtomicAsync(
                Path.Combine(cacheDirectory, "latest.json"),
                bundle.ManifestText,
                cancellationToken);
            await WriteAtomicAsync(
                Path.Combine(cacheDirectory, $"{bundle.Schedule.EditionDate}.json"),
                bundle.ScheduleText,
                cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StartupLog.Write($"hits.cache.writeFailed: {exception.Message}");
        }
    }

    private async Task<string> FetchTextAsync(Uri uri, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        StartupLog.Write($"hits.http.start: {uri.Host}{uri.AbsolutePath}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("PrismWave/HITS (+https://github.com/shanbei2033/PrismWave)");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var response = await _httpClient!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                throw new HitsServiceException(HitsStatusKind.Unavailable, $"HITS resource not found: {uri}");
            }

            if ((int)response.StatusCode >= 500)
            {
                throw new HitsServiceException(HitsStatusKind.CloudTimeout, $"HITS returned {(int)response.StatusCode}.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new HitsServiceException(HitsStatusKind.Unavailable, $"HITS returned {(int)response.StatusCode}.");
            }

            var content = await response.Content.ReadAsStringAsync(timeout.Token);
            StartupLog.Write($"hits.http.success: host={uri.Host}, elapsed={stopwatch.ElapsedMilliseconds}ms, bytes={Encoding.UTF8.GetByteCount(content)}");
            return content;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            StartupLog.Write($"hits.http.timeout: host={uri.Host}, elapsed={stopwatch.ElapsedMilliseconds}ms");
            throw new HitsServiceException(HitsStatusKind.CloudTimeout, "The HITS service timed out.");
        }
        catch (HttpRequestException exception)
        {
            StartupLog.Write($"hits.http.network: host={uri.Host}, elapsed={stopwatch.ElapsedMilliseconds}ms, error={exception.Message}");
            throw new HitsServiceException(HitsStatusKind.NoNetwork, exception.Message);
        }
    }

    private async Task<T> FetchBestAsync<T>(Uri uri, Func<string,T> validate, CancellationToken cancellationToken)
    {
        var mirror = TryCreateJsDelivrMirror(uri);
        using var raceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pending = new List<Task<string>> { FetchTextAsync(uri, raceCancellation.Token) };
        if (mirror is not null)
        {
            pending.Add(FetchTextAsync(mirror, raceCancellation.Token));
            if (_latestManifestUri == DefaultLatestManifestUri)
                pending.Add(FetchTextAsync(new UriBuilder(mirror) { Host = "fastly.jsdelivr.net" }.Uri, raceCancellation.Token));
        }
        HitsServiceException? lastError = null;
        while (pending.Count > 0)
        {
            var completed = await Task.WhenAny(pending);
            pending.Remove(completed);
            try
            {
                var content = validate(await completed);
                raceCancellation.Cancel();
                foreach (var remaining in pending)
                {
                    _ = ObserveAsync(remaining);
                }

                return content;
            }
            catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException)
            {
                lastError = new HitsServiceException(HitsStatusKind.Unavailable, exception.Message);
            }
            catch (HitsServiceException exception)
            {
                lastError = exception;
            }
        }

        throw lastError ?? new HitsServiceException(HitsStatusKind.Unavailable, "All HITS mirrors failed.");
    }

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task;
        }
        catch
        {
        }
    }

    private static Uri? TryCreateJsDelivrMirror(Uri uri)
    {
        if (!uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 4)
        {
            return null;
        }

        var remainder = string.Join('/', segments.Skip(3));
        var builder = new UriBuilder("https", "cdn.jsdelivr.net")
        {
            Path = $"gh/{segments[0]}/{segments[1]}@{segments[2]}/{remainder}",
            Query = uri.Query.TrimStart('?')
        };
        return builder.Uri;
    }

    private void ApplyPosition(DateTimeOffset now, bool usingCache)
    {
        var schedule = _schedule!;
        var current = schedule.Tracks.FirstOrDefault(track => track.Contains(now));
        var next = schedule.Tracks.FirstOrDefault(track => track.StartAt > now);
        HitsStatusKind status;
        double offset;
        if (current is not null)
        {
            status = HitsStatusKind.Ready;
            offset = Math.Max(0, (now - current.StartAt).TotalSeconds);
        }
        else if (schedule.OffAirWindows.Any(window => window.Contains(now)))
        {
            status = HitsStatusKind.OffAir;
            offset = 0;
        }
        else
        {
            status = HitsStatusKind.Standby;
            offset = 0;
        }

        Publish(new HitsStateSnapshot(
            status,
            DescribePosition(status, current, next, schedule.EditionDate, usingCache),
            schedule.EditionDate,
            now,
            schedule.Tracks,
            current,
            next,
            offset,
            usingCache,
            false));
    }

    private void Publish(HitsStateSnapshot snapshot)
    {
        Volatile.Write(ref _current, snapshot);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static HitsManifestData ParseManifest(string raw)
    {
        using var document = JsonDocument.Parse(SanitizeJson(raw));
        var root = document.RootElement;
        var scheduleUrl = ReadString(root, "schedule_url");
        if (string.IsNullOrWhiteSpace(scheduleUrl) || !Uri.TryCreate(scheduleUrl, UriKind.Absolute, out var uri))
        {
            throw new FormatException("HITS latest manifest is missing schedule_url.");
        }

        var edition = ReadString(root, "active_edition_date");
        if (!DateOnly.TryParseExact(edition, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new FormatException("HITS manifest has an invalid date.");
        return new HitsManifestData(edition!, uri);
    }

    private static HitsScheduleData ParseSchedule(string raw)
    {
        using var document = JsonDocument.Parse(SanitizeJson(raw));
        var root = document.RootElement;
        var editionDate = ReadString(root, "edition_date") ?? string.Empty;
        if (editionDate.Length == 0)
        {
            throw new FormatException("HITS schedule is missing edition_date.");
        }

        var serviceWindows = ParseWindows(root, "service_windows");
        var offAirWindows = ParseWindows(root, "off_air_windows");
        var tracks = new List<HitsScheduleItemModel>();
        if (root.TryGetProperty("tracks", out var trackArray) && trackArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in trackArray.EnumerateArray())
            {
                var track = ParseTrack(item);
                if (track is not null)
                {
                    tracks.Add(track);
                }
            }
        }

        tracks.Sort((left, right) => left.StartAt.CompareTo(right.StartAt));
        return new HitsScheduleData(editionDate, serviceWindows, offAirWindows, tracks);
    }

    private static HitsScheduleItemModel? ParseTrack(JsonElement item)
    {
        var stationTrackId = ReadString(item, "station_track_id");
        var title = ReadString(item, "title");
        var artist = ReadString(item, "artist");
        if (string.IsNullOrWhiteSpace(stationTrackId)
            || string.IsNullOrWhiteSpace(title)
            || string.IsNullOrWhiteSpace(artist)
            || !TryReadDate(item, "start_at", out var startAt)
            || !TryReadDate(item, "end_at", out var endAt))
        {
            return null;
        }

        var provider = ReadString(item, "audio_provider") ?? "HITS";
        var providerTrackId = ReadString(item, "provider_track_id") ?? string.Empty;
        var playbackUrl = ReadString(item, "audio_url");
        if (string.IsNullOrWhiteSpace(playbackUrl)
            && provider.Equals("audius", StringComparison.OrdinalIgnoreCase)
            && providerTrackId.Length > 0)
        {
            playbackUrl = $"https://api.audius.co/v1/tracks/{Uri.EscapeDataString(providerTrackId)}/stream";
        }

        var normalizedProvider = OnlineProviderService.NormalizeProvider(provider);
        var isCatalogProvider = normalizedProvider is "netease" or "qq" or "kuwo" or "migu" or "kugou" or "taihe";
        // Never leak station_track_id ("hits:<id>") into OnlineProviderTrackId for audius/editorial tracks.
        var onlineProviderTrackId = isCatalogProvider
            && providerTrackId.Length > 0
            && !providerTrackId.StartsWith("hits:", StringComparison.OrdinalIgnoreCase)
            ? providerTrackId
            : null;
        var sourcePath = providerTrackId.Length > 0
            && !providerTrackId.StartsWith("hits:", StringComparison.OrdinalIgnoreCase)
            && !normalizedProvider.Equals("editorial", StringComparison.OrdinalIgnoreCase)
            ? $"hits://{provider.ToLowerInvariant()}/{Uri.EscapeDataString(providerTrackId)}"
            : $"hits://station/{Uri.EscapeDataString(stationTrackId)}";
        var rawCoverUrl = ReadString(item, "cover_url");
        var coverUrl = string.IsNullOrWhiteSpace(rawCoverUrl)
            ? null
            : ArtworkUrlNormalizer.UpgradeToHd(rawCoverUrl);
        var durationMs = ReadInt(item, "duration_ms");
        var model = new TrackModel(
            stationTrackId,
            sourcePath,
            title,
            artist,
            ReadString(item, "album") ?? string.Empty,
            FormatDuration(durationMs),
            coverUrl,
            true,
            provider,
            playbackUrl,
            DurationSeconds: durationMs / 1000d,
            OnlineProviderTrackId: onlineProviderTrackId);
        return new HitsScheduleItemModel(
            ReadInt(item, "slot"),
            stationTrackId,
            ReadString(item, "window") ?? string.Empty,
            startAt,
            endAt,
            model);
    }

    private static IReadOnlyList<HitsTimeWindowModel> ParseWindows(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var values) || values.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<HitsTimeWindowModel>();
        }

        return values.EnumerateArray()
            .Select(item =>
            {
                DateTimeOffset startAt = default;
                DateTimeOffset endAt = default;
                var valid = TryReadDate(item, "start_at", out startAt)
                    && TryReadDate(item, "end_at", out endAt);
                return valid
                    ? new HitsTimeWindowModel(ReadString(item, "label") ?? string.Empty, startAt, endAt)
                    : null;
            })
            .Where(window => window is not null)
            .Cast<HitsTimeWindowModel>()
            .ToList();
    }

    private static string DescribePosition(
        HitsStatusKind status,
        HitsScheduleItemModel? current,
        HitsScheduleItemModel? next,
        string edition,
        bool usingCache)
    {
        var cacheLabel = usingCache ? " Cached schedule." : string.Empty;
        return status switch
        {
            HitsStatusKind.Ready => $"{current!.Track.Title} is on air. Edition {edition}.{cacheLabel}",
            HitsStatusKind.OffAir => $"HITS is currently off air. Edition {edition}.{cacheLabel}",
            _ when next is not null => $"HITS is standing by for {next.Track.Title} at {next.StartAt:HH:mm} UTC.{cacheLabel}",
            _ => $"HITS is standing by. Edition {edition}.{cacheLabel}"
        };
    }

    private static string DescribeFailure(HitsStatusKind status) => status switch
    {
        HitsStatusKind.NoNetwork => "No network connection is available for HITS.",
        HitsStatusKind.CloudTimeout => "The HITS cloud service did not respond in time.",
        _ => "The HITS schedule is unavailable."
    };

    private static async Task WriteAtomicAsync(string path, string content, CancellationToken cancellationToken)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temporary, content, Encoding.UTF8, cancellationToken);
        File.Move(temporary, path, overwrite: true);
    }

    private static Uri WithCacheBust(Uri uri)
    {
        var separator = string.IsNullOrWhiteSpace(uri.Query) ? "?" : "&";
        return new Uri($"{uri}{separator}_pw={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
    }

    private static Uri ReplaceFileName(Uri uri, string fileName)
    {
        var builder = new UriBuilder(uri);
        var directory = builder.Path[..(builder.Path.LastIndexOf('/') + 1)];
        builder.Path = $"{directory}{fileName}";
        return builder.Uri;
    }

    private static string SanitizeJson(string raw) => raw.TrimStart('\uFEFF').Trim();

    private static string? ReadString(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim()
            : null;
    }

    private static int ReadInt(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
            ? number
            : 0;
    }

    private static bool TryReadDate(JsonElement element, string property, out DateTimeOffset value)
    {
        value = default;
        var raw = ReadString(element, property);
        return raw is not null
            && DateTimeOffset.TryParse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out value);
    }

    private static string FormatDuration(int durationMs)
    {
        if (durationMs <= 0)
        {
            return "--:--";
        }

        var duration = TimeSpan.FromMilliseconds(durationMs);
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    private sealed record CloudCatalogFetchResult(
        Uri SourceUri,
        byte[] CleanUtf8,
        PrismRadioCatalogEngine Engine);
    private sealed record HitsManifestData(string ActiveEditionDate, Uri ScheduleUri);
    private sealed record HitsScheduleData(
        string EditionDate,
        IReadOnlyList<HitsTimeWindowModel> ServiceWindows,
        IReadOnlyList<HitsTimeWindowModel> OffAirWindows,
        IReadOnlyList<HitsScheduleItemModel> Tracks);
    private sealed record HitsBundle(
        string ManifestText,
        string ScheduleText,
        HitsScheduleData Schedule,
        bool UsingCache);

    private sealed class HitsServiceException(HitsStatusKind status, string message) : Exception(message)
    {
        public HitsStatusKind Status { get; } = status;
    }
}
