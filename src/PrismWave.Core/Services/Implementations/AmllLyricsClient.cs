using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

internal sealed class AmllLyricsClient(HttpClient http, Func<bool> enabled)
{
    private readonly object _gate = new();
    private DateTimeOffset _retryAt;
    private int _failures;

    private sealed record Entry(string Id, string[] Titles, string[] Artists, string[] Albums,
        string[] Mids, string[] NcmIds, string[] Isrcs, string[] Authors, string[] Names)
    {
        public static Entry Read(JsonElement item)
        {
            string[] Values(string key) => item.TryGetProperty(key, out var array) && array.ValueKind == JsonValueKind.Array
                ? array.EnumerateArray().Where(x => x.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    .Select(x => x.ToString().Trim()).Where(s => s.Length > 0).ToArray() : [];
            var id = item.GetProperty("id").ToString();
            if (!ValidId(id)) throw new InvalidDataException();
            return new(id, Values("musicNames"), Values("artistNames"), Values("albumNames"),
                Values("qqMusicIds"), Values("ncmMusicIds"), Values("isrcs"), Values("authorIds"), Values("authorUsernames"));
        }
    }

    private static bool ValidId(string id) => id.All(char.IsAsciiDigit) && long.TryParse(id, out var n) && n is > 0 and <= 9007199254740991;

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

    private async Task<Entry[]> SearchAsync(string query, CancellationToken token)
    {
        var data = await RequestAsync("search?" + query + "&pageSize=5", token);
        return data is null ? [] : data.Value.GetProperty("items").EnumerateArray().Take(5)
            .Select(Entry.Read).Where(e => e.Titles.Length > 0).DistinctBy(e => e.Id).ToArray();
    }

    public async Task<IReadOnlyList<LyricsSearchResultModel>> SearchManualAsync(string query, CancellationToken token) =>
        (await SearchAsync("q=" + Uri.EscapeDataString(query), token)).Select(e => new LyricsSearchResultModel(
            e.Id, e.Titles[0], string.Join(" / ", e.Artists), e.Albums.FirstOrDefault() ?? "", 0, null, null, "AMLL")).ToArray();

    public Task<LyricsDocumentModel?> GetByIdAsync(string id, CancellationToken token) => ValidId(id)
        ? GetAsync("id", id, token) : Task.FromResult<LyricsDocumentModel?>(null);

    public async Task<LyricsDocumentModel?> FindAsync(TrackModel track, string? ncmId, string? entryId, CancellationToken token)
    {
        if (entryId != null && await GetByIdAsync(entryId, token) is { } known) return known;
        string? mid = null;
        if (track.Provider.ToLowerInvariant() is "qq" or "qqmusic" or "qq music")
        {
            foreach (var key in new[] { track.OnlineProviderTrackId, track.OnlineCandidateKey, track.Id, track.Path })
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                var pattern = key == track.OnlineProviderTrackId ? @"^([a-z0-9]{14})$" : @"^(?:qq:|online://qq/)([a-z0-9]{14})$";
                var match = Regex.Match(key, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!match.Success || !match.Groups[1].Value.Any(char.IsAsciiLetter)) continue;
                mid = match.Groups[1].Value;
                break;
            }
        }
        var direct = mid != null ? await GetAsync("qqMusicId", mid, token)
            : ncmId != null ? await GetAsync("ncmMusicId", ncmId, token) : null;
        if (direct != null) return direct;

        var title = track.Title;
        if (title.Length == 0) return null;
        var artist = Artist(track);
        var query = "musicName=" + Uri.EscapeDataString(title);
        if (artist.Length > 0) query += "&artistName=" + Uri.EscapeDataString(artist);
        var entries = await SearchAsync(query, token);
        bool ExactId(Entry e) => (mid != null && e.Mids.Contains(mid)) || (ncmId != null && e.NcmIds.Contains(ncmId));
        var version = VersionTags(title);
        bool SameTitle(Entry e) => e.Titles.Any(t => LyricsService.IsExactIdentity(title, t))
            && e.Titles.All(t => VersionTags(t).SetEquals(version));
        bool SameAlbum(Entry e) => e.Albums.Any(a => LyricsService.IsExactIdentity(track.Album, a));
        bool SameArtist(Entry e) => e.Artists.Any(a => LyricsService.IsExactIdentity(artist, a))
            || LyricsService.IsMatchingArtist(artist, string.Join(" / ", e.Artists));
        var matches = entries.Where(e => ExactId(e) || (SameTitle(e) && (artist.Length == 0 || SameArtist(e))
            && (mid == null || e.Mids.Length == 0) && (ncmId == null || e.NcmIds.Length == 0)))
            .OrderByDescending(ExactId).ThenByDescending(SameAlbum).ToArray();
        if (matches.Length == 0) return null;
        var first = matches[0];
        if (!ExactId(first) && matches.Skip(1).Any(e => SameAlbum(e) == SameAlbum(first)
            && !e.Mids.Intersect(first.Mids).Any() && !e.NcmIds.Intersect(first.NcmIds).Any()
            && !e.Isrcs.Intersect(first.Isrcs).Any())) return null;

        LyricsDocumentModel? fallback = null;
        foreach (var match in matches.Where(e => ExactId(e) == ExactId(first) && SameAlbum(e) == SameAlbum(first)).Take(2))
        {
            if (match.Id == entryId) continue;
            var doc = await GetByIdAsync(match.Id, token);
            if (doc?.HasTimedSegments == true) return doc;
            fallback ??= doc;
        }
        return fallback;
    }

    // Some entries list the studio title as an alias for a live or remixed version.
    private static HashSet<string> VersionTags(string title) => Regex.Matches(title,
            @"\b(?:live|remix|cover|acoustic|instrumental|karaoke|demo|remaster(?:ed)?)\b|现场|現場|翻唱|混音|伴奏",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        .Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async Task<LyricsDocumentModel?> GetAsync(string field, string value, CancellationToken token)
    {
        if (await RequestAsync($"get?{field}={Uri.EscapeDataString(value)}", token).ConfigureAwait(false) is not { } data) return null;
        var entry = Entry.Read(data);
        if ((field == "id" && entry.Id != value)
            || (field == "qqMusicId" && entry.Mids.Length > 0 && !entry.Mids.Contains(value))
            || (field == "ncmMusicId" && entry.NcmIds.Length > 0 && !entry.NcmIds.Contains(value))
            || data.GetProperty("format").GetString() != "ttml" || data.GetProperty("lyrics").GetString() is not { Length: > 0 } xml)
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
                if (json != null) status = json.RootElement.GetProperty("status").GetInt32();
                if (status == 404) return null;
                if (status != 200)
                {
                    var delay = response.Headers.RetryAfter;
                    if (status == 429 || status >= 500 || delay != null)
                        BackOff(delay?.Date ?? (DateTimeOffset.UtcNow + delay?.Delta));
                    throw new HttpRequestException("AMLL unavailable", null, (HttpStatusCode)status);
                }
                lock (_gate) _failures = 0;
                return json!.RootElement.GetProperty("data").Clone();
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
