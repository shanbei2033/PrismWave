using System.Text.Json;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class DailyAlbumTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"prism-daily-{Guid.NewGuid():N}.json");
    private static readonly DateOnly Day = new(2026, 12, 13);
    private static readonly AlbumModel First = new("42", "First", "Band", 4, null);
    private static readonly AlbumModel Second = new("72", "Second", "Band", 4, null);
    private static readonly HomeTrackModel[] Songs = Enumerable.Range(1, 4).Select(i =>
        new HomeTrackModel($"Song {i}", "Band", "First", "03:30", "netease", "https://example.org/cover.jpg",
            ProviderTrackId: i.ToString())).ToArray();

    public void Dispose() => File.Delete(_file);

    [Fact]
    public void DiscoverySkipsSinglesAndPreservesAlbumIdentityAndArtwork()
    {
        using var json = JsonDocument.Parse("""
            {"albums":[null,{"id":1,"size":1,"artist":{"name":"Singer"}},
             {"id":42,"size":4,"name":"First","artist":{"name":"Band"},"picUrl":"http://p1.music.126.net/a.jpg"}]}
            """);
        var album = Assert.Single(OnlineHomeService.ParseNewAlbums(json.RootElement));
        Assert.Equal(First with { CoverUrl = "https://p1.music.126.net/a.jpg?param=512y512" }, album);
    }

    [Fact]
    public async Task CatalogWinsAndSameDayReloadAndOfflineUseDiskWithoutRequests()
    {
        var requests = 0;
        Task<DailyAlbumModel?> Load(DateOnly day, bool online) => OnlineHomeService.GetEditionAsync(day, _file, online,
            [First, Second], _ => throw new InvalidOperationException(), (_, _) =>
            {
                requests++;
                return Task.FromResult<IReadOnlyList<HomeTrackModel>>(Songs);
            }, default);
        Assert.Null(await Load(Day, false));
        var first = Assert.IsType<DailyAlbumModel>(await Load(Day, true));
        Assert.Equal(Songs[0].CoverUrl, first.Album.CoverUrl);
        Assert.Equal(first.Album, (await Load(Day, true))!.Album);
        Assert.Equal(first.Album, (await Load(Day.AddDays(1), false))!.Album);
        Assert.Equal(1, requests);
        var next = Assert.IsType<DailyAlbumModel>(await Load(Day.AddDays(1), true));
        Assert.NotEqual(first.Album.Id, next.Album.Id);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task InvalidOrIncompleteTracksNeverReplaceTheLastGoodEdition()
    {
        await File.WriteAllTextAsync(_file, "broken");
        Task<DailyAlbumModel?> Load(DateOnly day, HomeTrackModel[] tracks) => OnlineHomeService.GetEditionAsync(
            day, _file, true, [], _ => Task.FromResult<IReadOnlyList<AlbumModel>>([First]),
            (_, _) => Task.FromResult<IReadOnlyList<HomeTrackModel>>(tracks), default);
        Assert.Null(await Load(Day, Songs[..3]));
        Assert.Null(await Load(Day, [Songs[0], .. Songs[..3]]));
        Assert.Null(await Load(Day, [Songs[0] with { AudioUrl = "preview" }, .. Songs[1..]]));
        Assert.NotNull(await Load(Day, Songs));
        var saved = await File.ReadAllTextAsync(_file);
        Assert.Equal(Day, (await Load(Day.AddDays(1), []))!.Day);
        var cached = await OnlineHomeService.GetEditionAsync(Day.AddDays(1), _file, true, [],
            _ => throw new HttpRequestException(), (_, _) => throw new InvalidOperationException(), default);
        Assert.Equal(Day, cached!.Day);
        Assert.Equal(saved, await File.ReadAllTextAsync(_file));
    }

    [Fact]
    public async Task CancelledLookupCannotPublishOrCacheAnEdition()
    {
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OnlineHomeService.GetEditionAsync(
            Day, _file, true, [First], _ => throw new InvalidOperationException(), (_, _) =>
            {
                cancellation.Cancel();
                return Task.FromResult<IReadOnlyList<HomeTrackModel>>(Songs);
            }, cancellation.Token));
        Assert.False(File.Exists(_file));
    }
}
