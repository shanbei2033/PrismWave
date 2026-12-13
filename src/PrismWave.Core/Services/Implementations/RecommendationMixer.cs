using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using static PrismWave_WinUI.Infrastructure.RecommendationIdentity;

namespace PrismWave_WinUI.Services.Implementations;

internal sealed record OnlineSuggestion(HomeTrackModel Track, bool Similar, string Seed, double Weight);

internal static class RecommendationMixer
{
    private enum Source { Similar, Artist, Genre, Discover }
    private sealed record Candidate(HomeTrackModel Track, string Key, string? Id, string Artist, Source Source, double Score, string? Detail)
    {
        public bool Matches(IReadOnlySet<string> keys) => keys.Contains(Key) || (Id is not null && keys.Contains(Id));
        public int LastSeen(IReadOnlyDictionary<string, int> recent) => Math.Max(recent.GetValueOrDefault(Key, -1),
            Id is null ? -1 : recent.GetValueOrDefault(Id, -1));
    }

    internal static RecommendationBatch Mix(RecommendationRequest request, MusicPreferences preferences,
        IReadOnlyList<OnlineSuggestion> online, IReadOnlyList<string[]> previous, int shuffleSeed)
    {
        var top = request.Top.Tracks.SelectMany(Keys).ToHashSet();
        var random = new Random(shuffleSeed);
        var pool = new List<Candidate>();
        void Offer(HomeTrackModel track, Source source, double weight, string? detail)
        {
            if (string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist)) return;
            var key = Key(track);
            var artist = Artist(track.Artist);
            var provider = OnlineProviderService.NormalizeProvider(track.Provider);
            if (artist.Length == 0 || provider is "youtube" or "bilivideo" or "bilibili") return;
            // The ordinary resolver must find a full source. Never cache signed URLs or catalog previews.
            var candidate = new Candidate(track with { AudioUrl = null }, key, ProviderKey(provider, track.ProviderTrackId),
                artist, source, weight + random.NextDouble(), detail);
            if (!candidate.Matches(top) && !candidate.Matches(preferences.Skipped)) pool.Add(candidate);
        }

        if (preferences.Personalized)
        {
            foreach (var suggestion in online)
            {
                var otherArtist = Artist(suggestion.Track.Artist) != Artist(suggestion.Seed);
                Offer(suggestion.Track, suggestion.Similar && otherArtist ? Source.Similar : Source.Artist,
                    suggestion.Weight, suggestion.Seed);
            }
        }
        foreach (var section in request.Sections)
        {
            var style = section.Id.StartsWith("style-", StringComparison.OrdinalIgnoreCase) ? section.Id[6..] : null;
            foreach (var song in section.Tracks)
            {
                var genre = style ?? Genres(song.Genre).FirstOrDefault();
                var track = style is null ? song : song with { Genre = style };
                var artistScore = preferences.Artists.GetValueOrDefault(Artist(song.Artist));
                var genreScore = genre is null ? 0 : preferences.Genres.GetValueOrDefault(genre);
                if (preferences.Personalized && artistScore > 0)
                    Offer(track, Source.Artist, artistScore, Primary(track.Artist));
                if (preferences.Personalized && genreScore > 0)
                    Offer(track, Source.Genre, genreScore, genre);
                Offer(track, Source.Discover, style is null ? 0 : 1, genre);
            }
        }

        var selected = new List<Candidate>(10);
        var keys = new HashSet<string>();
        var artists = new Dictionary<string, int>();
        var styles = new Dictionary<string, int>();
        var ranked = pool.OrderByDescending(c => c.Score).ToArray();
        var recent = previous.SelectMany((batch, i) => batch.Select(key => (key, i)))
            .GroupBy(p => p.key).ToDictionary(g => g.Key, g => g.Max(p => p.i));
        // First avoid all three previous batches. Relax the oldest batch first, never the chart or artist cap.
        for (var allow = -1; allow < previous.Count && selected.Count < 10; allow++)
        {
            foreach (var includeSaved in new[] { false, true })
            {
                var eligible = ranked.Where(c => c.LastSeen(recent) == allow
                    && c.Matches(preferences.Familiar) == includeSaved).ToArray();
                if (eligible.Length == 0) continue;
                void Take(Source source, int target)
                {
                    var options = eligible.Where(c => c.Source == source).ToList();
                    while (selected.Count < 10 && selected.Count(c => c.Source == source) < target)
                    {
                        var pick = options.Where(c => !c.Matches(keys) && artists.GetValueOrDefault(c.Artist) < 2)
                            .OrderBy(c => artists.ContainsKey(c.Artist))
                            .ThenBy(c => source == Source.Discover ? styles.GetValueOrDefault(c.Detail ?? "") : 0)
                            .FirstOrDefault();
                        if (pick is null) break;
                        keys.Add(pick.Key);
                        if (pick.Id is not null) keys.Add(pick.Id);
                        artists[pick.Artist] = artists.GetValueOrDefault(pick.Artist) + 1;
                        var style = pick.Detail ?? "";
                        styles[style] = styles.GetValueOrDefault(style) + 1;
                        selected.Add(pick);
                    }
                }
                Take(Source.Similar, 5);
                Take(Source.Artist, 3);
                Take(Source.Genre, 2);
                Take(Source.Genre, 10);
                Take(Source.Similar, 10);
                Take(Source.Artist, 10);
                Take(Source.Discover, 10);
            }
        }

        // Improve diversity without giving up a quota when an equivalent fresh artist is available.
        if (artists.Count < 6)
        {
            foreach (var alt in ranked.Where(c => !c.Matches(preferences.Familiar) && c.LastSeen(recent) < 0))
            {
                if (artists.Count >= 6) break;
                if (artists.ContainsKey(alt.Artist) || alt.Matches(keys)) continue;
                var index = selected.FindLastIndex(c => artists[c.Artist] > 1 && c.Source == alt.Source);
                if (index < 0) index = selected.FindLastIndex(c => artists[c.Artist] > 1);
                if (index < 0) break;
                var old = selected[index];
                artists[old.Artist]--;
                artists[alt.Artist] = 1;
                keys.Remove(old.Key);
                if (old.Id is not null) keys.Remove(old.Id);
                keys.Add(alt.Key);
                if (alt.Id is not null) keys.Add(alt.Id);
                selected[index] = alt;
            }
        }
        var reason = RecommendationReason.Discover;
        string? detail = null;
        if (preferences.Personalized)
        {
            var best = selected.Where(s => s.Source != Source.Discover && !string.IsNullOrWhiteSpace(s.Detail))
                .GroupBy(s => (Genre: s.Source == Source.Genre, s.Detail)).OrderByDescending(g => g.Count()).FirstOrDefault();
            reason = best is null ? RecommendationReason.Explore
                : preferences.HasSavedSongs ? RecommendationReason.Saved : RecommendationReason.Listening;
            if (best is not null && best.Count() >= 2)
            {
                reason = best.Key.Genre ? RecommendationReason.Genre : RecommendationReason.Artist;
                detail = best.Key.Detail;
            }
        }
        return new(selected.Select(c => c.Track).ToArray(), reason, detail);
    }
}
