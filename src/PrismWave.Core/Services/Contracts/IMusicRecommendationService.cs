using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Contracts;

public interface IListeningHistoryService
{
    void Select(TrackModel? track, bool manual);
    void Sample(double position, double duration, bool playing);
    void ResetPosition();
    Task<IReadOnlyList<ListeningEntry>> ReadAsync();
    Task ClearAsync();
}

public interface IMusicPreferenceService
{
    MusicPreferences Calculate(RecommendationRequest request, IReadOnlyList<ListeningEntry> history, DateOnly today);
}

public interface IRecommendationSource
{
    Task<IReadOnlyList<OnlineProviderTrackModel>> SimilarAsync(MusicSeed seed, CancellationToken cancellationToken);
    Task<IReadOnlyList<OnlineProviderTrackModel>> ByArtistAsync(string artist, CancellationToken cancellationToken);
}

public interface IMusicRecommendationService
{
    IAsyncEnumerable<RecommendationBatch> RecommendAsync(RecommendationRequest request, CancellationToken cancellationToken);
    Task ClearAsync();
}
