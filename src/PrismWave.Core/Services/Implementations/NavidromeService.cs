using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

/// <summary>
/// Production Navidrome / OpenSubsonic (Subsonic REST API v1.16.1, JSON) protocol service,
/// credential coordinator, and atomic local index cache.
/// </summary>
public sealed class NavidromeService : INavidromeService, IDisposable
{
    private const string SubsonicApiVersion = "1.16.1";
    private const string SubsonicClientName = "PrismWave";
    private const int SearchPageSize = 500;
    private const int AlbumPageSize = 500;
    private const int MaxAlbumFetchConcurrency = 4;
    private const int MaxPaginationSafetyOffset = 500_000;
    private const int CacheSchemaVersion = 1;

    private static readonly string[] ArtistTitleSeparators = [" - ", " — ", " – "];

    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan ActionTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SyncRequestTimeout = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions CacheJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private readonly ISettingsService _settingsService;
    private readonly IProviderCredentialStore _credentialStore;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly string _cacheFilePath;
    private readonly object _stateSync = new();
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private readonly SemaphoreSlim _cacheGate = new(1, 1);
    private readonly Dictionary<string, NavidromeServerStatus> _statuses = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<NavidromeServerConfig> _lastKnownServers;
    private int _internalSaveDepth;
    private bool _disposed;

    public NavidromeService(
        ISettingsService settingsService,
        IProviderCredentialStore credentialStore,
        HttpClient? httpClient = null,
        string? cacheFilePath = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _credentialStore = credentialStore ?? throw new ArgumentNullException(nameof(credentialStore));
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? CreateDefaultHttpClient();
        _cacheFilePath = Path.GetFullPath(
            string.IsNullOrWhiteSpace(cacheFilePath)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PrismWave",
                    "navidrome-library-cache.json")
                : cacheFilePath);

        _lastKnownServers = GetConfiguredServers();
        ReconcileStatusesWithConfig(_lastKnownServers);
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public IReadOnlyList<NavidromeServerConfig> Servers => GetConfiguredServers();

    public IReadOnlyList<NavidromeServerStatus> ServerStatuses
    {
        get
        {
            var servers = GetConfiguredServers();
            lock (_stateSync)
            {
                var list = new List<NavidromeServerStatus>(servers.Count);
                foreach (var server in servers)
                {
                    if (_statuses.TryGetValue(server.Id, out var existing))
                    {
                        list.Add(existing with
                        {
                            ServerId = server.Id,
                            Name = server.Name,
                            BaseUrl = server.BaseUrl,
                            Enabled = server.Enabled
                        });
                    }
                    else
                    {
                        list.Add(CreateDefaultStatus(server));
                    }
                }

                return list;
            }
        }
    }

    public event EventHandler? ServersChanged;

    public async Task<NavidromeConnectionTestResult> TestConnectionAsync(
        string baseUrl,
        string username,
        string password,
        CancellationToken ct = default)
    {
        if (!NavidromeTrackIdentity.TryNormalizeBaseUrl(baseUrl, out var normalizedUrl, out var urlError))
        {
            return new NavidromeConnectionTestResult(false, null, null, null, urlError);
        }

        var trimmedUser = username?.Trim() ?? string.Empty;
        if (trimmedUser.Length == 0)
        {
            return new NavidromeConnectionTestResult(false, null, null, null, "请输入用户名。");
        }

        if (string.IsNullOrEmpty(password))
        {
            return new NavidromeConnectionTestResult(false, null, null, null, "请输入密码。");
        }

        using var response = await SendSubsonicRequestAsync(
            normalizedUrl,
            "ping",
            trimmedUser,
            password,
            extraParams: null,
            PingTimeout,
            ct).ConfigureAwait(false);

        return response.IsSuccess
            ? new NavidromeConnectionTestResult(
                true,
                response.ServerType,
                response.ServerVersion,
                response.ApiVersion,
                null)
            : new NavidromeConnectionTestResult(
                false,
                response.ServerType,
                response.ServerVersion,
                response.ApiVersion,
                response.ErrorMessage ?? "连接服务器失败。");
    }

    public async Task<NavidromeConnectionTestResult> TestConnectionAsync(
        string serverId,
        string baseUrl,
        string username,
        string? newPassword,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(newPassword))
        {
            return await TestConnectionAsync(baseUrl, username, newPassword, ct).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(serverId))
        {
            return new NavidromeConnectionTestResult(false, null, null, null, "请输入密码。");
        }

        var existing = FindServer(serverId);
        var canonicalId = existing?.Id ?? serverId.Trim();
        var password = await LoadPasswordSafeAsync(canonicalId, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(password))
        {
            return new NavidromeConnectionTestResult(false, null, null, null, "未找到已保存的服务器密码，请重新输入密码。");
        }

