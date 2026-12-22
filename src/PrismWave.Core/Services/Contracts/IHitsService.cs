using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Contracts;

public interface IHitsService
{
    HitsStateSnapshot Current { get; }
    event EventHandler? StateChanged;
    IReadOnlyList<PrismRadioChannelModel> Channels => Array.Empty<PrismRadioChannelModel>();
    string CurrentChannelId => "curated-fm";
    Task RefreshAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default);
    void UpdatePosition(DateTimeOffset nowUtc);

    async Task<HitsStateSnapshot> SelectChannelAsync(
        string channelId,
        CancellationToken cancellationToken = default)
    {
        await RefreshAsync(nowUtc: null, cancellationToken: cancellationToken).ConfigureAwait(false);
        return Current;
    }

    Task<bool> RefreshCloudCatalogIfNeededAsync(
        bool force = false,
        CancellationToken cancellationToken = default)
        => Task.FromResult(false);
}
