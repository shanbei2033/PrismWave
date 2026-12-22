using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Contracts;

/// <summary>
/// Protocol client, credential manager, and local index cache for Navidrome / OpenSubsonic servers.
/// </summary>
public interface INavidromeService
{
    IReadOnlyList<NavidromeServerConfig> Servers { get; }

    IReadOnlyList<NavidromeServerStatus> ServerStatuses { get; }

    event EventHandler? ServersChanged;

    Task<NavidromeConnectionTestResult> TestConnectionAsync(
        string baseUrl,
        string username,
        string password,
        CancellationToken ct = default);

    Task<NavidromeConnectionTestResult> TestConnectionAsync(
        string serverId,
        string baseUrl,
        string username,
        string? newPassword,
        CancellationToken ct = default) =>
        TestConnectionAsync(baseUrl, username, newPassword ?? string.Empty, ct);

    Task<NavidromeServerConfig> SaveServerAsync(
        NavidromeServerConfig config,
        string? newPassword,
        CancellationToken ct = default);

    Task RemoveServerAsync(string serverId, CancellationToken ct = default);

    Task SetServerEnabledAsync(string serverId, bool enabled, CancellationToken ct = default);

    Task<IReadOnlyList<TrackModel>> LoadCachedTracksAsync(CancellationToken ct = default);

    Task<NavidromeSyncResult> SyncAllAsync(
        IProgress<LibraryScanProgress>? progress = null,
        CancellationToken ct = default);

    Task<Uri?> BuildStreamUriAsync(string serverId, string songId, CancellationToken ct = default);

    Task<Uri?> BuildCoverArtUriAsync(
        string serverId,
        string coverArtId,
        int? maxEdge = null,
        CancellationToken ct = default);

    Task<string?> TryGetServerLyricsAsync(
        string serverId,
        string songId,
        string? artist,
        string? title,
        CancellationToken ct = default);

    Task<bool> SetStarredAsync(
        string serverId,
        string songId,
        bool starred,
        CancellationToken ct = default);

    bool ShouldCacheAudio(string serverId);

    string? GetServerDisplayName(string serverId);
}
