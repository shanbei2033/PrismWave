using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Contracts;

public sealed record AutomaticTrackMetadata(
    string? CoverUrl,
    string? Artist,
    string? Album)
{
    public bool HasAny =>
        !string.IsNullOrWhiteSpace(CoverUrl)
        || !string.IsNullOrWhiteSpace(Artist)
        || !string.IsNullOrWhiteSpace(Album);
}

public interface ICoverService
{
    event EventHandler<CoverChangedEventArgs>? CoverChanged;

    string? ResolveCoverPath(TrackModel track);

    Task<IReadOnlyList<CoverSearchResultModel>> SearchOnlineCoversAsync(
        TrackModel track,
        string query,
        CancellationToken cancellationToken = default);

    Task<string> ApplyOnlineCoverAsync(
        TrackModel track,
        CoverSearchResultModel result,
        CancellationToken cancellationToken = default);

    Task<string?> TryResolveAutomaticCoverUrlAsync(
        TrackModel track,
        CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

    Task<AutomaticTrackMetadata?> TryResolveAutomaticMetadataAsync(
        TrackModel track,
        CancellationToken cancellationToken = default) => Task.FromResult<AutomaticTrackMetadata?>(null);

    Task<string?> TryRescueCoverUrlAsync(
        TrackModel track,
        CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}
