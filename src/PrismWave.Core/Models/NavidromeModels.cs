using System.Text.RegularExpressions;

namespace PrismWave_WinUI.Models;

/// <summary>
/// Persisted configuration for a Navidrome / OpenSubsonic server.
/// Passwords are never stored here; they live exclusively in <c>IProviderCredentialStore</c>.
/// </summary>
public sealed record NavidromeServerConfig(
    string Id,
    string Name,
    string BaseUrl,
    string Username,
    bool Enabled = true,
    bool SyncFavorites = true,
    bool CacheAudio = false);

/// <summary>
/// Runtime connection and synchronization status for a configured Navidrome server.
/// </summary>
public sealed record NavidromeServerStatus(
    string ServerId,
    string Name,
    string BaseUrl,
    bool Enabled,
    bool IsConnected,
    int TrackCount,
    DateTimeOffset? LastSyncedAt,
    string? ServerVersion,
    string? Error);

/// <summary>
/// Result of testing connectivity and authentication against a Subsonic / OpenSubsonic endpoint.
/// </summary>
public sealed record NavidromeConnectionTestResult(
    bool Success,
    string? ServerType,
    string? ServerVersion,
    string? ApiVersion,
    string? ErrorMessage);

/// <summary>
/// Aggregated result of synchronizing all enabled Navidrome servers.
/// </summary>
public sealed record NavidromeSyncResult(
    IReadOnlyList<TrackModel> Tracks,
    IReadOnlyList<NavidromeServerStatus> Statuses,
    IReadOnlyList<string> Warnings,
    string? FatalError);

/// <summary>
/// Stable logical identity and log-sanitization helpers for Navidrome / Subsonic tracks and artwork.
/// Logical URIs never contain server domains, ports, usernames, passwords, salts, or tokens.
/// </summary>
public static partial class NavidromeTrackIdentity
{
    public const string ProviderKey = "navidrome";
    public const string TrackScheme = "subsonic";
    public const string CoverScheme = "subsonic-cover";

    private const string TrackPrefix = TrackScheme + "://";
    private const string CoverPrefix = CoverScheme + "://";
    private const string SongSegment = "/song/";

