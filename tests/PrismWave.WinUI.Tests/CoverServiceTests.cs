using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class CoverServiceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        $"PrismWaveCoverTests-{Guid.NewGuid():N}");

    public CoverServiceTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    [Fact]
    public async Task SearchOnlineCoversAsync_RanksExactAppleResultFirstAndDeduplicates()
    {
        const string payload = """
            {
              "results": [
                {
                  "trackId": 1,
                  "trackName": "Song",
                  "artistName": "Artist",
                  "collectionName": "Album",
                  "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/exact/100x100bb.jpg"
                },
                {
                  "trackId": 1,
                  "trackName": "Song",
                  "artistName": "Artist",
                  "collectionName": "Album",
                  "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/exact/100x100bb.jpg"
                },
                {
                  "trackId": 2,
                  "trackName": "Song (Live)",
                  "artistName": "Another Artist",
                  "collectionName": "Other Album",
                  "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/live/100x100bb.jpg"
                }
              ]
            }
            """;
        var handler = new StubHttpMessageHandler(request =>
        {
            Assert.Equal("itunes.apple.com", request.RequestUri?.Host);
            return JsonResponse(payload);
        });
        var service = CreateService(handler);

        var results = await service.SearchOnlineCoversAsync(CreateTrack(), "Song");

        Assert.Equal(2, results.Count);
        Assert.Equal("apple:1", results[0].Id);
        Assert.True(results[0].Score > results[1].Score);
        Assert.Contains("1200x1200bb", results[0].FullImageUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchOnlineCoversAsync_ReusesFreshDiskCacheWithoutNetwork()
    {
        const string payload = """
            {
              "results": [{
                "trackId": 7,
                "trackName": "Song",
                "artistName": "Artist",
                "collectionName": "Album",
                "artworkUrl100": "https://example.com/100x100bb.jpg"
              }]
            }
            """;
        var firstHandler = new StubHttpMessageHandler(_ => JsonResponse(payload));
        var settings = new FakeSettingsService(CreateSettings());
        var cacheRoot = Path.Combine(_tempDirectory, "cache");
        var first = new CoverService(settings, new HttpClient(firstHandler), cacheRoot);
        var track = CreateTrack();

        var online = await first.SearchOnlineCoversAsync(track, "Song");

        var offlineHandler = new StubHttpMessageHandler(_ => throw new InvalidOperationException("Network should not be used."));
        var second = new CoverService(settings, new HttpClient(offlineHandler), cacheRoot);
        var cached = await second.SearchOnlineCoversAsync(track, "Song");

        Assert.NotEmpty(online);
        Assert.Equal(online, cached);
        Assert.Equal(0, offlineHandler.RequestCount);
    }

    [Fact]
    public async Task ApplyOnlineCoverAsync_CachesImagePersistsMappingAndRaisesChange()
    {
        var image = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(image)
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png") }
            }
        });
        var settings = new FakeSettingsService(CreateSettings());
        var service = new CoverService(settings, new HttpClient(handler), Path.Combine(_tempDirectory, "cache"));
        var track = CreateTrack();
        CoverChangedEventArgs? changed = null;
        service.CoverChanged += (_, args) => changed = args;

        var path = await service.ApplyOnlineCoverAsync(
            track,
            new CoverSearchResultModel(
                "apple:1",
                "Song",
                "Artist",
                "Album",
                "https://example.com/thumb.png",
                "https://example.com/full.png",
                "apple",
                100));

        Assert.True(File.Exists(path));
        Assert.Equal(image, await File.ReadAllBytesAsync(path));
        Assert.Contains(path, settings.Current.CustomCoverPaths!.Values);
        Assert.DoesNotContain(track.Path, settings.Current.CustomCoverPaths.Keys);
        Assert.Equal(path, service.ResolveCoverPath(track));
        Assert.Equal(path, service.ResolveCoverPath(track with
        {
            Id = "same-song-copy",
            Path = @"D:\Other\Song.mp3"
        }));
        Assert.Null(service.ResolveCoverPath(track with
        {
            Id = "different-artist",
            Path = @"D:\Other\Song.flac",
            Artist = "Another Artist"
        }));
        Assert.Equal(track.Path, changed?.TrackPath);
        var titleProperty = typeof(CoverChangedEventArgs).GetProperty("Title");
        var artistProperty = typeof(CoverChangedEventArgs).GetProperty("Artist");
        Assert.NotNull(titleProperty);
        Assert.NotNull(artistProperty);
        Assert.Equal(track.Title, titleProperty.GetValue(changed));
        Assert.Equal(track.Artist, artistProperty.GetValue(changed));
        Assert.Equal(path, changed?.CoverPath);
        Assert.Equal(1, settings.SaveCount);
    }

    [Fact]
    public void ResolveCoverPath_FallsBackToLegacyPathMapping()
    {
        var legacyCover = Path.Combine(_tempDirectory, "legacy.png");
        File.WriteAllBytes(legacyCover, new byte[] { 1 });
        var track = CreateTrack();
        var snapshot = CreateSettings() with
        {
            CustomCoverPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [track.Path] = legacyCover
            }
        };
        var service = new CoverService(
            new FakeSettingsService(snapshot),
            new HttpClient(new StubHttpMessageHandler(_ => throw new InvalidOperationException())),
            Path.Combine(_tempDirectory, "legacy-cache"));

        Assert.Equal(legacyCover, service.ResolveCoverPath(track));
    }

    [Fact]
    public async Task ApplyOnlineCoverAsync_SecondReplacementWithSameExtensionProducesDifferentPath()
    {
        var firstImage = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
        var secondImage = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9, 8, 7, 6 };
        var handler = new StubHttpMessageHandler(request =>
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(url.Contains("first") ? firstImage : secondImage)
                {
                    Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png") }
                }
            };
        });
        var settings = new FakeSettingsService(CreateSettings());
        var service = new CoverService(settings, new HttpClient(handler), Path.Combine(_tempDirectory, "cache"));
        var track = CreateTrack();

        var firstPath = await service.ApplyOnlineCoverAsync(
            track,
            new CoverSearchResultModel(
                "apple:1", "Song", "Artist", "Album",
                "https://example.com/first-thumb.png",
                "https://example.com/first-full.png",
                "apple", 100));

        var secondPath = await service.ApplyOnlineCoverAsync(
            track,
            new CoverSearchResultModel(
                "apple:2", "Song", "Artist", "Album",
                "https://example.com/second-thumb.png",
                "https://example.com/second-full.png",
                "apple", 100));

        Assert.NotEqual(firstPath, secondPath);
        Assert.True(File.Exists(firstPath));
        Assert.True(File.Exists(secondPath));
        Assert.Equal(firstImage, await File.ReadAllBytesAsync(firstPath));
        Assert.Equal(secondImage, await File.ReadAllBytesAsync(secondPath));
        Assert.Equal(secondPath, service.ResolveCoverPath(track));
        Assert.Equal(secondPath, settings.Current.CustomCoverPaths!.Values.Single());
    }

    [Fact]
    public async Task ApplyOnlineCoverAsync_RejectsNonImageResponse()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>not an image</html>", Encoding.UTF8, "text/html")
        });
        var settings = new FakeSettingsService(CreateSettings());
        var service = new CoverService(settings, new HttpClient(handler), Path.Combine(_tempDirectory, "cache"));

        await Assert.ThrowsAsync<InvalidDataException>(() => service.ApplyOnlineCoverAsync(
            CreateTrack(),
            new CoverSearchResultModel(
                "bad",
                "Song",
                "Artist",
                "Album",
                "https://example.com/not-image",
                "https://example.com/not-image",
                "test",
                0)));

        Assert.Empty(settings.Current.CustomCoverPaths!);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_tempDirectory, "cache"), "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("https://api.deezer.com/album/12345/image", true)]
    [InlineData("https://e-cdns-images.dzcdn.net/images/cover/abc/500x500.jpg", true)]
    [InlineData("https://dzcdn.net/images/cover/xyz.jpg", true)]
    [InlineData("https://coverartarchive.org/release/1/front", true)]
    [InlineData("https://ia800.coverartarchive.org/items/front.jpg", true)]
    [InlineData("//api.deezer.com/album/12345/image", true)]
    [InlineData("https://is1-ssl.mzstatic.com/image/thumb/Music/1200x1200bb.jpg", false)]
    [InlineData("https://p1.music.126.net/abc/123.jpg?param=1000y1000", false)]
    [InlineData("https://y.gtimg.cn/music/photo_new/T002R800x800M000abc.jpg", false)]
    [InlineData(@"C:\Music\cover.jpg", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsOverseasSlowCoverUrl_ClassifiesSlowOverseasAndChinaFastHostsAccurately(string? url, bool expected)
    {
        Assert.Equal(expected, CoverService.IsOverseasSlowCoverUrl(url));
    }

    [Fact]
    public async Task TryResolveAutomaticCoverUrlAsync_RacesChinaFastProvidersAndNeverBlocksOnOverseasSources()
    {
        var requestedHosts = new ConcurrentBag<string>();
        var handler = new AsyncStubHttpMessageHandler(async (request, token) =>
        {
            var host = request.RequestUri!.Host;
            requestedHosts.Add(host);
            if (host == "music.163.com")
            {
                await Task.Delay(20, token);
                return JsonResponse("""
                    {
                      "result": {
                        "songs": [
                          {
                            "id": 4242,
                            "name": "Song",
                            "ar": [{ "name": "Artist" }],
                            "al": { "name": "Album", "picUrl": "https://p1.music.126.net/fast/cover42.jpg" }
                          }
                        ]
                      }
                    }
                    """);
            }

            if (host is "itunes.apple.com" or "u.y.qq.com" or "c.y.qq.com")
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                return JsonResponse("{}");
            }

            throw new InvalidOperationException($"Unexpected overseas host queried: {host}");
        });

        var service = CreateService(handler);
        var watch = Stopwatch.StartNew();
        var coverUrl = await service.TryResolveAutomaticCoverUrlAsync(CreateTrack());
        watch.Stop();

        Assert.Equal("https://p1.music.126.net/fast/cover42.jpg?param=1000y1000", coverUrl);
        Assert.True(watch.ElapsedMilliseconds < 1500, $"Expected fast NetEase win, took {watch.ElapsedMilliseconds}ms");
        Assert.Contains("music.163.com", requestedHosts);
        Assert.DoesNotContain("api.deezer.com", requestedHosts);
        Assert.DoesNotContain("musicbrainz.org", requestedHosts);
    }

    [Fact]
    public async Task TryRescueCoverUrlAsync_ReplacesOverseasUrlWithChinaFastQqAndPreservesCustomLocalCover()
    {
        var requestedHosts = new ConcurrentBag<string>();
        var handler = new AsyncStubHttpMessageHandler((request, _) =>
        {
            var host = request.RequestUri!.Host;
            requestedHosts.Add(host);
            if (host == "u.y.qq.com")
            {
                return Task.FromResult(JsonResponse("""
                    {
                      "req": {
                        "data": {
                          "body": {
                            "song": {
                              "list": [
                                {
                                  "mid": "QQSONG99",
                                  "title": "Song",
                                  "singer": [{ "name": "Artist" }],
                                  "album": { "mid": "QQALBUM888", "name": "Album" }
                                }
                              ]
                            }
                          }
                        }
                      }
                    }
                    """));
            }

            if (host is "itunes.apple.com" or "music.163.com")
            {
                return Task.FromResult(JsonResponse("{}"));
            }

            throw new InvalidOperationException($"Unexpected overseas host queried: {host}");
        });

        var settings = new FakeSettingsService(CreateSettings());
        var service = new CoverService(settings, new HttpClient(handler), Path.Combine(_tempDirectory, "rescue-cache"));
        var overseasTrack = CreateTrack() with { CoverPath = "https://api.deezer.com/album/777/image" };

        var rescued = await service.TryRescueCoverUrlAsync(overseasTrack);

        Assert.Equal("https://y.gtimg.cn/music/photo_new/T002R800x800M000QQALBUM888.jpg", rescued);
        Assert.DoesNotContain("api.deezer.com", requestedHosts);
        Assert.DoesNotContain("musicbrainz.org", requestedHosts);

        // User-chosen local custom cover must be preserved with zero network calls.
        var customCoverFile = Path.Combine(_tempDirectory, "custom-user.png");
        await File.WriteAllBytesAsync(customCoverFile, [0x89, 0x50, 0x4E, 0x47]);
        var key = TrackCoverIdentity.CreateKey(overseasTrack.Title, overseasTrack.Artist);
        await settings.SaveAsync(settings.Current with
        {
            CustomCoverPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [key] = customCoverFile
            }
        });

        var offlineService = new CoverService(
            settings,
            new HttpClient(new StubHttpMessageHandler(_ => throw new InvalidOperationException("Must not call network when custom cover exists."))),
            Path.Combine(_tempDirectory, "rescue-cache-custom"));

        var preserved = await offlineService.TryRescueCoverUrlAsync(overseasTrack);
        Assert.Equal(customCoverFile, preserved);
    }

    [Fact]
    public async Task TryResolveAutomaticCoverUrlAsync_NeteaseCrossLanguageAlbumFallbackResolvesHdCoverAndRejectsPianoCover()
    {
        var neteaseQueries = new ConcurrentQueue<string>();
        var handler = new AsyncStubHttpMessageHandler((request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "music.163.com")
            {
                var queryText = ExtractQueryParam(uri, "s");
                neteaseQueries.Enqueue(queryText);

                if (queryText.Contains("What a Wonderful Life", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(JsonResponse("""
                        {
                          "result": {
                            "songs": [
                              {
                                "id": 1001,
                                "name": "I'm gonna TOESA (Piano Version)",
                                "ar": [{ "name": "Shin Giwon Piano" }],
                                "al": {
                                  "name": "What a Wonderful Life (Piano)",
                                  "picUrl": "http://p1.music.126.net/piano-wrong.jpg"
                                }
                              },
                              {
                                "id": 2002,
                                "name": "끝내주는 인생",
                                "tns": ["I'm gonna TOESA"],
                                "ar": [{ "name": "田小娟", "tns": ["전소연(SOYEON)"] }],
                                "al": {
                                  "name": "끝내주는 인생",
                                  "tns": ["What a Wonderful Life"],
                                  "picUrl": "http://p1.music.126.net/K7G6aTPZtp6dJ0aAeISX1g==/109951174017472748.jpg"
                                }
                              }
                            ]
                          }
                        }
                        """));
                }

                // Primary title+artist query returns only a piano cover that must be rejected.
                return Task.FromResult(JsonResponse("""
                    {
                      "result": {
                        "songs": [
                          {
                            "id": 1000,
                            "name": "I'm gonna TOESA (Piano Ver.)",
                            "ar": [{ "name": "Shin Giwon Piano" }],
                            "al": {
                              "name": "What a Wonderful Life",
                              "picUrl": "http://p1.music.126.net/piano-wrong.jpg"
                            }
                          }
                        ]
                      }
                    }
                    """));
            }

            if (uri.Host is "itunes.apple.com" or "u.y.qq.com")
            {
                return Task.FromResult(JsonResponse("{}"));
            }

            throw new InvalidOperationException($"Unexpected host queried: {uri.Host}");
        });

        var service = CreateService(handler);
        var track = new TrackModel(
            "curated-fm:live-soyeon-toesa",
            "online://radio/curated-fm/live-soyeon-toesa",
            "I\u2019m gonna TOESA (feat. Kian84)",
            "SOYEON",
            "What a Wonderful Life",
            "03:30",
            null,
            IsRemote: true,
            Provider: PrismRadioCatalogEngine.ProviderId,
            DurationSeconds: 210);

        var coverUrl = await service.TryResolveAutomaticCoverUrlAsync(track);

        Assert.Equal(
            "https://p1.music.126.net/K7G6aTPZtp6dJ0aAeISX1g==/109951174017472748.jpg?param=1000y1000",
            coverUrl);
        var queries = neteaseQueries.ToArray();
        Assert.NotEmpty(queries);
        Assert.All(queries, q =>
        {
            Assert.DoesNotContain("\u2019", q, StringComparison.Ordinal);
            Assert.DoesNotContain("feat.", q, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains(queries, q => q.Contains("What a Wonderful Life", StringComparison.OrdinalIgnoreCase)
            && q.Contains("SOYEON", StringComparison.OrdinalIgnoreCase));
    }

    private static string ExtractQueryParam(Uri uri, string name)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(parts[1].Replace('+', ' '));
            }
        }

        return string.Empty;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private CoverService CreateService(HttpMessageHandler handler)
    {
        return new CoverService(
            new FakeSettingsService(CreateSettings()),
            new HttpClient(handler),
            Path.Combine(_tempDirectory, "cache"));
    }

    private static TrackModel CreateTrack()
    {
        return new TrackModel(
            "track-1",
            @"C:\Music\Song.flac",
            "Song",
            "Artist",
            "Album",
            "02:00",
            null,
            DurationSeconds: 120);
    }

    private static SettingsSnapshot CreateSettings()
    {
        return new SettingsSnapshot(
            "zh-CN",
            true,
            true,
            "wasapi_shared",
            "auto",
            true,
            220,
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            new FlutterPreferencesMigrationResult(
                string.Empty,
                false,
                0,
                DateTimeOffset.MinValue,
                new Dictionary<string, object?>()),
            CustomCoverPaths: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    private static HttpResponseMessage JsonResponse(string payload)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
    }

    private sealed class FakeSettingsService(SettingsSnapshot current) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = current;
        public int SaveCount { get; private set; }
        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SaveCount++;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(respond(request));
        }
    }

    private sealed class AsyncStubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }
}
