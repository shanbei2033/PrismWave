using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using static PrismWave_WinUI.Infrastructure.RecommendationIdentity;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class MusicPreferenceService : IMusicPreferenceService
{
    public MusicPreferences Calculate(RecommendationRequest request, IReadOnlyList<ListeningEntry> history, DateOnly today)
    {
        var songs = new Dictionary<string, WeightedSong>();
        var familiar = new HashSet<string>();
        var skipped = new HashSet<string>();
        var played = new HashSet<string>();
        var artists = new Dictionary<string, double>();
        var genres = new Dictionary<string, double>();
        var styles = request.Sections.Where(s => s.Id.StartsWith("style-", StringComparison.OrdinalIgnoreCase))
            .SelectMany(s => s.Tracks.Select(t => (Song: Key(t), Genre: s.Id[6..])))
            .ToLookup(t => t.Song, t => t.Genre);

        void Add(MusicSeed song, double score)
        {
            var key = Key(song);
            if (songs.TryGetValue(key, out var old))
            {
                score += old.Score;
                song = song with { NeteaseId = song.NeteaseId ?? old.Song.NeteaseId,
                    Genre = song.Genre ?? old.Song.Genre, Seconds = song.Seconds > 0 ? song.Seconds : old.Song.Seconds };
            }
            songs[key] = new(song, score);
        }

        void AddSaved(IEnumerable<TrackModel> tracks, double points)
        {
            var counted = new HashSet<string>();
            foreach (var track in tracks)
            {
                if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist)) continue;
                var song = MusicSeed.FromTrack(track);
                var key = Key(song);
                familiar.Add(key);
                var id = ProviderKey(track.Provider, track.OnlineProviderTrackId);
                if (id is not null) familiar.Add(id);
                if (counted.Add(key) && (id is null || counted.Add(id))) Add(song, points);
            }
        }

        AddSaved(request.Favorites, 10);
        AddSaved(request.PlaylistTracks, 6);
        var hasSaved = familiar.Count > 0;
        foreach (var group in history.Where(e => today.DayNumber - e.Day.DayNumber is >= 0 and < 90)
                     .GroupBy(e => Key(e.Song)))
        {
            var recent = group.Where(e => today.DayNumber - e.Day.DayNumber < 7).ToArray();
            foreach (var entry in recent.Where(e => e.Points > 0))
            {
                familiar.Add(group.Key);
                if (ProviderKey("netease", entry.Song.NeteaseId) is { } id) familiar.Add(id);
            }
            if (group.Any(e => e.Points > 0)) played.Add(group.Key);
            var penalty = recent.Count(e => e.Skipped) >= 2 ? 4 : 0;
            if (penalty > 0)
            {
                skipped.Add(group.Key);
                foreach (var entry in recent.Where(e => e.Skipped))
                    if (ProviderKey("netease", entry.Song.NeteaseId) is { } id) skipped.Add(id);
            }
            var score = group.Sum(e => e.Points * Math.Pow(.5, (today.DayNumber - e.Day.DayNumber) / 30d));
            Add(group.Last().Song, score - penalty);
        }

        foreach (var (key, weighted) in songs)
        {
            var artist = Artist(weighted.Song.Artist);
            if (CanQuery(weighted.Song)) artists[artist] = artists.GetValueOrDefault(artist) + weighted.Score;
            foreach (var genre in Genres(weighted.Song.Genre).Concat(styles[key]).Distinct())
                genres[genre] = genres.GetValueOrDefault(genre) + weighted.Score;
        }

        var seeds = songs.Values.Where(s => s.Score > 0 && !skipped.Contains(Key(s.Song)) && CanQuery(s.Song))
            .OrderByDescending(s => s.Score).ThenBy(s => Key(s.Song), StringComparer.Ordinal).ToArray();
        return new(seeds, artists, genres, familiar, skipped, hasSaved || played.Count >= 3, hasSaved);
    }
}
