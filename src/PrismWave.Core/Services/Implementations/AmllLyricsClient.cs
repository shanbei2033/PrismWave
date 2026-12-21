using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

internal sealed class AmllLyricsClient(HttpClient http, Func<bool> enabled)
{
    private readonly object _gate = new();
    private DateTimeOffset _retryAt;
    private int _failures;

    private sealed record Entry(string Id, string[] Titles, string[] Artists, string[] Albums,
        string[] Mids, string[] NcmIds, string[] Isrcs, string[] AppleIds, string[] Authors, string[] Names)
    {
        public static Entry Read(JsonElement item)
        {
            string[] Values(string key) => item.TryGetProperty(key, out var array) && array.ValueKind == JsonValueKind.Array
                ? array.EnumerateArray().Where(x => x.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    .Select(x => x.ToString().Trim()).Where(s => s.Length > 0).ToArray() : [];
            var id = item.GetProperty("id").ToString();
            if (!ValidId(id)) throw new InvalidDataException();
            return new(id, Values("musicNames"), Values("artistNames"), Values("albumNames"),
                Values("qqMusicIds"), Values("ncmMusicIds"), Values("isrcs"), Values("appleMusicIds"),
                Values("authorIds"), Values("authorUsernames"));
        }
    }

    private static bool ValidId(string id) => id.All(char.IsAsciiDigit) && long.TryParse(id, out var n) && n is > 0 and <= 9007199254740991;

    internal static bool ValidAppleMusicId(string? id) =>
        !string.IsNullOrEmpty(id)
        && id.Length is >= 1 and <= 20
        && id[0] is >= '1' and <= '9'
        && id.All(char.IsAsciiDigit);

    internal static string Title(TrackModel track)
    {
        var title = track.Title.Trim();
        if (title.Length == 0 && !track.IsRemote && !track.Path.Contains("://")) title = track.FileName;
        if (title.Contains("://")) return "";
        if (Path.IsPathRooted(title) || title.Contains('\\')) title = Path.GetFileName(title);
        title = Regex.Replace(title, @"\.(flac|mp3|wav|m4a|aac|opus|ogg|wma|ape|alac|aiff|dsf)$", "", RegexOptions.IgnoreCase);
        return Regex.Replace(title, @"^(?:\d{1,2}\s*[-._、]\s+|\d{1,2}[-._、](?=[^\d\s])|0\d\s+)(?=\S)", "");
    }

    private static string Artist(TrackModel track) => track.Artist.Trim().ToLowerInvariant() is "unknown artist" or "未知艺术家" or "未知歌手"
        ? "" : track.Artist.Trim();

    internal static string? ExtractQqMid(TrackModel track)
    {
        if (track.Provider.ToLowerInvariant() is not ("qq" or "qqmusic" or "qq music"))
        {
            return null;
        }

        foreach (var key in new[] { track.OnlineProviderTrackId, track.OnlineCandidateKey, track.Id, track.Path })
        {
            if (string.IsNullOrWhiteSpace(key)) continue;
            var pattern = key == track.OnlineProviderTrackId ? @"^([a-z0-9]{14})$" : @"^(?:qq:|online://qq/)([a-z0-9]{14})$";
            var match = Regex.Match(key, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success || !match.Groups[1].Value.Any(char.IsAsciiLetter)) continue;
            return match.Groups[1].Value;
        }

        return null;
    }

    private async Task<Entry[]> SearchAsync(string query, CancellationToken token)
    {
        var data = await RequestAsync("search?" + query + "&pageSize=5", token);
        if (data is null || !data.Value.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return items.EnumerateArray().Take(5)
            .Select(Entry.Read).Where(e => e.Titles.Length > 0).DistinctBy(e => e.Id).ToArray();
    }

    public async Task<IReadOnlyList<LyricsSearchResultModel>> SearchManualAsync(string query, CancellationToken token) =>
        (await SearchAsync("q=" + Uri.EscapeDataString(query), token)).Select(e => new LyricsSearchResultModel(
            e.Id, e.Titles[0], string.Join(" / ", e.Artists), e.Albums.FirstOrDefault() ?? "", 0, null, null, "AMLL")).ToArray();

    public Task<LyricsDocumentModel?> GetByIdAsync(string id, CancellationToken token) => ValidId(id)
        ? GetAsync("id", id, token) : Task.FromResult<LyricsDocumentModel?>(null);

    public async Task<LyricsDocumentModel?> FindAsync(
        TrackModel track,
        string? ncmId,
        string? entryId,
        CancellationToken token,
        ItunesCatalogService? itunes = null)
    {
        if (entryId != null && await GetByIdAsync(entryId, token) is { } known) return known;
        var mid = ExtractQqMid(track);
        var direct = mid != null ? await GetAsync("qqMusicId", mid, token)
            : ncmId != null ? await GetAsync("ncmMusicId", ncmId, token) : null;
        if (direct != null && MatchesDuration(track, direct)) return direct;

        var title = track.Title;
        if (title.Length == 0) return null;
        var artist = Artist(track);

        ItunesTrackIdentity? itunesIdentity = null;
        if (itunes is not null)
        {
            itunesIdentity = await TryLookupItunesAsync(itunes, track, title, artist, token);
            if (itunesIdentity?.AppleMusicIds is { Count: > 0 } appleIds)
            {
                foreach (var appleId in appleIds.Where(ValidAppleMusicId).Distinct(StringComparer.Ordinal).Take(3))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var appleHit = await GetAsync("appleMusicId", appleId, token);
                        if (appleHit != null && MatchesDuration(track, appleHit))
                        {
                            return appleHit;
                        }
                    }
                    catch (InvalidDataException)
                    {
                        // Ignore a mismatched or malformed single Apple Music ID entry and continue probing.
                    }
                }
            }
        }

        var searchPlans = BuildSearchPlans(title, artist, itunesIdentity);
        foreach (var (planTitle, planArtist) in searchPlans)
        {
            token.ThrowIfCancellationRequested();
            var doc = await SearchAndResolveAsync(track, planTitle, planArtist, mid, ncmId, entryId, itunesIdentity, token);
            if (doc != null)
            {
                return doc;
            }
        }

        return null;
    }

