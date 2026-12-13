using System.Runtime.CompilerServices;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Contracts;

public interface IOnlineSearchService
{
    Task<IReadOnlyList<SearchResultModel>> SearchAsync(string query, CancellationToken cancellationToken = default);

    async IAsyncEnumerable<IReadOnlyList<SearchResultModel>> SearchOnlineBatchesAsync(
        string query,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(query))
        {
            yield break;
        }

        var results = await SearchAsync(query, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var online = results.Where(result => !result.IsLocal).ToList();
        if (online.Count > 0)
        {
            yield return online;
        }
    }

    async Task<IReadOnlyList<SearchResultModel>> SearchLocalAsync(
        string query,
        CancellationToken cancellationToken = default) =>
        (await SearchAsync(query, cancellationToken)).Where(result => result.IsLocal).ToList();

    async Task<IReadOnlyList<SearchResultModel>> SearchProviderAsync(
        string query,
        string provider,
        CancellationToken cancellationToken = default) =>
        (await SearchAsync(query, cancellationToken))
            .Where(result => string.Equals(result.ProviderKey, provider, StringComparison.OrdinalIgnoreCase))
            .ToList();
}
