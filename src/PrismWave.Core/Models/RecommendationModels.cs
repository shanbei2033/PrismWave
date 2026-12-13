using PrismWave_WinUI.Infrastructure;

namespace PrismWave_WinUI.Models;

// Only the metadata needed for matching. Never persist a TrackModel, its path or playback credentials here.
public sealed record MusicSeed(string Title, string Artist, string? Genre, string? NeteaseId, double Seconds)
{
    public static MusicSeed FromTrack(TrackModel track)
    {
        var id = string.Equals(track.Provider, "netease", StringComparison.OrdinalIgnoreCase)
            ? track.OnlineProviderTrackId : null;
        if (string.IsNullOrWhiteSpace(id) && track.Path?.StartsWith("online://netease/", StringComparison.OrdinalIgnoreCase) == true)
            id = track.Path["online://netease/".Length..];
        return new(track.Title.Trim(), track.Artist.Trim(), track.Genre,
            long.TryParse(id, out var numericId) && numericId > 0 ? numericId.ToString() : null,
            track.DurationSeconds > 0 ? track.DurationSeconds : TrackDuration.ParseSeconds(track.Duration));
    }
}

public sealed record ListeningEntry(MusicSeed Song, DateOnly Day, int Points, bool Skipped);
public sealed record WeightedSong(MusicSeed Song, double Score);
public sealed record MusicPreferences(
    IReadOnlyList<WeightedSong> Seeds, IReadOnlyDictionary<string, double> Artists,
    IReadOnlyDictionary<string, double> Genres, IReadOnlySet<string> Familiar,
    IReadOnlySet<string> Skipped, bool Personalized, bool HasSavedSongs);

public sealed record RecommendationRequest(
    HomeSectionModel Top, IReadOnlyList<HomeSectionModel> Sections,
    IReadOnlyList<TrackModel> Favorites, IReadOnlyList<TrackModel> PlaylistTracks,
    bool Online, bool NextBatch = false, bool Refresh = false);

public enum RecommendationReason { Discover, Saved, Listening, Artist, Genre, Explore }
public sealed record RecommendationBatch(
    IReadOnlyList<HomeTrackModel> Tracks, RecommendationReason Reason, string? Detail = null);