    private static List<(string Title, string Artist)> BuildSearchPlans(
        string title,
        string artist,
        ItunesTrackIdentity? itunesIdentity)
    {
        var plans = new List<(string Title, string Artist)>(3);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? t, string? a)
        {
            var cleanTitle = t?.Trim() ?? string.Empty;
            if (cleanTitle.Length == 0) return;
            var cleanArtist = a?.Trim() ?? string.Empty;
            if (seen.Add($"{cleanTitle}\0{cleanArtist}"))
            {
                plans.Add((cleanTitle, cleanArtist));
            }
        }

        TryAdd(title, artist);
        var simpTitle = ChineseScriptNormalizer.ToSimplified(title);
        var simpArtist = ChineseScriptNormalizer.ToSimplified(artist);
        TryAdd(simpTitle, simpArtist);

        if (itunesIdentity is not null && !string.IsNullOrWhiteSpace(itunesIdentity.LocalizedTitle))
        {
            var locTitle = ChineseScriptNormalizer.ToSimplified(itunesIdentity.LocalizedTitle);
            var locArtist = !string.IsNullOrWhiteSpace(itunesIdentity.LocalizedArtist)
                ? ChineseScriptNormalizer.ToSimplified(itunesIdentity.LocalizedArtist)
                : simpArtist;
            TryAdd(locTitle, locArtist);
        }

