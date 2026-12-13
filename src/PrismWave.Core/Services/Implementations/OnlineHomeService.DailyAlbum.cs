using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

public sealed partial class OnlineHomeService
{
    public Task<DailyAlbumModel?> LoadDailyAlbumAsync(bool online, CancellationToken cancellationToken) =>
        GetEditionAsync(DateOnly.FromDateTime(BeijingNow().Date), Path.Combine(CacheDirectory(), "daily-album.json"),
            online, Albums, LoadNewAlbumsAsync, LoadAlbumTracksAsync, cancellationToken);

    private static async Task<IReadOnlyList<AlbumModel>> LoadNewAlbumsAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://music.163.com/api/discovery/newAlbum");
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 PrismWave/1.0.0");
        request.Headers.Referrer = new Uri("https://music.163.com/");
        using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        return ParseNewAlbums(document.RootElement);
    }

    internal static IReadOnlyList<AlbumModel> ParseNewAlbums(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("albums", out var albums) ||
            albums.ValueKind != JsonValueKind.Array) return [];
        var result = new List<AlbumModel>();
        foreach (var item in albums.EnumerateArray())
        {
            var size = ReadNumber(item, "size");
            if (size < 3 || !item.TryGetProperty("artist", out var artist)) continue;
            result.Add(new AlbumModel(ReadLong(item, "id").ToString(), ReadString(item, "name") ?? "",
                ReadString(artist, "name") ?? "", size, UpgradeCoverUrl(ReadString(item, "picUrl"))));
        }
        return result;
    }

    private static bool ValidAlbum(AlbumModel? album) => album is not null &&
        long.TryParse(album.Id, out var id) && id > 0 && !string.IsNullOrWhiteSpace(album.Title) &&
        !string.IsNullOrWhiteSpace(album.Artist) && album.Title != "Unknown Album" && album.Artist != "Unknown Artist";

    private static bool Complete(DailyAlbumModel? edition) => edition is { Tracks.Count: >= 3 } &&
        ValidAlbum(edition.Album) && edition.Album.TrackCount == edition.Tracks.Count &&
        edition.Tracks.All(t => t is { Provider: "netease", AudioUrl: null } && !string.IsNullOrWhiteSpace(t.Title) &&
            long.TryParse(t.ProviderTrackId, out var id) && id > 0) &&
        edition.Tracks.DistinctBy(t => t.ProviderTrackId).Count() == edition.Tracks.Count;

    internal static async Task<DailyAlbumModel?> GetEditionAsync(DateOnly today, string file, bool online,
        IReadOnlyList<AlbumModel> catalog, Func<CancellationToken, Task<IReadOnlyList<AlbumModel>>> discover,
        Func<string, CancellationToken, Task<IReadOnlyList<HomeTrackModel>>> load, CancellationToken token)
    {
        var previous = await RecommendationFile.ReadAsync<DailyAlbumModel>(file).ConfigureAwait(false);
        if (!Complete(previous)) previous = null;
        token.ThrowIfCancellationRequested();
        if (!online || previous?.Day == today) return previous;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            // Use the schema 8 album feed first. Some editions contain only song charts.
            for (var source = 0; source < 2; source++)
            {
                var albums = source == 0 ? catalog : await discover(budget.Token).ConfigureAwait(false);
                var pool = albums.Where(ValidAlbum).DistinctBy(a => a.Id).ToArray();
                if (pool.Length == 0) continue;
                var rotation = pool.Skip(today.DayNumber % pool.Length).Concat(pool.Take(today.DayNumber % pool.Length));
                foreach (var album in rotation.OrderBy(a => a.Id == previous?.Album.Id).Take(3))
                {
                    budget.Token.ThrowIfCancellationRequested();
                    var tracks = await load(album.Id, budget.Token).ConfigureAwait(false);
                    if (album.TrackCount > 0 && tracks.Count != album.TrackCount) continue;
                    var cover = string.IsNullOrWhiteSpace(album.CoverUrl) ? tracks.FirstOrDefault()?.CoverUrl : album.CoverUrl;
                    var edition = new DailyAlbumModel(today, album with { TrackCount = tracks.Count, CoverUrl = cover }, tracks);
                    if (!Complete(edition)) continue;
                    await RecommendationFile.WriteAsync(file, edition, budget.Token).ConfigureAwait(false);
                    return edition;
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException)
        {
            StartupLog.Write($"daily.album.failed: {error.GetType().Name}");
        }
        return previous;
    }
}
