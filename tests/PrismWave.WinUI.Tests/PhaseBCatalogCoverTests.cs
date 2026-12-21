using System.Collections.Concurrent;
using System.Net;
using System.Text;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class PhaseBCatalogCoverTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        $"PrismWavePhaseBTests-{Guid.NewGuid():N}");

    public PhaseBCatalogCoverTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    // -------------------------------------------------------------------------
    // CoverService HD priority & OnlineModeEnabled / storefront racing
    // -------------------------------------------------------------------------

    [Fact]
    public async Task CoverService_ApplyOnlineCoverAsync_PrefersUpgradedFullImageUrlOverThumbnailUrl()
    {
        var hdImage = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x12, 0x00 };
        var thumbImage = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x00 };
        var requestedUrls = new List<string>();

        var handler = new StubHttpMessageHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            requestedUrls.Add(url);
            var payload = url.Contains("1200x1200bb.jpg", StringComparison.Ordinal) ? hdImage : thumbImage;
            return ImageResponse(payload, "image/png");
        });

        var settings = new FakeSettingsService(CreateSettings(onlineModeEnabled: true));
        var service = new CoverService(settings, new HttpClient(handler), Path.Combine(_tempDirectory, "cover-hd"));
        var track = CreateTrack("说好不哭", "周杰伦", "说好不哭");

        var savedPath = await service.ApplyOnlineCoverAsync(
            track,
            new CoverSearchResultModel(
                "apple:1",
                "说好不哭",
                "周杰伦",
                "说好不哭",
                ThumbnailUrl: "https://is1-ssl.mzstatic.com/image/thumb/a/b/300x300bb.jpg",
                FullImageUrl: "https://is1-ssl.mzstatic.com/image/thumb/a/b/600x600bb.jpg",
                Source: "apple",
                Score: 100));

        Assert.Single(requestedUrls);
        Assert.Equal("https://is1-ssl.mzstatic.com/image/thumb/a/b/1200x1200bb.jpg", requestedUrls[0]);
        Assert.Equal(hdImage, await File.ReadAllBytesAsync(savedPath));
    }

    [Fact]
    public async Task CoverService_ApplyOnlineCoverAsync_FallsBackToUpgradedThumbnailWhenFullUrlFails()
    {
        var fallbackBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
        var requestedUrls = new List<string>();

        var handler = new StubHttpMessageHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            requestedUrls.Add(url);
            return url.Contains("full-missing", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : ImageResponse(fallbackBytes, "image/jpeg");
        });

        var settings = new FakeSettingsService(CreateSettings(onlineModeEnabled: true));
        var service = new CoverService(settings, new HttpClient(handler), Path.Combine(_tempDirectory, "cover-fallback"));

        var savedPath = await service.ApplyOnlineCoverAsync(
            CreateTrack("Song", "Artist", "Album"),
            new CoverSearchResultModel(
                "netease:1",
                "Song",
                "Artist",
                "Album",
                ThumbnailUrl: "https://p1.music.126.net/cover.jpg?param=130y130",
                FullImageUrl: "https://example.com/full-missing.jpg",
                Source: "netease",
                Score: 90));

        Assert.Equal(2, requestedUrls.Count);
        Assert.Equal("https://example.com/full-missing.jpg", requestedUrls[0]);
        Assert.Equal("https://p1.music.126.net/cover.jpg", requestedUrls[1]);
        Assert.Equal(fallbackBytes, await File.ReadAllBytesAsync(savedPath));
    }

    [Fact]
    public async Task CoverService_SearchOnlineCoversAsync_RespectsOnlineModeDisabledAndAvoidsCnAlone()
    {
        var offlineHandler = new StubHttpMessageHandler(_ => throw new InvalidOperationException("Must not query offline"));
        var offlineService = new CoverService(
            new FakeSettingsService(CreateSettings(onlineModeEnabled: false)),
            new HttpClient(offlineHandler),
            Path.Combine(_tempDirectory, "cover-offline"));

        var offlineResults = await offlineService.SearchOnlineCoversAsync(CreateTrack("晴天", "周杰伦", "叶惠美"), "晴天");
        Assert.Empty(offlineResults);
        Assert.Equal(0, offlineHandler.RequestCount);

        var requestedQueries = new ConcurrentBag<string>();
        const string hkPayload = """
            {
              "results": [{
                "trackId": 1001,
                "trackName": "說好不哭",
                "artistName": "周杰倫",
                "collectionName": "說好不哭",
                "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music1/v4/aa/bb/100x100bb.jpg"
              }]
            }
            """;
        var onlineHandler = new StubHttpMessageHandler(request =>
        {
            requestedQueries.Add(request.RequestUri!.Query);
            return JsonResponse(hkPayload);
        });
        var onlineService = new CoverService(
            new FakeSettingsService(CreateSettings(onlineModeEnabled: true)),
            new HttpClient(onlineHandler),
            Path.Combine(_tempDirectory, "cover-cjk"));

        var results = await onlineService.SearchOnlineCoversAsync(CreateTrack("说好不哭", "周杰伦", "说好不哭"), "说好不哭");

        Assert.NotEmpty(results);
        Assert.Equal("https://is1-ssl.mzstatic.com/image/thumb/Music1/v4/aa/bb/1200x1200bb.jpg", results[0].FullImageUrl);
        Assert.Contains(requestedQueries, q => q.Contains("country=hk", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(requestedQueries, q => q.Contains("country=tw", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(requestedQueries, q => q.Contains("country=cn", StringComparison.OrdinalIgnoreCase));
    }

    // -------------------------------------------------------------------------
    // ItunesCatalogService
    // -------------------------------------------------------------------------

    [Fact]
    public async Task ItunesCatalogService_RacesCjkStorefronts_FoldsTradToSimp_AndRanksTop6Ids()
    {
        var seenCountries = new ConcurrentBag<string>();
        var handler = new StubHttpMessageHandler(request =>
        {
            var query = request.RequestUri!.Query;
            if (query.Contains("country=hk", StringComparison.OrdinalIgnoreCase))
            {
                seenCountries.Add("hk");
                return JsonResponse("""
                    {
                      "results": [
                        { "trackId": 10001, "kind": "song", "trackName": "說好不哭", "artistName": "周杰倫", "collectionName": "說好不哭", "trackTimeMillis": 222000, "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg" },
                        { "trackId": 10002, "kind": "song", "trackName": "說好不哭", "artistName": "周杰倫", "collectionName": "精選集", "trackTimeMillis": 223000, "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg" },
                        { "trackId": 10003, "kind": "song", "trackName": "說好不哭", "artistName": "周杰倫", "collectionName": "單曲", "trackTimeMillis": 221000, "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg" },
                        { "trackId": 10004, "kind": "song", "trackName": "說好不哭", "artistName": "周杰倫", "collectionName": "合輯", "trackTimeMillis": 224000, "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg" },
                        { "trackId": 99999, "kind": "song", "trackName": "說好不哭 (Live)", "artistName": "周杰倫", "collectionName": "演唱會", "trackTimeMillis": 222000, "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg" }
                      ]
                    }
                    """);
            }

            if (query.Contains("country=tw", StringComparison.OrdinalIgnoreCase))
            {
                seenCountries.Add("tw");
                return JsonResponse("""
                    {
                      "results": [
                        { "trackId": 10001, "kind": "song", "trackName": "說好不哭", "artistName": "周杰倫", "collectionName": "說好不哭", "trackTimeMillis": 222000, "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg" },
                        { "trackId": 10005, "kind": "song", "trackName": "說好不哭", "artistName": "周杰倫", "collectionName": "台灣版", "trackTimeMillis": 222500, "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg" },
                        { "trackId": 10006, "kind": "song", "trackName": "說好不哭", "artistName": "周杰倫", "collectionName": "特別版", "trackTimeMillis": 223500, "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg" },
                        { "trackId": 10007, "kind": "song", "trackName": "說好不哭", "artistName": "周杰倫", "collectionName": "珍藏版", "trackTimeMillis": 225000, "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg" }
                      ]
                    }
                    """);
            }

            return JsonResponse("""{ "results": [] }""");
        });

        var cooldown = new HostCooldownGuard();
        var service = new ItunesCatalogService(new HttpClient(handler), () => true, cooldown);

        var identity = await service.LookupIdentityAsync("说好不哭", "周杰伦", "说好不哭", 222.0);

        Assert.NotNull(identity);
        Assert.Contains("hk", seenCountries);
        Assert.Contains("tw", seenCountries);
        Assert.Equal(6, identity!.AppleMusicIds.Count);
        Assert.Equal("10001", identity.AppleMusicIds[0]);
        Assert.DoesNotContain("99999", identity.AppleMusicIds); // Live edition filtered out
        Assert.Equal("https://is1-ssl.mzstatic.com/image/thumb/Music/1200x1200bb.jpg", identity.HdCoverUrl);
        Assert.False(cooldown.IsDegraded("itunes.apple.com"));
    }

    [Fact]
    public async Task ItunesCatalogService_PartialErrorNeverTripsCooldown_AllErrorsTripWithoutNegativeCache()
    {
        var shouldAllFail = false;
        var handler = new StubHttpMessageHandler(request =>
        {
            if (shouldAllFail)
            {
                throw new HttpRequestException("Simulated network outage");
            }

            var query = request.RequestUri!.Query;
            if (query.Contains("country=hk", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            return JsonResponse("""
                {
                  "results": [{
                    "trackId": 55501,
                    "kind": "song",
                    "trackName": "晴天",
                    "artistName": "周杰伦",
                    "collectionName": "叶惠美",
                    "trackTimeMillis": 269000,
                    "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg"
                  }]
                }
                """);
        });

        var cooldown = new HostCooldownGuard();
        var service = new ItunesCatalogService(new HttpClient(handler), () => true, cooldown);

        // Partial error: HK returns 503 while TW returns 200 -> succeeds and NEVER trips cooldown.
        var partialHit = await service.LookupIdentityAsync("晴天", "周杰伦", "叶惠美", 269.0);
        Assert.NotNull(partialHit);
        Assert.Equal("55501", partialHit!.AppleMusicIds[0]);
        Assert.False(cooldown.IsDegraded("itunes.apple.com"));

        // All-storefront failure: trips 180s cooldown and does NOT store negative cache.
        shouldAllFail = true;
        var failed = await service.LookupIdentityAsync("稻香", "周杰伦", "魔杰座", 223.0);
        Assert.Null(failed);
        Assert.True(cooldown.IsDegraded("itunes.apple.com"));

        // Once cooldown resets and network recovers, the same track can be fetched (was NOT negatively cached).
        shouldAllFail = false;
        service.ResetCooldown();
        var countBefore = handler.RequestCount;
        var recovered = await service.LookupIdentityAsync("稻香", "周杰伦", "魔杰座", 223.0);
        Assert.True(handler.RequestCount > countBefore);
        Assert.Null(recovered); // Payload was 晴天 (didn't match 稻香), so HTTP 200 no-match IS negatively cached.

        var countAfterNegative = handler.RequestCount;
        var cachedMiss = await service.LookupIdentityAsync("稻香", "周杰伦", "魔杰座", 223.0);
        Assert.Null(cachedMiss);
        Assert.Equal(countAfterNegative, handler.RequestCount);
    }

    [Fact]
    public async Task ItunesCatalogService_LocalizesLatinMatchViaParallelCnAndHkLookup()
    {
        var seenLookupRegions = new ConcurrentBag<string>();
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;
            if (path.Equals("/search", StringComparison.OrdinalIgnoreCase))
            {
                return JsonResponse("""
                    {
                      "results": [{
                        "trackId": 77701,
                        "kind": "song",
                        "trackName": "Sunny Day",
                        "artistName": "Jay Chou",
                        "collectionName": "Yeh Hui-Mei",
                        "trackTimeMillis": 269000,
                        "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg"
                      }]
                    }
                    """);
            }

            if (path.Equals("/lookup", StringComparison.OrdinalIgnoreCase))
            {
                if (query.Contains("country=cn", StringComparison.OrdinalIgnoreCase))
                {
                    seenLookupRegions.Add("cn");
                    return JsonResponse("""
                        {
                          "results": [{
                            "trackId": 77701,
                            "kind": "song",
                            "trackName": "晴天",
                            "artistName": "周杰伦",
                            "collectionName": "叶惠美",
                            "trackTimeMillis": 269000
                          }]
                        }
                        """);
                }

                if (query.Contains("country=hk", StringComparison.OrdinalIgnoreCase))
                {
                    seenLookupRegions.Add("hk");
                    return JsonResponse("""
                        {
                          "results": [{
                            "trackId": 77701,
                            "kind": "song",
                            "trackName": "晴天",
                            "artistName": "周杰倫",
                            "collectionName": "葉惠美",
                            "trackTimeMillis": 269000
                          }]
                        }
                        """);
                }
            }

            return JsonResponse("""{ "results": [] }""");
        });

        var service = new ItunesCatalogService(new HttpClient(handler));
        var identity = await service.LookupIdentityAsync("Sunny Day", "Jay Chou", null, 269.0);

        Assert.NotNull(identity);
        Assert.Equal("77701", identity!.AppleMusicIds[0]);
        Assert.Equal("晴天", identity.LocalizedTitle);
        Assert.Equal("周杰伦", identity.LocalizedArtist);
        Assert.Equal("叶惠美", identity.LocalizedAlbum);
        Assert.Contains("cn", seenLookupRegions);
        Assert.Contains("hk", seenLookupRegions);
    }

    [Fact]
    public async Task ItunesCatalogService_ResolveChineseArtistNameAsync_AndAutomaticRomanizedFallback()
    {
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;
            if (path.Equals("/search", StringComparison.OrdinalIgnoreCase)
                && query.Contains("entity=musicArtist", StringComparison.OrdinalIgnoreCase))
            {
                return JsonResponse("""
                    {
                      "results": [{
                        "artistId": 1500001,
                        "artistName": "Zheng Runze"
                      }]
                    }
                    """);
            }

            if (path.Equals("/lookup", StringComparison.OrdinalIgnoreCase)
                && query.Contains("id=1500001", StringComparison.OrdinalIgnoreCase))
            {
                return JsonResponse("""
                    {
                      "results": [{
                        "artistId": 1500001,
                        "artistName": "鄭潤澤"
                      }]
                    }
                    """);
            }

            if (path.Equals("/search", StringComparison.OrdinalIgnoreCase)
                && Uri.UnescapeDataString(query).Contains("郑润泽", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "results": [{
                        "trackId": 88801,
                        "kind": "song",
                        "trackName": "瞬",
                        "artistName": "鄭潤澤",
                        "collectionName": "瞬",
                        "trackTimeMillis": 240000,
                        "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg"
                      }]
                    }
                    """);
            }

            return JsonResponse("""{ "results": [] }""");
        });

        var service = new ItunesCatalogService(new HttpClient(handler));

        var resolvedArtist = await service.ResolveChineseArtistNameAsync("Zheng Runze");
        Assert.Equal("郑润泽", resolvedArtist);

        var identity = await service.LookupIdentityAsync("瞬", "Zheng Runze", null, 240.0);
        Assert.NotNull(identity);
        Assert.Equal("88801", identity!.AppleMusicIds[0]);
        Assert.Equal("郑润泽", identity.LocalizedArtist);
        Assert.Equal("瞬", identity.LocalizedTitle);
    }

    [Fact]
    public async Task ItunesCatalogService_CoalescesConcurrentRequestsAndRespectsCanQueryGate()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        var handler = new AsyncStubHttpMessageHandler(async request =>
        {
            Interlocked.Increment(ref requests);
            await gate.Task;
            return JsonResponse("""
                {
                  "results": [{
                    "trackId": 33301,
                    "kind": "song",
                    "trackName": "Hello",
                    "artistName": "Adele",
                    "collectionName": "25",
                    "trackTimeMillis": 295000,
                    "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg"
                  }]
                }
                """);
        });

        var offlineService = new ItunesCatalogService(new HttpClient(handler), canQuery: () => false);
        Assert.Null(await offlineService.LookupIdentityAsync("Hello", "Adele"));
        Assert.Equal(0, requests);

        var onlineService = new ItunesCatalogService(new HttpClient(handler), canQuery: () => true);
        var concurrent = Enumerable.Range(0, 8)
            .Select(_ => onlineService.LookupIdentityAsync("Hello", "Adele", "25", 295.0))
            .ToArray();
        gate.SetResult();
        var results = await Task.WhenAll(concurrent);

        Assert.All(results, r => Assert.Equal("33301", r?.AppleMusicIds[0]));
        // 1 coalesced lookup: 2 primary storefronts (us+hk) + 2 parallel localization lookups (cn+hk) = 4 total (not 8 * 4 = 32).
        Assert.True(requests <= 4, $"Expected single-flight coalesced requests <= 4, saw {requests}.");
    }

    [Fact]
    public async Task ItunesCatalogService_RunsThirdProbeWhenBestScoreBelow82_AndEvictsLruAt128()
    {
        var seenCountries = new ConcurrentBag<string>();
        var handler = new StubHttpMessageHandler(request =>
        {
            var query = request.RequestUri!.Query;
            if (query.Contains("country=hk", StringComparison.OrdinalIgnoreCase))
            {
                seenCountries.Add("hk");
                return JsonResponse("""{ "results": [] }""");
            }

            if (query.Contains("country=tw", StringComparison.OrdinalIgnoreCase))
            {
                seenCountries.Add("tw");
                return JsonResponse("""{ "results": [] }""");
            }

            if (query.Contains("country=us", StringComparison.OrdinalIgnoreCase))
            {
                seenCountries.Add("us");
                return JsonResponse("""
                    {
                      "results": [{
                        "trackId": 66601,
                        "kind": "song",
                        "trackName": "夜曲",
                        "artistName": "周杰伦",
                        "collectionName": "十一月的萧邦",
                        "trackTimeMillis": 226000,
                        "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg"
                      }]
                    }
                    """);
            }

            return JsonResponse("""{ "results": [] }""");
        });

        var service = new ItunesCatalogService(new HttpClient(handler));
        var hit = await service.LookupIdentityAsync("夜曲", "周杰伦", "十一月的萧邦", 226.0);
        Assert.NotNull(hit);
        Assert.Equal("66601", hit!.AppleMusicIds[0]);
        Assert.Contains("us", seenCountries);

        // Fill > 128 distinct cache keys and verify oldest entry is evicted.
        var lruHandler = new StubHttpMessageHandler(request =>
        {
            if (!request.RequestUri!.AbsolutePath.Equals("/search", StringComparison.OrdinalIgnoreCase))
            {
                return JsonResponse("""{ "results": [] }""");
            }

            var decodedQuery = Uri.UnescapeDataString(request.RequestUri.Query);
            var rawTerm = decodedQuery.Split('=')[1].Split('&')[0];
            var trackTitle = rawTerm.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            return JsonResponse($$"""
                {
                  "results": [{
                    "trackId": 100001,
                    "kind": "song",
                    "trackName": "{{trackTitle}}",
                    "artistName": "Artist",
                    "collectionName": "Album",
                    "trackTimeMillis": 200000
                  }]
                }
                """);
        });
        var lruService = new ItunesCatalogService(new HttpClient(lruHandler));
        for (var i = 0; i < 130; i++)
        {
            await lruService.LookupIdentityAsync($"Track{i}", "Artist");
        }

        // Track129 is hot in LRU -> 0 new HTTP calls.
        var beforeHot = lruHandler.RequestCount;
        await lruService.LookupIdentityAsync("Track129", "Artist");
        Assert.Equal(beforeHot, lruHandler.RequestCount);

        // Track0 was evicted (capacity 128) -> triggers fresh HTTP call.
        var beforeEvicted = lruHandler.RequestCount;
        await lruService.LookupIdentityAsync("Track0", "Artist");
        Assert.True(lruHandler.RequestCount > beforeEvicted);
    }

    [Fact]
    public async Task ItunesCatalogService_ResolveChineseArtistName_ReleasesExpiryProbeOnUnexpectedException()
    {
        var clock = new ManualTimeProvider();
        var cooldown = new HostCooldownGuard(TimeSpan.FromSeconds(180), clock);
        cooldown.RecordTransportFailure("itunes.apple.com");
        clock.Advance(TimeSpan.FromSeconds(180));

        var throwUnexpected = true;
        var handler = new StubHttpMessageHandler(request =>
        {
            if (throwUnexpected)
            {
                throw new InvalidOperationException("Unexpected handler fault");
            }

            if (request.RequestUri!.AbsolutePath.Equals("/search", StringComparison.OrdinalIgnoreCase))
            {
                return JsonResponse("""{ "results": [{ "artistId": 1500001, "artistName": "Zheng Runze" }] }""");
            }

            return JsonResponse("""{ "results": [{ "artistId": 1500001, "artistName": "郑润泽" }] }""");
        });

        var service = new ItunesCatalogService(new HttpClient(handler), () => true, cooldown);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ResolveChineseArtistNameAsync("Zheng Runze"));
        Assert.False(cooldown.IsDegraded("itunes.apple.com"));

        throwUnexpected = false;
        Assert.Equal("郑润泽", await service.ResolveChineseArtistNameAsync("Zheng Runze"));
        Assert.False(cooldown.IsDegraded("itunes.apple.com"));
    }

    [Fact]
    public async Task CoverService_SearchAppleAsync_PassesCustomUserQueryToInjectedItunesCatalog()
    {
        var seenTerms = new ConcurrentBag<string>();
        var handler = new StubHttpMessageHandler(request =>
        {
            seenTerms.Add(Uri.UnescapeDataString(request.RequestUri!.Query));
            return JsonResponse("""
                {
                  "results": [{
                    "trackId": 9001,
                    "kind": "song",
                    "trackName": "Custom Cover Query",
                    "artistName": "Artist",
                    "collectionName": "Album",
                    "trackTimeMillis": 222000,
                    "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/Music/100x100bb.jpg"
                  }]
                }
                """);
        });

        var httpClient = new HttpClient(handler);
        var catalog = new ItunesCatalogService(httpClient, () => true);
        var service = new CoverService(
            new FakeSettingsService(CreateSettings(onlineModeEnabled: true)),
            httpClient,
            Path.Combine(_tempDirectory, "cover-custom-query"),
            catalog);

        var results = await service.SearchOnlineCoversAsync(CreateTrack("Original Title", "Artist", "Album"), "Custom Cover Query");

        Assert.NotEmpty(results);
        Assert.Contains(seenTerms, q => q.Contains("limit=12", StringComparison.OrdinalIgnoreCase)
            && q.Contains("Custom Cover Query", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(seenTerms, q => q.Contains("limit=12", StringComparison.OrdinalIgnoreCase)
            && q.Contains("Original Title", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow += delta;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private static TrackModel CreateTrack(string title, string artist, string album) =>
        new(
            "track-1",
            @"C:\Music\Song.flac",
            title,
            artist,
            album,
            "03:42",
            null,
            DurationSeconds: 222);

    private static SettingsSnapshot CreateSettings(bool onlineModeEnabled) =>
        new(
            "zh-CN",
            true,
            onlineModeEnabled,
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

    private static HttpResponseMessage JsonResponse(string payload) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage ImageResponse(byte[] bytes, string mediaType) =>
        new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes)
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType) }
            }
        };

    private sealed class FakeSettingsService(SettingsSnapshot current) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = current;
        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private int _requestCount;
        public int RequestCount => _requestCount;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class AsyncStubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request);
    }
}