        return plans;
    }

    private async Task<LyricsDocumentModel?> SearchAndResolveAsync(
        TrackModel track,
        string searchTitle,
        string searchArtist,
        string? mid,
        string? ncmId,
        string? entryId,
        ItunesTrackIdentity? itunesIdentity,
        CancellationToken token)
    {
        var query = "musicName=" + Uri.EscapeDataString(searchTitle);
        if (searchArtist.Length > 0) query += "&artistName=" + Uri.EscapeDataString(searchArtist);
        var entries = await SearchAsync(query, token);
        if (entries.Length == 0) return null;

        var appleIdSet = itunesIdentity?.AppleMusicIds is { Count: > 0 } ids
            ? new HashSet<string>(ids.Where(ValidAppleMusicId), StringComparer.Ordinal)
            : null;

        bool ExactId(Entry e) =>
            (mid != null && e.Mids.Contains(mid))
            || (ncmId != null && e.NcmIds.Contains(ncmId))
            || (appleIdSet != null && e.AppleIds.Any(appleIdSet.Contains));

        var version = LyricsTextMatcher.ExtractVersionTags(searchTitle);
        var targetFull = LyricsTextMatcher.NormalizeFull(searchTitle);
        var targetCore = LyricsTextMatcher.NormalizeKey(searchTitle);
        var allowCoreMatch = searchArtist.Length > 0 && targetCore.Length > 0;

        bool SameTitle(Entry e)
        {
            if (e.Titles.Any(t =>
                !LyricsTextMatcher.ExtractVersionTags(t).SetEquals(version)
                || LyricsTextMatcher.HasMismatchedEditionTag(searchTitle, track.Album, t)))
            {
                return false;
            }

            return e.Titles.Any(t =>
                LyricsService.IsExactIdentity(searchTitle, t)
                || (targetFull.Length > 0 && LyricsTextMatcher.NormalizeFull(t) == targetFull)
                || (allowCoreMatch && LyricsTextMatcher.NormalizeKey(t) == targetCore));
        }

        bool SameAlbum(Entry e) => !string.IsNullOrWhiteSpace(track.Album)
            && e.Albums.Any(a => LyricsService.IsExactIdentity(track.Album, a));

        bool SameArtist(Entry e)
        {
            if (e.Artists.Length == 0) return false;
            var joined = string.Join(" / ", e.Artists);
            return e.Artists.Any(a => LyricsService.IsExactIdentity(searchArtist, a))
                || LyricsService.IsCompatibleArtistEntity(searchArtist, joined);
        }

        var matches = entries.Where(e => ExactId(e) || (SameTitle(e) && (searchArtist.Length == 0 || SameArtist(e))
            && (mid == null || e.Mids.Length == 0) && (ncmId == null || e.NcmIds.Length == 0)))
            .OrderByDescending(ExactId).ThenByDescending(SameAlbum).ToArray();
        if (matches.Length == 0) return null;

        var first = matches[0];
        if (!ExactId(first) && matches.Skip(1).Any(e => SameAlbum(e) == SameAlbum(first)
            && !e.Mids.Intersect(first.Mids).Any()
            && !e.NcmIds.Intersect(first.NcmIds).Any()
            && !e.Isrcs.Intersect(first.Isrcs).Any()
            && !e.AppleIds.Intersect(first.AppleIds).Any()))
        {
            return null;
        }

        LyricsDocumentModel? fallback = null;
        foreach (var match in matches.Where(e => ExactId(e) == ExactId(first) && SameAlbum(e) == SameAlbum(first)).Take(2))
        {
            if (match.Id == entryId) continue;
            var doc = await GetByIdAsync(match.Id, token);
            if (doc == null || !MatchesDuration(track, doc)) continue;
            if (doc.HasTimedSegments) return doc;
            fallback ??= doc;
        }

        return fallback;
    }

    private static bool MatchesDuration(TrackModel track, LyricsDocumentModel doc)
    {
        if (track.DurationSeconds <= 0 || doc.Lines.Count == 0)
        {
            return true;
        }

        return doc.Lines[^1].TimeSeconds <= track.DurationSeconds + 15.0;
    }

    private static async Task<ItunesTrackIdentity?> TryLookupItunesAsync(
        ItunesCatalogService itunes,
        TrackModel track,
        string title,
        string artist,
        CancellationToken token)
    {
        try
        {
            return await itunes.LookupIdentityAsync(
                title,
                artist.Length > 0 ? artist : null,
                string.IsNullOrWhiteSpace(track.Album) ? null : track.Album,
                track.DurationSeconds > 0 ? track.DurationSeconds : null,
                token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<LyricsDocumentModel?> GetAsync(string field, string value, CancellationToken token)
    {
        if (await RequestAsync($"get?{field}={Uri.EscapeDataString(value)}", token).ConfigureAwait(false) is not { } data) return null;
        var entry = Entry.Read(data);
        if ((field == "id" && entry.Id != value)
            || (field == "qqMusicId" && entry.Mids.Length > 0 && !entry.Mids.Contains(value))
            || (field == "ncmMusicId" && entry.NcmIds.Length > 0 && !entry.NcmIds.Contains(value))
            || (field == "appleMusicId" && entry.AppleIds.Length > 0 && !entry.AppleIds.Contains(value))
            || !data.TryGetProperty("format", out var formatEl) || formatEl.GetString() != "ttml"
            || !data.TryGetProperty("lyrics", out var lyricsEl) || lyricsEl.GetString() is not { Length: > 0 } xml)
            throw new InvalidDataException();
        var doc = AmllTtmlParser.Parse(xml);
        if (doc.IsEmpty) throw new InvalidDataException();
        return doc with { EntryId = entry.Id, AuthorIds = entry.Authors, AuthorUsernames = entry.Names };
    }

    private async Task<JsonElement?> RequestAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
            if (!enabled() || DateTimeOffset.UtcNow < _retryAt) throw new HttpRequestException("AMLL unavailable");
        try
        {
            using var response = await http.GetAsync("https://api.amll.dev/v1/lyrics/" + path,
                HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            JsonDocument? json = null;
            if (response.IsSuccessStatusCode)
            {
                await response.Content.LoadIntoBufferAsync(2_097_152, token);
                json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
            }

            using (json)
            {
                if (json != null)
                {
                    if (json.RootElement.ValueKind != JsonValueKind.Object
                        || !json.RootElement.TryGetProperty("status", out var statusEl)
                        || !statusEl.TryGetInt32(out status))
                    {
                        throw new InvalidDataException("Unexpected AMLL JSON payload.");
                    }
                }

                if (status == 404) return null;
                if (status != 200)
                {
                    var delay = response.Headers.RetryAfter;
                    if (status == 429 || status >= 500 || delay != null)
                        BackOff(delay?.Date ?? (DateTimeOffset.UtcNow + delay?.Delta));
                    throw new HttpRequestException("AMLL unavailable", null, (HttpStatusCode)status);
                }

                lock (_gate) _failures = 0;
                if (!json!.RootElement.TryGetProperty("data", out var dataEl))
                {
                    throw new InvalidDataException("Missing AMLL data payload.");
                }

                return dataEl.Clone();
            }
        }
        catch (HttpRequestException ex) when (!token.IsCancellationRequested && ex.StatusCode is null)
        {
            BackOff(null);
            throw;
        }
    }

    private void BackOff(DateTimeOffset? retry)
    {
        lock (_gate)
        {
            var next = retry ?? DateTimeOffset.UtcNow.AddSeconds(1 << Math.Min(6, _failures++));
            if (next > _retryAt) _retryAt = next;
        }
    }
}