        return await TestConnectionAsync(baseUrl, username, password, ct).ConfigureAwait(false);
    }

    public async Task<NavidromeServerConfig> SaveServerAsync(
        NavidromeServerConfig config,
        string? newPassword,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!NavidromeTrackIdentity.TryNormalizeBaseUrl(config.BaseUrl, out var normalizedUrl, out var urlError))
        {
            throw new ArgumentException(urlError ?? "服务器地址格式无效。", nameof(config));
        }

        var username = config.Username?.Trim() ?? string.Empty;
        if (username.Length == 0)
        {
            throw new ArgumentException("用户名不能为空。", nameof(config));
        }

        var requestedId = string.IsNullOrWhiteSpace(config.Id)
            ? Guid.NewGuid().ToString("N")
            : config.Id.Trim();

        var name = string.IsNullOrWhiteSpace(config.Name)
            ? new Uri(normalizedUrl).Authority
            : config.Name.Trim();

        NavidromeServerConfig savedConfig;
        await _mutationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = GetConfiguredServers().ToList();
            var existingIndex = current.FindIndex(s => string.Equals(s.Id, requestedId, StringComparison.OrdinalIgnoreCase));
            var canonicalId = existingIndex >= 0 ? current[existingIndex].Id : requestedId;
            var credentialKey = NavidromeTrackIdentity.CreateCredentialKey(canonicalId);

            if (!string.IsNullOrEmpty(newPassword))
            {
                await _credentialStore.SaveAsync(new ProviderCredential(credentialKey, newPassword), ct)
                    .ConfigureAwait(false);
            }
            else
            {
                var existingCredential = await _credentialStore.LoadAsync(credentialKey, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(existingCredential?.Secret))
                {
                    throw new ArgumentException("新增服务器时必须提供密码。", nameof(newPassword));
                }
            }

            savedConfig = new NavidromeServerConfig(
                canonicalId,
                name,
                normalizedUrl,
                username,
                config.Enabled,
                config.SyncFavorites,
                config.CacheAudio);

            if (existingIndex >= 0)
            {
                current[existingIndex] = savedConfig;
            }
            else
            {
                current.Add(savedConfig);
            }

            await PersistServersAsync(current).ConfigureAwait(false);

            lock (_stateSync)
            {
                _lastKnownServers = current.ToArray();
                if (_statuses.TryGetValue(canonicalId, out var existingStatus))
                {
                    _statuses[canonicalId] = existingStatus with
                    {
                        ServerId = canonicalId,
                        Name = savedConfig.Name,
                        BaseUrl = savedConfig.BaseUrl,
                        Enabled = savedConfig.Enabled,
                        IsConnected = savedConfig.Enabled && existingStatus.IsConnected,
                        Error = savedConfig.Enabled ? existingStatus.Error : null
                    };
                }
                else
                {
                    _statuses[canonicalId] = CreateDefaultStatus(savedConfig);
                }
            }
        }
        finally
        {
            _mutationGate.Release();
        }

        RaiseServersChanged();
        return savedConfig;
    }

    public async Task RemoveServerAsync(string serverId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serverId))
        {
            return;
        }

        var trimmedId = serverId.Trim();
        await _mutationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = GetConfiguredServers().ToList();
            var match = current.FirstOrDefault(s => string.Equals(s.Id, trimmedId, StringComparison.OrdinalIgnoreCase));
            var canonicalId = match?.Id ?? trimmedId;

            if (match is not null)
            {
                current.Remove(match);
                await PersistServersAsync(current).ConfigureAwait(false);
            }

            await DeleteCredentialSafeAsync(canonicalId, ct).ConfigureAwait(false);
            if (!string.Equals(canonicalId, trimmedId, StringComparison.Ordinal))
            {
                await DeleteCredentialSafeAsync(trimmedId, ct).ConfigureAwait(false);
            }

            await RemoveServerFromCacheAsync(canonicalId, ct).ConfigureAwait(false);

            lock (_stateSync)
            {
                _lastKnownServers = current.ToArray();
                _statuses.Remove(canonicalId);
                _statuses.Remove(trimmedId);
            }
        }
        finally
        {
            _mutationGate.Release();
        }

        RaiseServersChanged();
    }

    public async Task SetServerEnabledAsync(string serverId, bool enabled, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serverId))
        {
            return;
        }

        var trimmedId = serverId.Trim();
        var changed = false;

        await _mutationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var current = GetConfiguredServers().ToList();
            var index = current.FindIndex(s => string.Equals(s.Id, trimmedId, StringComparison.OrdinalIgnoreCase));
            if (index < 0 || current[index].Enabled == enabled)
            {
                return;
            }

            var updated = current[index] with { Enabled = enabled };
            current[index] = updated;
            await PersistServersAsync(current).ConfigureAwait(false);
            changed = true;

            lock (_stateSync)
            {
                _lastKnownServers = current.ToArray();
                if (_statuses.TryGetValue(updated.Id, out var existingStatus))
                {
                    _statuses[updated.Id] = existingStatus with
                    {
                        Enabled = enabled,
                        IsConnected = enabled && existingStatus.IsConnected,
                        Error = enabled ? existingStatus.Error : null
                    };
                }
                else
                {
                    _statuses[updated.Id] = CreateDefaultStatus(updated);
                }
            }
        }
        finally
        {
            _mutationGate.Release();
        }

        if (changed)
        {
            RaiseServersChanged();
        }
    }

    public async Task<IReadOnlyList<TrackModel>> LoadCachedTracksAsync(CancellationToken ct = default)
    {
        var enabledServers = GetConfiguredServers()
            .Where(s => s.Enabled)
            .ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

        if (enabledServers.Count == 0)
        {
            return Array.Empty<TrackModel>();
        }

        var cacheMap = await ReadCacheMapAsync(ct).ConfigureAwait(false);
        if (cacheMap.Count == 0)
        {
            return Array.Empty<TrackModel>();
        }

        var tracks = new List<TrackModel>();
        var hydratedAnyStatus = false;

        foreach (var server in enabledServers.Values)
        {
            if (!cacheMap.TryGetValue(server.Id, out var cachedServer) || cachedServer.Tracks is null)
            {
                continue;
            }

            var serverTrackCount = 0;
            foreach (var entry in cachedServer.Tracks)
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.SongId))
                {
                    continue;
                }

                tracks.Add(ToTrackModel(server.Id, entry));
                serverTrackCount++;
            }

            lock (_stateSync)
            {
                if (!_statuses.TryGetValue(server.Id, out var existing)
                    || (existing.TrackCount == 0 && existing.LastSyncedAt is null && serverTrackCount > 0))
                {
                    _statuses[server.Id] = new NavidromeServerStatus(
                        server.Id,
                        server.Name,
                        server.BaseUrl,
                        server.Enabled,
                        IsConnected: existing?.IsConnected ?? false,
                        TrackCount: serverTrackCount,
                        LastSyncedAt: cachedServer.LastSyncedAt,
                        ServerVersion: cachedServer.ServerVersion,
                        Error: existing?.Error);
                    hydratedAnyStatus = true;
                }
            }
        }

        if (hydratedAnyStatus)
        {
            RaiseServersChanged();
        }

        return tracks;
    }

    public async Task<NavidromeSyncResult> SyncAllAsync(
        IProgress<LibraryScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var servers = GetConfiguredServers();
        var configuredIds = new HashSet<string>(servers.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        var existingCache = await ReadCacheMapAsync(ct).ConfigureAwait(false);

        var allTracks = new List<TrackModel>();
        var statuses = new List<NavidromeServerStatus>(servers.Count);
        var warnings = new List<string>();
        var updatedCache = new Dictionary<string, CachedServerLibrary>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in existingCache)
        {
            if (configuredIds.Contains(pair.Key))
            {
                updatedCache[pair.Key] = pair.Value;
            }
        }

        var enabledServers = servers.Where(s => s.Enabled).ToList();
        if (enabledServers.Count == 0)
        {
            foreach (var server in servers)
            {
                existingCache.TryGetValue(server.Id, out var cached);
                statuses.Add(new NavidromeServerStatus(
                    server.Id,
                    server.Name,
                    server.BaseUrl,
                    Enabled: false,
                    IsConnected: false,
                    TrackCount: 0,
                    LastSyncedAt: cached?.LastSyncedAt,
                    ServerVersion: cached?.ServerVersion,
                    Error: null));
            }

            UpdateStatuses(statuses);
            if (updatedCache.Count != existingCache.Count)
            {
                await WriteCacheMapAsync(updatedCache, ct).ConfigureAwait(false);
            }

            progress?.Report(new LibraryScanProgress(0, LibraryScanPhase.Completed, 0, 0, null));
            RaiseServersChanged();
            return new NavidromeSyncResult(allTracks, statuses, warnings, null);
        }

        progress?.Report(new LibraryScanProgress(0, LibraryScanPhase.Enumerating, 0, 0, null));

        var succeededCount = 0;
        var cacheDirty = updatedCache.Count != existingCache.Count;

        foreach (var server in servers)
        {
            ct.ThrowIfCancellationRequested();
            existingCache.TryGetValue(server.Id, out var cachedServer);

            if (!server.Enabled)
            {
                statuses.Add(new NavidromeServerStatus(
                    server.Id,
                    server.Name,
                    server.BaseUrl,
                    Enabled: false,
                    IsConnected: false,
                    TrackCount: 0,
                    LastSyncedAt: cachedServer?.LastSyncedAt,
                    ServerVersion: cachedServer?.ServerVersion,
                    Error: null));
                continue;
            }

            var password = await LoadPasswordSafeAsync(server.Id, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(password))
            {
                const string credentialError = "缺少登录凭据，请在设置中重新输入密码。";
                warnings.Add($"服务器“{server.Name}”同步失败：{credentialError}");
                var preservedTracks = MaterializeCachedTracks(server.Id, cachedServer);
                allTracks.AddRange(preservedTracks);
                statuses.Add(new NavidromeServerStatus(
                    server.Id,
                    server.Name,
                    server.BaseUrl,
                    Enabled: true,
                    IsConnected: false,
                    TrackCount: preservedTracks.Count,
                    LastSyncedAt: cachedServer?.LastSyncedAt,
                    ServerVersion: cachedServer?.ServerVersion,
                    Error: credentialError));
                continue;
            }

            var serverResult = await SyncSingleServerAsync(
                server,
                password,
                progress,
                allTracks.Count,
                ct).ConfigureAwait(false);

            if (serverResult.Warnings.Count > 0)
            {
                warnings.AddRange(serverResult.Warnings);
            }

            if (serverResult.Success)
            {
                var syncedAt = DateTimeOffset.UtcNow;
                var entries = serverResult.Entries;
                updatedCache[server.Id] = new CachedServerLibrary(
                    server.Id,
                    syncedAt,
                    serverResult.ServerVersion,
                    entries);
                cacheDirty = true;
                succeededCount++;

                foreach (var entry in entries)
                {
                    allTracks.Add(ToTrackModel(server.Id, entry));
                }

                statuses.Add(new NavidromeServerStatus(
                    server.Id,
                    server.Name,
                    server.BaseUrl,
                    Enabled: true,
                    IsConnected: true,
                    TrackCount: entries.Count,
                    LastSyncedAt: syncedAt,
                    ServerVersion: serverResult.ServerVersion,
                    Error: null));
            }
            else
            {
                var error = serverResult.ErrorMessage ?? "同步服务器失败。";
                warnings.Add($"服务器“{server.Name}”同步失败：{error}");
                StartupLog.Write(
                    $"Navidrome sync failed for server '{server.Id}' ({NavidromeTrackIdentity.SanitizeUrlForLog(server.BaseUrl)}): {error}");

                var preservedTracks = MaterializeCachedTracks(server.Id, cachedServer);
                allTracks.AddRange(preservedTracks);
                statuses.Add(new NavidromeServerStatus(
                    server.Id,
                    server.Name,
                    server.BaseUrl,
                    Enabled: true,
                    IsConnected: false,
                    TrackCount: preservedTracks.Count,
                    LastSyncedAt: cachedServer?.LastSyncedAt,
                    ServerVersion: cachedServer?.ServerVersion,
                    Error: error));
            }
        }

        if (cacheDirty)
        {
            await WriteCacheMapAsync(updatedCache, ct).ConfigureAwait(false);
        }

        UpdateStatuses(statuses);
        RaiseServersChanged();

        var fatalError = enabledServers.Count > 0 && succeededCount == 0
            ? warnings.FirstOrDefault() ?? "无法连接任何已启用的 Navidrome 服务器。"
            : null;

        progress?.Report(new LibraryScanProgress(
            0,
            fatalError is null ? LibraryScanPhase.Completed : LibraryScanPhase.Failed,
            allTracks.Count,
            allTracks.Count,
            null));

        return new NavidromeSyncResult(allTracks, statuses, warnings, fatalError);
    }

    public async Task<Uri?> BuildStreamUriAsync(string serverId, string songId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serverId) || string.IsNullOrWhiteSpace(songId))
        {
            return null;
        }

        var server = FindServer(serverId);
        if (server is null || !server.Enabled)
        {
            return null;
        }

        var password = await LoadPasswordSafeAsync(server.Id, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(password))
        {
            return null;
        }

        return BuildEndpointUri(
            server.BaseUrl,
            "stream",
            server.Username,
            password,
            [
                new KeyValuePair<string, string>("id", songId.Trim()),
                new KeyValuePair<string, string>("format", "raw")
            ]);
    }

    public async Task<Uri?> BuildCoverArtUriAsync(
        string serverId,
        string coverArtId,
        int? maxEdge = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serverId) || string.IsNullOrWhiteSpace(coverArtId))
        {
            return null;
        }

        var server = FindServer(serverId);
        if (server is null || !server.Enabled)
        {
            return null;
        }

        var password = await LoadPasswordSafeAsync(server.Id, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(password))
        {
            return null;
        }

        var queryParams = new List<KeyValuePair<string, string>>(2)
        {
            new("id", coverArtId.Trim())
        };
        if (maxEdge is > 0)
        {
            queryParams.Add(new("size", maxEdge.Value.ToString(CultureInfo.InvariantCulture)));
        }

        return BuildEndpointUri(server.BaseUrl, "getCoverArt", server.Username, password, queryParams);
    }

    public async Task<string?> TryGetServerLyricsAsync(
        string serverId,
        string songId,
        string? artist,
        string? title,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serverId))
        {
            return null;
        }

        try
        {
            var server = FindServer(serverId);
            if (server is null || !server.Enabled)
            {
                return null;
            }

            var password = await LoadPasswordSafeAsync(server.Id, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(password))
            {
                return null;
            }

            // 1. Prefer OpenSubsonic getLyricsBySongId.view (supports millisecond-synced structuredLyrics).
            if (!string.IsNullOrWhiteSpace(songId))
            {
                using var structuredResponse = await SendSubsonicRequestAsync(
                    server.BaseUrl,
                    "getLyricsBySongId",
                    server.Username,
                    password,
                    [new KeyValuePair<string, string>("id", songId.Trim())],
                    ActionTimeout,
                    ct).ConfigureAwait(false);

                if (structuredResponse.IsSuccess)
                {
                    var formatted = ParseStructuredLyricsResponse(structuredResponse.RootResponse);
                    if (!string.IsNullOrWhiteSpace(formatted))
                    {
                        return formatted;
                    }
                }
            }

            // 2. Fallback to classic Subsonic getLyrics.view?artist=...&title=...
            var trimmedArtist = NavidromeTrackIdentity.CleanMetadata(artist);
            var trimmedTitle = title?.Trim();
            if (string.IsNullOrEmpty(trimmedArtist) && string.IsNullOrEmpty(trimmedTitle))
            {
                return null;
            }

            var legacyParams = new List<KeyValuePair<string, string>>(2);
            if (!string.IsNullOrEmpty(trimmedArtist))
            {
                legacyParams.Add(new("artist", trimmedArtist));
            }

            if (!string.IsNullOrEmpty(trimmedTitle))
            {
                legacyParams.Add(new("title", trimmedTitle));
            }

            using var legacyResponse = await SendSubsonicRequestAsync(
                server.BaseUrl,
                "getLyrics",
                server.Username,
                password,
                legacyParams,
                ActionTimeout,
                ct).ConfigureAwait(false);

            if (!legacyResponse.IsSuccess)
            {
                return null;
            }

            return ParseLegacyLyricsResponse(legacyResponse.RootResponse);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            StartupLog.Write(
                $"Navidrome lyrics lookup skipped for server '{serverId}': {OnlineProviderLogSanitizer.Describe(ex)}");
            return null;
        }
    }

    public async Task<bool> SetStarredAsync(
        string serverId,
        string songId,
        bool starred,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serverId) || string.IsNullOrWhiteSpace(songId))
        {
            return false;
        }

        var server = FindServer(serverId);
        if (server is null || !server.Enabled || !server.SyncFavorites)
        {
            return false;
        }

        var endpoint = starred ? "star" : "unstar";
        try
        {
            var password = await LoadPasswordSafeAsync(server.Id, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(password))
            {
                StartupLog.Write($"Navidrome {endpoint} skipped for server '{server.Id}': missing credential.");
                return false;
            }

            using var response = await SendSubsonicRequestAsync(
                server.BaseUrl,
                endpoint,
                server.Username,
                password,
                [new KeyValuePair<string, string>("id", songId.Trim())],
                ActionTimeout,
                ct).ConfigureAwait(false);

            if (response.IsSuccess)
            {
                return true;
            }

            StartupLog.Write(
                $"Navidrome {endpoint} failed for server '{server.Id}' ({NavidromeTrackIdentity.SanitizeUrlForLog(server.BaseUrl)}): {response.ErrorMessage ?? "unknown error"}");
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            StartupLog.Write(
                $"Navidrome {endpoint} failed for server '{server.Id}': {OnlineProviderLogSanitizer.Describe(ex)}");
            return false;
        }
    }

    public bool ShouldCacheAudio(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId))
        {
            return false;
        }

        return FindServer(serverId)?.CacheAudio == true;
    }

    public string? GetServerDisplayName(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId))
        {
            return null;
        }

        var name = FindServer(serverId)?.Name;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<SingleServerSyncResult> SyncSingleServerAsync(
        NavidromeServerConfig server,
        string password,
        IProgress<LibraryScanProgress>? progress,
        int baseTrackCount,
        CancellationToken ct)
    {
        // Primary strategy: paginated search3.view?query=&artistCount=0&albumCount=0&songCount=500&songOffset=...
        var search3Result = await TryFetchAllSongsViaSearch3Async(
            server,
            password,
            progress,
            baseTrackCount,
            ct).ConfigureAwait(false);

        if (search3Result.Success && search3Result.Entries.Count > 0)
        {
            return search3Result;
        }

        if (search3Result.IsAuthError || search3Result.IsTransportError)
        {
            return search3Result;
        }

        // Automatic fallback: getAlbumList2.view + concurrent (max 4) getAlbum.view
        var fallbackResult = await TryFetchAllSongsViaAlbumsAsync(
            server,
            password,
            progress,
            baseTrackCount,
            ct).ConfigureAwait(false);

        if (fallbackResult.Success)
        {
            return fallbackResult with
            {
                ServerVersion = fallbackResult.ServerVersion ?? search3Result.ServerVersion
            };
        }

        return search3Result.ErrorMessage is not null
            ? search3Result
            : fallbackResult;
    }

    private async Task<SingleServerSyncResult> TryFetchAllSongsViaSearch3Async(
        NavidromeServerConfig server,
        string password,
        IProgress<LibraryScanProgress>? progress,
        int baseTrackCount,
        CancellationToken ct)
    {
        var songsById = new Dictionary<string, CachedTrackEntry>(StringComparer.Ordinal);
        var orderedEntries = new List<CachedTrackEntry>();
        string? serverVersion = null;
        var offset = 0;

        while (offset < MaxPaginationSafetyOffset)
        {
            ct.ThrowIfCancellationRequested();

            using var response = await SendSubsonicRequestAsync(
                server.BaseUrl,
                "search3",
                server.Username,
                password,
                [
                    new KeyValuePair<string, string>("query", string.Empty),
                    new KeyValuePair<string, string>("artistCount", "0"),
                    new KeyValuePair<string, string>("albumCount", "0"),
                    new KeyValuePair<string, string>("songCount", SearchPageSize.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("songOffset", offset.ToString(CultureInfo.InvariantCulture))
                ],
                SyncRequestTimeout,
                ct).ConfigureAwait(false);

            if (!response.IsSuccess)
            {
                return new SingleServerSyncResult(
                    Success: false,
                    Entries: Array.Empty<CachedTrackEntry>(),
                    ServerVersion: serverVersion ?? response.ServerVersion,
                    ErrorMessage: response.ErrorMessage,
                    IsAuthError: response.IsAuthError,
                    IsTransportError: response.IsTransportError,
                    Warnings: Array.Empty<string>());
            }

            serverVersion ??= response.ServerVersion;

            var pageCount = 0;
            var addedCount = 0;
            if (response.RootResponse.TryGetProperty("searchResult3", out var searchResult3)
                && searchResult3.ValueKind == JsonValueKind.Object
                && searchResult3.TryGetProperty("song", out var songsElement))
            {
                foreach (var songElement in EnumerateObjectOrArray(songsElement))
                {
                    pageCount++;
                    var entry = TryParseSong(songElement, albumFallback: null);
                    if (entry is not null && songsById.TryAdd(entry.SongId, entry))
                    {
                        orderedEntries.Add(entry);
                        addedCount++;
                    }
                }
            }

            progress?.Report(new LibraryScanProgress(
                0,
                LibraryScanPhase.ReadingMetadata,
                baseTrackCount + orderedEntries.Count,
                baseTrackCount + orderedEntries.Count,
                server.Name));

            if (pageCount == 0 || pageCount < SearchPageSize || addedCount == 0)
            {
                break;
            }

            offset += pageCount;
        }

        return new SingleServerSyncResult(
            Success: true,
            Entries: orderedEntries,
            ServerVersion: serverVersion,
            ErrorMessage: null,
            IsAuthError: false,
            IsTransportError: false,
            Warnings: Array.Empty<string>());
    }

    private async Task<SingleServerSyncResult> TryFetchAllSongsViaAlbumsAsync(
        NavidromeServerConfig server,
        string password,
        IProgress<LibraryScanProgress>? progress,
        int baseTrackCount,
        CancellationToken ct)
    {
        var albumIds = new List<string>();
        var seenAlbumIds = new HashSet<string>(StringComparer.Ordinal);
        string? serverVersion = null;
        var offset = 0;

        while (offset < MaxPaginationSafetyOffset)
        {
            ct.ThrowIfCancellationRequested();

            using var response = await SendSubsonicRequestAsync(
                server.BaseUrl,
                "getAlbumList2",
                server.Username,
                password,
                [
                    new KeyValuePair<string, string>("type", "alphabeticalByName"),
                    new KeyValuePair<string, string>("size", AlbumPageSize.ToString(CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("offset", offset.ToString(CultureInfo.InvariantCulture))
                ],
                SyncRequestTimeout,
                ct).ConfigureAwait(false);

            if (!response.IsSuccess)
            {
                return new SingleServerSyncResult(
                    Success: false,
                    Entries: Array.Empty<CachedTrackEntry>(),
                    ServerVersion: serverVersion ?? response.ServerVersion,
                    ErrorMessage: response.ErrorMessage,
                    IsAuthError: response.IsAuthError,
                    IsTransportError: response.IsTransportError,
                    Warnings: Array.Empty<string>());
            }

            serverVersion ??= response.ServerVersion;

            var pageCount = 0;
            var addedCount = 0;
            if (response.RootResponse.TryGetProperty("albumList2", out var albumList2)
                && albumList2.ValueKind == JsonValueKind.Object
                && albumList2.TryGetProperty("album", out var albumsElement))
            {
                foreach (var albumElement in EnumerateObjectOrArray(albumsElement))
                {
                    pageCount++;
                    var albumId = TryGetString(albumElement, "id");
                    if (!string.IsNullOrWhiteSpace(albumId) && seenAlbumIds.Add(albumId))
                    {
                        albumIds.Add(albumId);
                        addedCount++;
                    }
                }
            }

            progress?.Report(new LibraryScanProgress(
                0,
                LibraryScanPhase.Enumerating,
                baseTrackCount + albumIds.Count,
                baseTrackCount,
                server.Name));

            if (pageCount == 0 || pageCount < AlbumPageSize || addedCount == 0)
            {
                break;
            }

            offset += pageCount;
        }

        if (albumIds.Count == 0)
        {
            return new SingleServerSyncResult(
                Success: true,
                Entries: Array.Empty<CachedTrackEntry>(),
                ServerVersion: serverVersion,
                ErrorMessage: null,
                IsAuthError: false,
                IsTransportError: false,
                Warnings: Array.Empty<string>());
        }

        var resultsByAlbumIndex = new List<CachedTrackEntry>?[albumIds.Count];
        var albumWarnings = new List<string>();
        var albumSync = new object();
        var succeededAlbums = 0;
        string? firstAlbumError = null;
        var completedAlbums = 0;

        using var concurrency = new SemaphoreSlim(MaxAlbumFetchConcurrency, MaxAlbumFetchConcurrency);
        var tasks = new Task[albumIds.Count];

        for (var i = 0; i < albumIds.Count; i++)
        {
            var albumIndex = i;
            var albumId = albumIds[i];
            tasks[i] = Task.Run(async () =>
            {
                await concurrency.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    using var albumResponse = await SendSubsonicRequestAsync(
                        server.BaseUrl,
                        "getAlbum",
                        server.Username,
                        password,
                        [new KeyValuePair<string, string>("id", albumId)],
                        SyncRequestTimeout,
                        ct).ConfigureAwait(false);

                    if (!albumResponse.IsSuccess)
                    {
                        lock (albumSync)
                        {
                            firstAlbumError ??= albumResponse.ErrorMessage;
                            if (albumWarnings.Count < 10)
                            {
                                albumWarnings.Add(
                                    $"服务器“{server.Name}”专辑拉取失败（{albumId}）：{albumResponse.ErrorMessage ?? "未知错误"}");
                            }
                        }

                        return;
                    }

                    var albumSongs = new List<CachedTrackEntry>();
                    if (albumResponse.RootResponse.TryGetProperty("album", out var albumElement)
                        && albumElement.ValueKind == JsonValueKind.Object)
                    {
                        var fallback = new AlbumFallback(
                            Album: TryGetString(albumElement, "name"),
                            Artist: TryGetString(albumElement, "artist"),
                            CoverArt: TryGetString(albumElement, "coverArt"),
                            Genre: TryGetString(albumElement, "genre"));

                        if (albumElement.TryGetProperty("song", out var songsElement))
                        {
                            foreach (var songElement in EnumerateObjectOrArray(songsElement))
                            {
                                var entry = TryParseSong(songElement, fallback);
                                if (entry is not null)
                                {
                                    albumSongs.Add(entry);
                                }
                            }
                        }
                    }

                    resultsByAlbumIndex[albumIndex] = albumSongs;
                    var done = Interlocked.Increment(ref completedAlbums);
                    Interlocked.Increment(ref succeededAlbums);
                    if (done == 1 || done % 10 == 0 || done == albumIds.Count)
                    {
                        progress?.Report(new LibraryScanProgress(
                            0,
                            LibraryScanPhase.ReadingMetadata,
                            albumIds.Count,
                            done,
                            server.Name));
                    }
                }
                finally
                {
                    concurrency.Release();
                }
            }, ct);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);

        if (succeededAlbums == 0)
        {
            return new SingleServerSyncResult(
                Success: false,
                Entries: Array.Empty<CachedTrackEntry>(),
                ServerVersion: serverVersion,
                ErrorMessage: firstAlbumError ?? "无法读取服务器专辑列表。",
                IsAuthError: false,
                IsTransportError: false,
                Warnings: Array.Empty<string>());
        }

        var deduped = new Dictionary<string, CachedTrackEntry>(StringComparer.Ordinal);
        var orderedEntries = new List<CachedTrackEntry>();
        foreach (var albumSongs in resultsByAlbumIndex)
        {
            if (albumSongs is null)
            {
                continue;
            }

            foreach (var entry in albumSongs)
            {
                if (deduped.TryAdd(entry.SongId, entry))
                {
                    orderedEntries.Add(entry);
                }
            }
        }

        return new SingleServerSyncResult(
            Success: true,
            Entries: orderedEntries,
            ServerVersion: serverVersion,
            ErrorMessage: null,
            IsAuthError: false,
            IsTransportError: false,
            Warnings: albumWarnings);
    }

    private async Task<SubsonicCallResult> SendSubsonicRequestAsync(
        string normalizedBaseUrl,
        string endpoint,
        string username,
        string password,
        IEnumerable<KeyValuePair<string, string>>? extraParams,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var requestUri = BuildEndpointUri(normalizedBaseUrl, endpoint, username, password, extraParams);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.Accept.ParseAdd("application/json");

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token).ConfigureAwait(false);

            var payload = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(payload))
            {
                try
                {
                    var document = JsonDocument.Parse(payload);
                    if (document.RootElement.ValueKind == JsonValueKind.Object
                        && document.RootElement.TryGetProperty("subsonic-response", out var envelope)
                        && envelope.ValueKind == JsonValueKind.Object)
                    {
                        var status = TryGetString(envelope, "status");
                        var serverType = TryGetString(envelope, "type");
                        var serverVersion = TryGetString(envelope, "serverVersion");
                        var apiVersion = TryGetString(envelope, "version");

                        if (string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
                        {
                            return new SubsonicCallResult(
                                IsSuccess: true,
                                Document: document,
                                RootResponse: envelope,
                                ServerType: serverType,
                                ServerVersion: serverVersion,
                                ApiVersion: apiVersion,
                                SubsonicErrorCode: null,
                                HttpStatusCode: response.StatusCode,
                                ErrorMessage: null,
                                IsAuthError: false,
                                IsTransportError: false);
                        }

                        var errorCode = 0;
                        string? serverMessage = null;
                        if (envelope.TryGetProperty("error", out var errorObj)
                            && errorObj.ValueKind == JsonValueKind.Object)
                        {
                            errorCode = TryGetInt(errorObj, "code");
                            serverMessage = TryGetString(errorObj, "message");
                        }

                        document.Dispose();
                        return new SubsonicCallResult(
                            IsSuccess: false,
                            Document: null,
                            RootResponse: default,
                            ServerType: serverType,
                            ServerVersion: serverVersion,
                            ApiVersion: apiVersion,
                            SubsonicErrorCode: errorCode,
                            HttpStatusCode: response.StatusCode,
                            ErrorMessage: FormatSubsonicError(errorCode, serverMessage),
                            IsAuthError: errorCode is 40 or 41 or 42 or 44 or 50,
                            IsTransportError: false);
                    }

                    document.Dispose();
                }
                catch (JsonException)
                {
                    // Handled below using HTTP status code or invalid protocol message.
                }
            }

            if (!response.IsSuccessStatusCode)
            {
                return SubsonicCallResult.Failure(
                    FormatHttpStatusError(response.StatusCode),
                    httpStatusCode: response.StatusCode,
                    isAuthError: response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
            }

            return SubsonicCallResult.Failure(
                "服务器返回的不是有效的 Subsonic / Navidrome JSON 响应，请检查服务器地址及反向代理路径是否正确。",
                httpStatusCode: response.StatusCode);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return SubsonicCallResult.Failure(
                "连接服务器超时，请检查服务器地址、端口及网络是否可达。",
                isTransportError: true);
        }
        catch (HttpRequestException ex)
        {
            return SubsonicCallResult.Failure(
                FormatNetworkError(ex),
                httpStatusCode: ex.StatusCode,
                isTransportError: ex.StatusCode is null);
        }
        catch (Exception ex)
        {
            StartupLog.Write(
                $"Navidrome request error on endpoint '{endpoint}' ({NavidromeTrackIdentity.SanitizeUrlForLog(normalizedBaseUrl)}): {OnlineProviderLogSanitizer.Describe(ex)}");
            return SubsonicCallResult.Failure("请求 Navidrome 服务器时发生未知错误，请稍后重试。");
        }
    }

    private static Uri BuildEndpointUri(
        string normalizedBaseUrl,
        string endpoint,
        string username,
        string password,
        IEnumerable<KeyValuePair<string, string>>? extraParams)
    {
        var (salt, token) = CreateSubsonicAuthToken(password);

        var query = new StringBuilder(192);
        if (extraParams is not null)
        {
            foreach (var pair in extraParams)
            {
                if (query.Length > 0)
                {
                    query.Append('&');
                }

                query.Append(Uri.EscapeDataString(pair.Key));
                query.Append('=');
                query.Append(Uri.EscapeDataString(pair.Value));
            }
        }

        if (query.Length > 0)
        {
            query.Append('&');
        }

        query.Append("u=").Append(Uri.EscapeDataString(username));
        query.Append("&t=").Append(token);
        query.Append("&s=").Append(salt);
        query.Append("&v=").Append(SubsonicApiVersion);
        query.Append("&c=").Append(SubsonicClientName);
        query.Append("&f=json");

        return new Uri($"{normalizedBaseUrl}/rest/{endpoint}.view?{query}", UriKind.Absolute);
    }

    private static (string Salt, string Token) CreateSubsonicAuthToken(string password)
    {
        Span<byte> saltBytes = stackalloc byte[12];
        RandomNumberGenerator.Fill(saltBytes);
        var salt = Convert.ToHexString(saltBytes).ToLowerInvariant();
        var tokenBytes = MD5.HashData(Encoding.UTF8.GetBytes(password + salt));
        var token = Convert.ToHexString(tokenBytes).ToLowerInvariant();
        return (salt, token);
    }

    private static CachedTrackEntry? TryParseSong(JsonElement song, AlbumFallback? albumFallback)
    {
        var songId = TryGetString(song, "id");
        if (string.IsNullOrWhiteSpace(songId))
        {
            return null;
        }

        var pathHint = TryGetString(song, "path");
        var title = FirstNonEmpty(
            TryGetString(song, "title"),
            GetFileNameWithoutExtensionOrNull(pathHint),
            "Unknown Title");

        var album = FirstNonPlaceholder(TryGetString(song, "album"), albumFallback?.Album);
        var isPlaceholderAlbum = album.Length == 0;

        var artist = FirstNonPlaceholder(
            TryGetString(song, "artist"),
            TryGetString(song, "displayArtist"),
            JoinNamedObjects(song, "artists", ", ", skipPlaceholders: true),
            albumFallback?.Artist);

        var albumArtist = FirstNonPlaceholderOrNull(
            TryGetString(song, "albumArtist"),
            TryGetString(song, "displayAlbumArtist"),
            JoinNamedObjects(song, "albumArtists", ", ", skipPlaceholders: true),
            albumFallback?.Artist,
            JoinNamedObjects(song, "artists", ", ", skipPlaceholders: true));

        if (artist.Length == 0 && TrySplitArtistAndTitle(title, out var parsedArtist, out var parsedTitle))
        {
            artist = parsedArtist;
            title = parsedTitle;
        }

        var genre = FirstNonEmptyOrNull(
            TryGetString(song, "genre"),
            JoinNamedObjects(song, "genres", ";"),
            albumFallback?.Genre);

        var durationSeconds = Math.Max(0, TryGetDouble(song, "duration"));
        var coverArtId = FirstNonEmptyOrNull(TryGetString(song, "coverArt"), albumFallback?.CoverArt);
        if (isPlaceholderAlbum
            && coverArtId is not null
            && coverArtId.StartsWith("al-", StringComparison.OrdinalIgnoreCase))
        {
            // Navidrome's initial cold-scan can emit a synthetic placeholder album cover ID ("al-...")
            // for untagged tracks instead of an embedded file picture ("mf-...").
            coverArtId = null;
        }

        var isFavorite = HasStarredFlag(song);
        var bitrateKbps = Math.Max(0, TryGetInt(song, "bitRate"));
        var sampleRateHz = Math.Max(0, TryGetInt(song, "samplingRate"));
        var channels = Math.Max(0, TryGetInt(song, "channelCount"));
        var fileSizeBytes = Math.Max(0L, TryGetLong(song, "size"));
        var codec = ResolveCodec(TryGetString(song, "suffix"), TryGetString(song, "contentType"));

        return new CachedTrackEntry(
            SongId: songId.Trim(),
            Title: title,
            Artist: artist,
            Album: album,
            AlbumArtist: albumArtist,
            Genre: genre,
            DurationSeconds: durationSeconds,
            CoverArtId: coverArtId,
            IsFavorite: isFavorite,
            BitrateKbps: bitrateKbps,
            SampleRateHz: sampleRateHz,
            Channels: channels,
            FileSizeBytes: fileSizeBytes,
            Codec: codec);
    }

    private static TrackModel ToTrackModel(string serverId, CachedTrackEntry entry)
    {
        var durationSeconds = double.IsFinite(entry.DurationSeconds) && entry.DurationSeconds > 0
            ? entry.DurationSeconds
            : 0d;

        var title = string.IsNullOrWhiteSpace(entry.Title) ? "Unknown Title" : entry.Title.Trim();
        var artist = NavidromeTrackIdentity.CleanMetadata(entry.Artist);
        var isPlaceholderAlbum = NavidromeTrackIdentity.IsPlaceholderMetadata(entry.Album);
        var album = NavidromeTrackIdentity.CleanMetadata(entry.Album);
        var albumArtist = FirstNonPlaceholderOrNull(entry.AlbumArtist);

        if (artist.Length == 0 && TrySplitArtistAndTitle(title, out var parsedArtist, out var parsedTitle))
        {
            artist = parsedArtist;
            title = parsedTitle;
        }

        var coverArtId = entry.CoverArtId;
        if (isPlaceholderAlbum
            && coverArtId is not null
            && coverArtId.StartsWith("al-", StringComparison.OrdinalIgnoreCase))
        {
            coverArtId = null;
        }

        return new TrackModel(
            Id: NavidromeTrackIdentity.CreateTrackId(serverId, entry.SongId),
            Path: NavidromeTrackIdentity.CreateTrackPath(serverId, entry.SongId),
            Title: title,
            Artist: artist,
            Album: album,
            Duration: FormatDuration(durationSeconds),
            CoverPath: NavidromeTrackIdentity.CreateCoverUri(serverId, coverArtId),
            IsRemote: true,
            Provider: NavidromeTrackIdentity.ProviderKey,
            PlaybackUrl: null,
            PlaybackHeaders: null,
            DurationSeconds: durationSeconds,
            IsFavorite: entry.IsFavorite,
            BitrateKbps: entry.BitrateKbps,
            SampleRateHz: entry.SampleRateHz,
            Channels: entry.Channels,
            FileSizeBytes: entry.FileSizeBytes,
            Codec: entry.Codec,
            OnlineCandidateKey: null,
            OnlineProviderTrackId: $"{serverId}:{entry.SongId}",
            Genre: entry.Genre,
            AlbumArtist: albumArtist);
    }

    private static string? ParseStructuredLyricsResponse(JsonElement rootResponse)
    {
        if (!rootResponse.TryGetProperty("lyricsList", out var lyricsList)
            || lyricsList.ValueKind != JsonValueKind.Object
            || !lyricsList.TryGetProperty("structuredLyrics", out var structuredElement))
        {
            return null;
        }

        string? bestSynced = null;
        string? bestPlain = null;

        foreach (var entry in EnumerateObjectOrArray(structuredElement))
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("line", out var linesElement))
            {
                continue;
            }

            var syncedFlag = entry.TryGetProperty("synced", out var syncedProp)
                && syncedProp.ValueKind == JsonValueKind.True;
            var offsetMs = TryGetLong(entry, "offset");

            var timedLines = new List<(long StartMs, string Text)>();
            var plainLines = new List<string>();

            foreach (var lineElement in EnumerateObjectOrArray(linesElement))
            {
                if (lineElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var text = TryGetString(lineElement, "value")?.Trim();
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                if (TryGetNullableLong(lineElement, "start") is { } startMs)
                {
                    var effectiveMs = Math.Max(0L, startMs - offsetMs);
                    timedLines.Add((effectiveMs, text));
                }

                plainLines.Add(text);
            }

            if (timedLines.Count > 0)
            {
                timedLines.Sort(static (left, right) => left.StartMs.CompareTo(right.StartMs));
                var builder = new StringBuilder(timedLines.Count * 32);
                foreach (var (startMs, text) in timedLines)
                {
                    if (builder.Length > 0)
                    {
                        builder.Append('\n');
                    }

                    var minutes = startMs / 60_000;
                    var seconds = (startMs % 60_000) / 1_000;
                    var millis = startMs % 1_000;
                    builder.Append('[');
                    builder.Append(minutes.ToString("00", CultureInfo.InvariantCulture));
                    builder.Append(':');
                    builder.Append(seconds.ToString("00", CultureInfo.InvariantCulture));
                    builder.Append('.');
                    builder.Append(millis.ToString("000", CultureInfo.InvariantCulture));
                    builder.Append(']');
                    builder.Append(text);
                }

                var candidate = builder.ToString();
                if (syncedFlag)
                {
                    return candidate;
                }

                bestSynced ??= candidate;
            }
            else if (plainLines.Count > 0)
            {
                bestPlain ??= string.Join('\n', plainLines);
            }
        }

        return bestSynced ?? bestPlain;
    }

    private static string? ParseLegacyLyricsResponse(JsonElement rootResponse)
    {
        if (!rootResponse.TryGetProperty("lyrics", out var lyricsElement))
        {
            return null;
        }

        var raw = lyricsElement.ValueKind switch
        {
            JsonValueKind.String => lyricsElement.GetString(),
            JsonValueKind.Object => TryGetString(lyricsElement, "value"),
            _ => null
        };

        var trimmed = raw?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private async Task<Dictionary<string, CachedServerLibrary>> ReadCacheMapAsync(CancellationToken ct)
    {
        await _cacheGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_cacheFilePath))
            {
                return new Dictionary<string, CachedServerLibrary>(StringComparer.OrdinalIgnoreCase);
            }

            var json = await File.ReadAllTextAsync(_cacheFilePath, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new Dictionary<string, CachedServerLibrary>(StringComparer.OrdinalIgnoreCase);
            }

            var document = JsonSerializer.Deserialize<CachedLibraryDocument>(json, CacheJsonOptions);
            var map = new Dictionary<string, CachedServerLibrary>(StringComparer.OrdinalIgnoreCase);
            if (document?.Servers is null)
            {
                return map;
            }

            foreach (var server in document.Servers)
            {
                if (server is null || string.IsNullOrWhiteSpace(server.ServerId))
                {
                    continue;
                }

                map[server.ServerId.Trim()] = server;
            }

            return map;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            StartupLog.Write($"Navidrome cache read fallback to empty: {OnlineProviderLogSanitizer.Describe(ex)}");
            return new Dictionary<string, CachedServerLibrary>(StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    private async Task WriteCacheMapAsync(
        IReadOnlyDictionary<string, CachedServerLibrary> cacheMap,
        CancellationToken ct)
    {
        await _cacheGate.WaitAsync(ct).ConfigureAwait(false);
        string? temporaryPath = null;
        try
        {
            var directory = Path.GetDirectoryName(_cacheFilePath)!;
            Directory.CreateDirectory(directory);

            var document = new CachedLibraryDocument(CacheSchemaVersion, cacheMap.Values.ToArray());
            var json = JsonSerializer.Serialize(document, CacheJsonOptions);
            temporaryPath = Path.Combine(directory, $"navidrome-library-cache.{Guid.NewGuid():N}.tmp");
            await File.WriteAllTextAsync(temporaryPath, json, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(temporaryPath, _cacheFilePath, overwrite: true);
            temporaryPath = null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StartupLog.Write($"Navidrome cache write skipped: {OnlineProviderLogSanitizer.Describe(ex)}");
        }
        finally
        {
            if (temporaryPath is not null)
            {
                TryDeleteFile(temporaryPath);
            }

            _cacheGate.Release();
        }
    }

    private async Task RemoveServerFromCacheAsync(string serverId, CancellationToken ct)
    {
        var cacheMap = await ReadCacheMapAsync(ct).ConfigureAwait(false);
        if (cacheMap.Remove(serverId))
        {
            await WriteCacheMapAsync(cacheMap, ct).ConfigureAwait(false);
        }
    }

    private async Task PersistServersAsync(IReadOnlyList<NavidromeServerConfig> servers)
    {
        Interlocked.Increment(ref _internalSaveDepth);
        try
        {
            await _settingsService.SaveAsync(_settingsService.Current with { NavidromeServers = servers.ToArray() })
                .ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _internalSaveDepth);
        }
    }

    private async Task<string?> LoadPasswordSafeAsync(string serverId, CancellationToken ct)
    {
        try
        {
            var credential = await _credentialStore.LoadAsync(
                NavidromeTrackIdentity.CreateCredentialKey(serverId),
                ct).ConfigureAwait(false);
            return string.IsNullOrEmpty(credential?.Secret) ? null : credential.Secret;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            StartupLog.Write(
                $"Navidrome credential load failed for server '{serverId}': {OnlineProviderLogSanitizer.Describe(ex)}");
            return null;
        }
    }

    private async Task DeleteCredentialSafeAsync(string serverId, CancellationToken ct)
    {
        try
        {
            await _credentialStore.DeleteAsync(
                NavidromeTrackIdentity.CreateCredentialKey(serverId),
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            StartupLog.Write(
                $"Navidrome credential delete failed for server '{serverId}': {OnlineProviderLogSanitizer.Describe(ex)}");
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _internalSaveDepth) > 0)
        {
            return;
        }

        var current = GetConfiguredServers();
        bool changed;
        lock (_stateSync)
        {
            changed = !ServersSequenceEqual(_lastKnownServers, current);
            if (!changed)
            {
                return;
            }

            _lastKnownServers = current;
            ReconcileStatusesWithConfigUnsafe(current);
        }

        if (changed)
        {
            RaiseServersChanged();
        }
    }

    private IReadOnlyList<NavidromeServerConfig> GetConfiguredServers() =>
        _settingsService.Current.NavidromeServers is { Count: > 0 } servers
            ? servers.ToArray()
            : Array.Empty<NavidromeServerConfig>();

    private NavidromeServerConfig? FindServer(string serverId)
    {
        var trimmed = serverId.Trim();
        var servers = _settingsService.Current.NavidromeServers;
        if (servers is null)
        {
            return null;
        }

        for (var i = 0; i < servers.Count; i++)
        {
            if (string.Equals(servers[i].Id, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return servers[i];
            }
        }

        return null;
    }

    private void ReconcileStatusesWithConfig(IReadOnlyList<NavidromeServerConfig> servers)
    {
        lock (_stateSync)
        {
            ReconcileStatusesWithConfigUnsafe(servers);
        }
    }

    private void ReconcileStatusesWithConfigUnsafe(IReadOnlyList<NavidromeServerConfig> servers)
    {
        var activeIds = new HashSet<string>(servers.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var staleId in _statuses.Keys.Where(id => !activeIds.Contains(id)).ToArray())
        {
            _statuses.Remove(staleId);
        }

        foreach (var server in servers)
        {
            if (_statuses.TryGetValue(server.Id, out var existing))
            {
                _statuses[server.Id] = existing with
                {
                    ServerId = server.Id,
                    Name = server.Name,
                    BaseUrl = server.BaseUrl,
                    Enabled = server.Enabled
                };
            }
            else
            {
                _statuses[server.Id] = CreateDefaultStatus(server);
            }
        }
    }

    private void UpdateStatuses(IReadOnlyList<NavidromeServerStatus> statuses)
    {
        lock (_stateSync)
        {
            _statuses.Clear();
            foreach (var status in statuses)
            {
                _statuses[status.ServerId] = status;
            }
        }
    }

    private void RaiseServersChanged() => ServersChanged?.Invoke(this, EventArgs.Empty);

    private static NavidromeServerStatus CreateDefaultStatus(NavidromeServerConfig server) =>
        new(
            server.Id,
            server.Name,
            server.BaseUrl,
            server.Enabled,
            IsConnected: false,
            TrackCount: 0,
            LastSyncedAt: null,
            ServerVersion: null,
            Error: null);

    private static List<TrackModel> MaterializeCachedTracks(string serverId, CachedServerLibrary? cachedServer)
    {
        if (cachedServer?.Tracks is null || cachedServer.Tracks.Count == 0)
        {
            return new List<TrackModel>();
        }

        var tracks = new List<TrackModel>(cachedServer.Tracks.Count);
        foreach (var entry in cachedServer.Tracks)
        {
            if (entry is not null && !string.IsNullOrWhiteSpace(entry.SongId))
            {
                tracks.Add(ToTrackModel(serverId, entry));
            }
        }

        return tracks;
    }

    private static bool ServersSequenceEqual(
        IReadOnlyList<NavidromeServerConfig> left,
        IReadOnlyList<NavidromeServerConfig> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }

        return true;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45),
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 8
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    private static string FormatSubsonicError(int code, string? serverMessage)
    {
        var sanitizedDetail = string.IsNullOrWhiteSpace(serverMessage)
            ? null
            : NavidromeTrackIdentity.SanitizeUrlForLog(serverMessage);

        return code switch
        {
            10 => "请求缺少必需参数（错误码 10）。",
            20 => "客户端 Subsonic 协议版本过低，请更新 PrismWave（错误码 20）。",
            30 => "服务器 Subsonic 协议版本过低，请升级服务器（错误码 30）。",
            40 => "用户名或密码错误（错误码 40）。",
            41 => "服务器不支持令牌认证方式（错误码 41）。",
            42 => "服务器不支持当前认证机制（错误码 42）。",
            43 => "请求包含冲突的认证参数（错误码 43）。",
            44 => "无效的 API 密钥（错误码 44）。",
            50 => "当前账号没有执行该操作的权限（错误码 50）。",
            60 => "服务器试用期已结束（错误码 60）。",
            70 => "请求的资源不存在（错误码 70）。",
            _ => string.IsNullOrWhiteSpace(sanitizedDetail)
                ? $"服务器返回错误（错误码 {code}）。"
                : $"服务器返回错误（错误码 {code}）：{sanitizedDetail}"
        };
    }

    private static string FormatHttpStatusError(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            $"服务器拒绝访问（HTTP {(int)statusCode}），请检查账号权限或反向代理鉴权配置。",
        HttpStatusCode.NotFound =>
            "未找到 Subsonic API 接口（HTTP 404），请检查服务器地址及反向代理子路径是否正确。",
        HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout =>
            $"服务器暂时不可用或反向代理网关异常（HTTP {(int)statusCode}）。",
        _ => $"服务器返回 HTTP 错误（{(int)statusCode} {statusCode}）。"
    };

    private static string FormatNetworkError(HttpRequestException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is AuthenticationException)
            {
                return "HTTPS 证书校验失败，请检查服务器 TLS/SSL 证书配置。";
            }

            if (current is SocketException socketException)
            {
                return socketException.SocketErrorCode switch
                {
                    SocketError.HostNotFound or SocketError.TryAgain =>
                        "无法解析服务器域名，请检查服务器地址或 DNS 设置。",
                    SocketError.ConnectionRefused =>
                        "服务器拒绝连接，请确认 Navidrome 服务已启动且端口正确。",
                    SocketError.TimedOut =>
                        "连接服务器超时，请检查网络、端口或防火墙配置。",
                    SocketError.NetworkUnreachable or SocketError.HostUnreachable =>
                        "网络不可达，无法连接到服务器。",
                    _ => "网络连接失败，无法连接到服务器，请检查地址与网络状态。"
                };
            }
        }

        return exception.StatusCode is { } statusCode
            ? FormatHttpStatusError(statusCode)
            : "无法连接到服务器，请检查服务器地址与网络连接。";
    }

    private static string FormatDuration(double durationSeconds)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0)
        {
            return "--:--";
        }

        var duration = TimeSpan.FromSeconds(durationSeconds);
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    private static IEnumerable<JsonElement> EnumerateObjectOrArray(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                yield return item;
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            yield return element;
        }
    }

    private static string? TryGetString(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number => prop.GetRawText(),
            _ => null
        };
    }

    private static int TryGetInt(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propertyName, out var prop))
        {
            return 0;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.Number when prop.TryGetInt32(out var value) => value,
            JsonValueKind.Number when prop.TryGetDouble(out var number) && double.IsFinite(number) => (int)Math.Round(number),
            JsonValueKind.String when int.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => 0
        };
    }

    private static long TryGetLong(JsonElement obj, string propertyName) =>
        TryGetNullableLong(obj, propertyName) ?? 0L;

    private static long? TryGetNullableLong(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.Number when prop.TryGetInt64(out var value) => value,
            JsonValueKind.Number when prop.TryGetDouble(out var number) && double.IsFinite(number) => (long)Math.Round(number),
            JsonValueKind.String when long.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    private static double TryGetDouble(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propertyName, out var prop))
        {
            return 0d;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.Number when prop.TryGetDouble(out var value) && double.IsFinite(value) => value,
            JsonValueKind.String when double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed) => parsed,
            _ => 0d
        };
    }

    private static bool HasStarredFlag(JsonElement song)
    {
        if (song.ValueKind != JsonValueKind.Object || !song.TryGetProperty("starred", out var prop))
        {
            return false;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => !string.IsNullOrWhiteSpace(prop.GetString()),
            JsonValueKind.True => true,
            _ => false
        };
    }

    private static string? JoinNamedObjects(
        JsonElement obj,
        string propertyName,
        string separator,
        bool skipPlaceholders = false)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        List<string>? names = null;
        foreach (var item in EnumerateObjectOrArray(prop))
        {
            var name = TryGetString(item, "name")?.Trim();
            if (string.IsNullOrEmpty(name)
                || (skipPlaceholders && NavidromeTrackIdentity.IsPlaceholderMetadata(name)))
            {
                continue;
            }

            names ??= new List<string>();
            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(name);
            }
        }

        return names is { Count: > 0 } ? string.Join(separator, names) : null;
    }

    private static bool TrySplitArtistAndTitle(string rawTitle, out string artist, out string title)
    {
        artist = string.Empty;
        title = string.Empty;

        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return false;
        }

        var bestIndex = -1;
        var bestSeparatorLength = 0;
        foreach (var separator in ArtistTitleSeparators)
        {
            var index = rawTitle.IndexOf(separator, StringComparison.Ordinal);
            if (index > 0 && (bestIndex < 0 || index < bestIndex))
            {
                bestIndex = index;
                bestSeparatorLength = separator.Length;
            }
        }

        if (bestIndex <= 0)
        {
            return false;
        }

        var left = rawTitle[..bestIndex].Trim();
        var right = rawTitle[(bestIndex + bestSeparatorLength)..].Trim();
        if (left.Length == 0 || right.Length == 0)
        {
            return false;
        }

        if (IsTrackNumberPrefix(left) || NavidromeTrackIdentity.IsPlaceholderMetadata(left))
        {
            return false;
        }

        artist = left;
        title = right;
        return true;
    }

    private static bool IsTrackNumberPrefix(string value)
    {
        var trimmed = value.TrimEnd('.');
        if (trimmed.Length == 0)
        {
            return true;
        }

        var hasDigit = false;
        foreach (var ch in trimmed)
        {
            if (char.IsAsciiDigit(ch))
            {
                hasDigit = true;
            }
            else if (ch is not ('.' or '-'))
            {
                return false;
            }
        }

        return hasDigit;
    }

    private static string FirstNonPlaceholder(params string?[] values) =>
        FirstNonPlaceholderOrNull(values) ?? string.Empty;

    private static string? FirstNonPlaceholderOrNull(params string?[] values)
    {
        foreach (var value in values)
        {
            var cleaned = NavidromeTrackIdentity.CleanMetadata(value);
            if (cleaned.Length > 0)
            {
                return cleaned;
            }
        }

        return null;
    }

    private static string? ResolveCodec(string? suffix, string? contentType)
    {
        var trimmedSuffix = suffix?.Trim().TrimStart('.');
        if (!string.IsNullOrEmpty(trimmedSuffix))
        {
            return trimmedSuffix.ToUpperInvariant();
        }

        if (string.IsNullOrWhiteSpace(contentType))
        {
            return null;
        }

        var mime = contentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        return mime switch
        {
            "audio/mpeg" or "audio/mp3" => "MP3",
            "audio/flac" or "audio/x-flac" => "FLAC",
            "audio/mp4" or "audio/m4a" or "audio/x-m4a" => "M4A",
            "audio/aac" => "AAC",
            "audio/wav" or "audio/x-wav" or "audio/wave" => "WAV",
            "audio/ogg" => "OGG",
            "audio/opus" => "OPUS",
            "audio/ape" or "audio/x-ape" => "APE",
            "audio/x-ms-wma" => "WMA",
            _ => ExtractMimeSubtype(mime)
        };
    }

    private static string? ExtractMimeSubtype(string mime)
    {
        var slashIndex = mime.IndexOf('/');
        if (slashIndex < 0 || slashIndex >= mime.Length - 1)
        {
            return null;
        }

        var subtype = mime[(slashIndex + 1)..].Trim();
        if (subtype.StartsWith("x-", StringComparison.OrdinalIgnoreCase))
        {
            subtype = subtype[2..];
        }

        return subtype.Length == 0 ? null : subtype.ToUpperInvariant();
    }

    private static string? GetFileNameWithoutExtensionOrNull(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var normalized = path.Replace('\\', '/');
        var lastSlash = normalized.LastIndexOf('/');
        var fileName = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
        var dotIndex = fileName.LastIndexOf('.');
        var stem = dotIndex > 0 ? fileName[..dotIndex] : fileName;
        return string.IsNullOrWhiteSpace(stem) ? null : stem.Trim();
    }

    private static string FirstNonEmpty(params string?[] values) =>
        FirstNonEmptyOrNull(values) ?? string.Empty;

    private static string? FirstNonEmptyOrNull(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static void TryDeleteFile(string path)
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

    private sealed record AlbumFallback(string? Album, string? Artist, string? CoverArt, string? Genre);

    private sealed record SingleServerSyncResult(
        bool Success,
        IReadOnlyList<CachedTrackEntry> Entries,
        string? ServerVersion,
        string? ErrorMessage,
        bool IsAuthError,
        bool IsTransportError,
        IReadOnlyList<string> Warnings);

    private sealed record SubsonicCallResult(
        bool IsSuccess,
        JsonDocument? Document,
        JsonElement RootResponse,
        string? ServerType,
        string? ServerVersion,
        string? ApiVersion,
        int? SubsonicErrorCode,
        HttpStatusCode? HttpStatusCode,
        string? ErrorMessage,
        bool IsAuthError,
        bool IsTransportError) : IDisposable
    {
        public static SubsonicCallResult Failure(
            string errorMessage,
            HttpStatusCode? httpStatusCode = null,
            bool isAuthError = false,
            bool isTransportError = false) =>
            new(
                IsSuccess: false,
                Document: null,
                RootResponse: default,
                ServerType: null,
                ServerVersion: null,
                ApiVersion: null,
                SubsonicErrorCode: null,
                HttpStatusCode: httpStatusCode,
                ErrorMessage: errorMessage,
                IsAuthError: isAuthError,
                IsTransportError: isTransportError);

        public void Dispose() => Document?.Dispose();
    }

    private sealed record CachedLibraryDocument(
        int SchemaVersion,
        IReadOnlyList<CachedServerLibrary>? Servers);

    private sealed record CachedServerLibrary(
        string ServerId,
        DateTimeOffset? LastSyncedAt,
        string? ServerVersion,
        IReadOnlyList<CachedTrackEntry>? Tracks);

    private sealed record CachedTrackEntry(
        string SongId,
        string Title,
        string Artist,
        string Album,
        string? AlbumArtist,
        string? Genre,
        double DurationSeconds,
        string? CoverArtId,
        bool IsFavorite,
        int BitrateKbps,
        int SampleRateHz,
        int Channels,
        long FileSizeBytes,
        string? Codec);
}