    private static readonly HashSet<string> PlaceholderMetadataValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "Unknown Artist",
        "Unknown Album",
        "未知艺术家",
        "未知专辑",
        "群星"
    };

    private static readonly HashSet<string> SensitiveQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "u",
        "t",
        "s",
        "p",
        "password",
        "token",
        "salt",
        "apikey",
        "api_key",
        "auth",
        "authorization",
        "cookie",
        "secret",
        "key"
    };

    [GeneratedRegex(
        @"(?<prefix>[?&])(?:u|t|s|p|password|token|salt|apikey|api_key|auth|authorization|cookie|secret|key)=[^&#\s]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveQueryParamRegex();

    [GeneratedRegex(@"[?&]+$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingQuerySeparatorRegex();

    /// <summary>
    /// Creates the credential store key (<c>navidrome:{serverId}</c>) for a server.
    /// </summary>
    public static string CreateCredentialKey(string serverId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        return $"{ProviderKey}:{serverId.Trim()}";
    }

    /// <summary>
    /// Creates the permanent stable track ID (<c>navidrome:{serverId}:{songId}</c>).
    /// </summary>
    public static string CreateTrackId(string serverId, string songId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        ArgumentException.ThrowIfNullOrWhiteSpace(songId);
        return $"{ProviderKey}:{serverId.Trim()}:{songId.Trim()}";
    }

    /// <summary>
    /// Creates the permanent stable track path (<c>subsonic://{serverId}/song/{songId}</c>).
    /// </summary>
    public static string CreateTrackPath(string serverId, string songId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        ArgumentException.ThrowIfNullOrWhiteSpace(songId);
        return $"{TrackPrefix}{Uri.EscapeDataString(serverId.Trim())}{SongSegment}{Uri.EscapeDataString(songId.Trim())}";
    }

    /// <summary>
    /// Creates the permanent stable cover URI (<c>subsonic-cover://{serverId}/{coverArtId}</c>),
    /// or <see langword="null"/> when <paramref name="coverArtId"/> is empty.
    /// </summary>
    public static string? CreateCoverUri(string serverId, string? coverArtId)
    {
        if (string.IsNullOrWhiteSpace(serverId) || string.IsNullOrWhiteSpace(coverArtId))
        {
            return null;
        }

        return $"{CoverPrefix}{Uri.EscapeDataString(serverId.Trim())}/{Uri.EscapeDataString(coverArtId.Trim())}";
    }

    /// <summary>
    /// Determines whether the given track belongs to a Navidrome / Subsonic server.
    /// </summary>
    public static bool IsNavidromeTrack(TrackModel? track) =>
        track is not null
        && (TryParseTrackPath(track.Path, out _, out _)
            || string.Equals(track.Provider, ProviderKey, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Parses a logical track path of the form <c>subsonic://{serverId}/song/{songId}</c>.
    /// </summary>
    public static bool TryParseTrackPath(string? path, out string serverId, out string songId)
    {
        serverId = string.Empty;
        songId = string.Empty;

        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var trimmed = path.Trim();
        if (!trimmed.StartsWith(TrackPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var remainder = trimmed[TrackPrefix.Length..];
        if (remainder.IndexOfAny(['?', '#']) >= 0)
        {
            return false;
        }

        var slashIndex = remainder.IndexOf('/');
        if (slashIndex <= 0)
        {
            return false;
        }

        var rawServerId = remainder[..slashIndex];
        var afterServer = remainder[slashIndex..];
        if (!afterServer.StartsWith(SongSegment, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rawSongId = afterServer[SongSegment.Length..];
        if (rawSongId.Length == 0)
        {
            return false;
        }

        var decodedServerId = Uri.UnescapeDataString(rawServerId).Trim();
        var decodedSongId = Uri.UnescapeDataString(rawSongId).Trim();
        if (decodedServerId.Length == 0 || decodedSongId.Length == 0)
        {
            return false;
        }

        serverId = decodedServerId;
        songId = decodedSongId;
        return true;
    }

    /// <summary>
    /// Parses a logical cover URI of the form <c>subsonic-cover://{serverId}/{coverArtId}</c>.
    /// </summary>
    public static bool TryParseCoverUri(string? coverPath, out string serverId, out string coverArtId)
    {
        serverId = string.Empty;
        coverArtId = string.Empty;

        if (string.IsNullOrWhiteSpace(coverPath))
        {
            return false;
        }

        var trimmed = coverPath.Trim();
        if (!trimmed.StartsWith(CoverPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var remainder = trimmed[CoverPrefix.Length..];
        if (remainder.IndexOfAny(['?', '#']) >= 0)
        {
            return false;
        }

        var slashIndex = remainder.IndexOf('/');
        if (slashIndex <= 0 || slashIndex >= remainder.Length - 1)
        {
            return false;
        }

        var rawServerId = remainder[..slashIndex];
        var rawCoverArtId = remainder[(slashIndex + 1)..];
        var decodedServerId = Uri.UnescapeDataString(rawServerId).Trim();
        var decodedCoverArtId = Uri.UnescapeDataString(rawCoverArtId).Trim();
        if (decodedServerId.Length == 0 || decodedCoverArtId.Length == 0)
        {
            return false;
        }

        serverId = decodedServerId;
        coverArtId = decodedCoverArtId;
        return true;
    }

    /// <summary>
    /// Determines whether a metadata value is empty or a known placeholder such as
    /// <c>[Unknown Artist]</c>, <c>[Unknown Album]</c>, <c>Unknown Artist</c>, <c>Unknown Album</c>,
    /// <c>未知艺术家</c>, <c>未知专辑</c>, or <c>群星</c> (case-insensitive, optional square brackets).
    /// </summary>
    public static bool IsPlaceholderMetadata(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var normalized = value.Trim();
        if (normalized.Length >= 2 && normalized[0] == '[' && normalized[^1] == ']')
        {
            normalized = normalized[1..^1].Trim();
        }

        return normalized.Length == 0 || PlaceholderMetadataValues.Contains(normalized);
    }

    /// <summary>
    /// Trims metadata and returns <see cref="string.Empty"/> if the value is empty or a known placeholder.
    /// </summary>
    public static string CleanMetadata(string? value) =>
        IsPlaceholderMetadata(value) ? string.Empty : value!.Trim();

    /// <summary>
    /// Validates and normalizes a Navidrome server base URL, preserving reverse-proxy subpaths
    /// while rejecting non-HTTP(S) schemes and embedded credentials.
    /// </summary>
    public static bool TryNormalizeBaseUrl(string? rawUrl, out string normalizedUrl, out string? error)
    {
        normalizedUrl = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            error = "服务器地址不能为空。";
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            error = "服务器地址格式无效，请输入以 http:// 或 https:// 开头的完整地址。";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "不支持的服务器地址协议，仅支持 http:// 或 https://。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host) || uri.HostNameType == UriHostNameType.Unknown)
        {
            error = "服务器地址缺少有效的主机名或 IP 地址。";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "服务器地址不能包含用户名或密码，请使用账号密码输入框填写。";
            return false;
        }

        var normalized = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            error = "服务器地址格式无效。";
            return false;
        }

        normalizedUrl = normalized;
        return true;
    }

    /// <summary>
    /// Removes sensitive query parameters (<c>u</c>, <c>t</c>, <c>s</c>, <c>p</c>, etc.)
    /// and embedded userinfo from URLs before logging or displaying diagnostics.
    /// </summary>
    public static string SanitizeUrlForLog(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        var trimmed = url.Trim();
        if (TryParseTrackPath(trimmed, out _, out _) || TryParseCoverUri(trimmed, out _, out _))
        {
            return trimmed;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            if (uri.IsFile && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.UserInfo))
            {
                return trimmed;
            }

            var builder = new UriBuilder(uri)
            {
                UserName = string.Empty,
                Password = string.Empty
            };

            if (uri.IsDefaultPort)
            {
                builder.Port = -1;
            }

            if (!string.IsNullOrEmpty(uri.Query))
            {
                var safePairs = new List<string>();
                foreach (var segment in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var eqIndex = segment.IndexOf('=');
                    var rawKey = eqIndex >= 0 ? segment[..eqIndex] : segment;
                    var decodedKey = Uri.UnescapeDataString(rawKey).Trim();
                    if (decodedKey.Length == 0 || SensitiveQueryKeys.Contains(decodedKey))
                    {
                        continue;
                    }

                    safePairs.Add(segment);
                }

                builder.Query = safePairs.Count > 0 ? string.Join('&', safePairs) : string.Empty;
            }

            return builder.Uri.AbsoluteUri;
        }

        // Defense-in-depth fallback for relative paths or arbitrary strings containing query tokens.
        var stripped = SensitiveQueryParamRegex().Replace(trimmed, match => match.Groups["prefix"].Value == "?" ? "?" : string.Empty);
        stripped = stripped.Replace("?&", "?", StringComparison.Ordinal);
        while (stripped.Contains("&&", StringComparison.Ordinal))
        {
            stripped = stripped.Replace("&&", "&", StringComparison.Ordinal);
        }

        return TrailingQuerySeparatorRegex().Replace(stripped, string.Empty);
    }
}
