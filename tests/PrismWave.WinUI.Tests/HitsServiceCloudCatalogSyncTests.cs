using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Hits;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class HitsServiceCloudCatalogSyncTests : IDisposable
{
    private const string Mirror1Url = "https://cdn.jsdelivr.net/gh/shanbei2033/prismwave-hits@main/radio/radio-catalog-v1.json";
    private const string Mirror2Url = "https://fastly.jsdelivr.net/gh/shanbei2033/prismwave-hits@main/radio/radio-catalog-v1.json";
    private const string Mirror3Url = "https://raw.githubusercontent.com/shanbei2033/prismwave-hits/main/radio/radio-catalog-v1.json";

    private static readonly string[] TestMirrors = [Mirror1Url, Mirror2Url, Mirror3Url];

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        $"PrismWave.HitsCloudSyncTests.{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task CloudCatalogSync_ValidCloudJsonOverridesEmbeddedAtomicallyAndStripsBom()
    {
        Directory.CreateDirectory(_tempRoot);
        var cachePath = Path.Combine(_tempRoot, "radio", "radio-catalog-v1.json");
        var now = new DateTimeOffset(2026, 12, 22, 6, 0, 0, TimeSpan.Zero);
        var cloudJson = BuildCatalogJson(trackCount: 60, idPrefix: "cloud-v2");
        var bomPrefixed = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(cloudJson)).ToArray();

        using var http = new HttpClient(new StubHandler(req =>
        {
            if (req.RequestUri?.AbsoluteUri == Mirror1Url)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bomPrefixed),
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = req };
        }));

        var settings = new InMemorySettingsService(onlineModeEnabled: true);
        var service = new HitsService(
            settings,
            catalogEngine: null,
            cloudCachePath: cachePath,
            cloudHttpClient: http,
            cloudCatalogUrls: TestMirrors,
            utcNow: () => now);

        Assert.Equal(PrismRadioCatalogEngine.Default.Catalog.Tracks.Count, service.ActiveCatalogEngine.Catalog.Tracks.Count);
        var stateChangedCount = 0;
        service.StateChanged += (_, _) => Interlocked.Increment(ref stateChangedCount);

        var updated = await service.RefreshCloudCatalogIfNeededAsync(force: true);
        Assert.True(updated);
        Assert.Equal(60, service.ActiveCatalogEngine.Catalog.Tracks.Count);
        Assert.Contains(service.ActiveCatalogEngine.Catalog.Tracks, t => t.Id == "cloud-v2-001");
        Assert.Equal(now, service.LastCloudSyncUtc);
        Assert.Equal(1, stateChangedCount);

        // Persisted atomically without UTF-8 BOM and zero leftover .tmp files
        Assert.True(File.Exists(cachePath));
        var savedBytes = await File.ReadAllBytesAsync(cachePath);
        Assert.False(savedBytes.Length >= 3 && savedBytes[0] == 0xEF && savedBytes[1] == 0xBB && savedBytes[2] == 0xBF);
        Assert.Equal(Encoding.UTF8.GetBytes(cloudJson), savedBytes);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(cachePath)!, "*.tmp"));
    }

    [Fact]
    public async Task ColdBoot_PrefersValidDiskCacheWithinTtlAndFallsBackOnCorruptCache()
    {
        Directory.CreateDirectory(_tempRoot);
        var now = new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

        // 1. Valid fresh disk cache -> 0ms boot uses cached 58-track catalog & skips network within 6h TTL
        var validCachePath = Path.Combine(_tempRoot, "valid", "radio-catalog-v1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(validCachePath)!);
        var cachedJson = BuildCatalogJson(trackCount: 58, idPrefix: "disk-cached");
        await File.WriteAllTextAsync(validCachePath, cachedJson, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(validCachePath, now.AddHours(-2).UtcDateTime);

        var networkCalls = 0;
        using var countingHttp = new HttpClient(new StubHandler(req =>
        {
            Interlocked.Increment(ref networkCalls);
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = req };
        }));

        var settings = new InMemorySettingsService(onlineModeEnabled: true);
        var bootedFromDisk = new HitsService(
            settings,
            catalogEngine: null,
            cloudCachePath: validCachePath,
            cloudHttpClient: countingHttp,
            cloudCatalogUrls: TestMirrors,
            utcNow: () => now);

        Assert.Equal(58, bootedFromDisk.ActiveCatalogEngine.Catalog.Tracks.Count);
        Assert.Contains(bootedFromDisk.ActiveCatalogEngine.Catalog.Tracks, t => t.Id == "disk-cached-001");
        Assert.False(await bootedFromDisk.RefreshCloudCatalogIfNeededAsync(force: false));
        Assert.Equal(0, Volatile.Read(ref networkCalls));

        // 2. Corrupt disk cache -> silently falls back to embedded PrismRadioCatalogEngine.Default
        var corruptCachePath = Path.Combine(_tempRoot, "corrupt", "radio-catalog-v1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(corruptCachePath)!);
        await File.WriteAllTextAsync(corruptCachePath, "{ not valid json !!!");

        var bootedFallback = new HitsService(
            settings,
            catalogEngine: null,
            cloudCachePath: corruptCachePath,
            cloudHttpClient: countingHttp,
            cloudCatalogUrls: TestMirrors,
            utcNow: () => now);

        Assert.Same(PrismRadioCatalogEngine.Default, bootedFallback.ActiveCatalogEngine);
        Assert.Equal(DateTimeOffset.MinValue, bootedFallback.LastCloudSyncUtc);
    }

    [Theory]
    [InlineData("corrupt-json")]
    [InlineData("wrong-schema")]
    [InlineData("wrong-algorithm")]
    [InlineData("too-few-channels")]
    [InlineData("too-few-tracks")]
    [InlineData("zero-duration")]
    [InlineData("negative-duration")]
    [InlineData("duplicate-id")]
    [InlineData("audius-id")]
    [InlineData("http-url-id")]
    [InlineData("https-url-id")]
    [InlineData("scheme-url-id")]
    [InlineData("declared-over-2mb")]
    [InlineData("chunked-over-2mb")]
    [InlineData("unsafe-redirect-302")]
    [InlineData("unsafe-final-host")]
    [InlineData("unsafe-http-downgrade")]
    public async Task CloudCatalogSync_RejectsInvalidOrUnsafePayloadsWithoutCorruptingExistingValidCache(string failureCase)
    {
        Directory.CreateDirectory(_tempRoot);
        var caseDir = Path.Combine(_tempRoot, failureCase);
        var cachePath = Path.Combine(caseDir, "radio-catalog-v1.json");
        Directory.CreateDirectory(caseDir);

        var baselineJson = BuildCatalogJson(trackCount: 54, idPrefix: "baseline");
        var baselineBytes = Encoding.UTF8.GetBytes(baselineJson);
        await File.WriteAllBytesAsync(cachePath, baselineBytes);

        var now = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
        File.SetLastWriteTimeUtc(cachePath, now.AddHours(-10).UtcDateTime);

        using var http = new HttpClient(new StubHandler(req => CreateInvalidResponse(req, failureCase)));
        var settings = new InMemorySettingsService(onlineModeEnabled: true);
        var service = new HitsService(
            settings,
            catalogEngine: null,
            cloudCachePath: cachePath,
            cloudHttpClient: http,
            cloudCatalogUrls: TestMirrors,
            utcNow: () => now);

        Assert.Equal(54, service.ActiveCatalogEngine.Catalog.Tracks.Count);

        var updated = await service.RefreshCloudCatalogIfNeededAsync(force: true);
        Assert.False(updated);
        Assert.Equal(54, service.ActiveCatalogEngine.Catalog.Tracks.Count);
        Assert.Contains(service.ActiveCatalogEngine.Catalog.Tracks, t => t.Id == "baseline-001");
        Assert.Equal(baselineBytes, await File.ReadAllBytesAsync(cachePath));
        Assert.Empty(Directory.GetFiles(caseDir, "*.tmp"));
    }

    [Fact]
    public async Task CloudCatalogSync_HandlesOfflineFallbackAndCdnMirrorFailoverToMirror3()
    {
        Directory.CreateDirectory(_tempRoot);
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var settings = new InMemorySettingsService(onlineModeEnabled: true);

        // 1. All 3 CDNs fail with network errors -> silently keeps embedded catalog
        var offlineCache = Path.Combine(_tempRoot, "offline", "radio-catalog-v1.json");
        using (var offlineHttp = new HttpClient(new StubHandler(_ => throw new HttpRequestException("Network unreachable"))))
        {
            var offlineService = new HitsService(
                settings,
                catalogEngine: null,
                cloudCachePath: offlineCache,
                cloudHttpClient: offlineHttp,
                cloudCatalogUrls: TestMirrors,
                utcNow: () => now);

            Assert.False(await offlineService.RefreshCloudCatalogIfNeededAsync(force: true));
            Assert.Same(PrismRadioCatalogEngine.Default, offlineService.ActiveCatalogEngine);
            Assert.False(File.Exists(offlineCache));
        }

        // 2. Mirror 1 returns 503, Mirror 2 returns corrupt JSON -> Mirror 3 (staggered) wins cleanly!
        var failoverCache = Path.Combine(_tempRoot, "failover", "radio-catalog-v1.json");
        var mirror3Json = BuildCatalogJson(trackCount: 64, idPrefix: "mirror3");
        var requestedMirrors = new ConcurrentQueue<string>();

        using var failoverHttp = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            requestedMirrors.Enqueue(url);
            if (url == Mirror1Url)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = req };
            }

            if (url == Mirror2Url)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{ invalid }", Encoding.UTF8, "application/json"),
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(mirror3Json, Encoding.UTF8, "application/json"),
                RequestMessage = req
            };
        }));

        var failoverService = new HitsService(
            settings,
            catalogEngine: null,
            cloudCachePath: failoverCache,
            cloudHttpClient: failoverHttp,
            cloudCatalogUrls: TestMirrors,
            utcNow: () => now);

        Assert.True(await failoverService.RefreshCloudCatalogIfNeededAsync(force: true));
        Assert.Equal(64, failoverService.ActiveCatalogEngine.Catalog.Tracks.Count);
        Assert.Contains(failoverService.ActiveCatalogEngine.Catalog.Tracks, t => t.Id == "mirror3-001");
        Assert.Contains(Mirror3Url, requestedMirrors);
        Assert.True(File.Exists(failoverCache));
    }

    [Fact]
    public async Task CloudCatalogSync_EnforcesSixHourTtlForceFlagOfflineSettingAndConcurrencyDeduplication()
    {
        Directory.CreateDirectory(_tempRoot);
        var cachePath = Path.Combine(_tempRoot, "ttl", "radio-catalog-v1.json");
        var currentNow = new DateTimeOffset(2026, 12, 22, 1, 0, 0, TimeSpan.Zero);
        var version = 1;
        var mirror1Calls = 0;

        using var http = new HttpClient(new AsyncStubHandler(async (req, ct) =>
        {
            if (req.RequestUri?.AbsoluteUri == Mirror1Url)
            {
                Interlocked.Increment(ref mirror1Calls);
                await Task.Delay(80, ct);
                var payload = BuildCatalogJson(trackCount: 52 + version, idPrefix: $"ver{version}");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                    RequestMessage = req
                };
            }

            await Task.Delay(500, ct);
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = req };
        }));

        var settings = new InMemorySettingsService(onlineModeEnabled: true);
        var service = new HitsService(
            settings,
            catalogEngine: null,
            cloudCachePath: cachePath,
            cloudHttpClient: http,
            cloudCatalogUrls: TestMirrors,
            utcNow: () => currentNow);

        // 1. Concurrency deduplication: 6 parallel calls -> only 1 mirror-1 fetch round, exactly 1 returns true
        var concurrentResults = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(_ => service.RefreshCloudCatalogIfNeededAsync(force: true)));
        Assert.Equal(1, concurrentResults.Count(r => r));
        Assert.Equal(1, Volatile.Read(ref mirror1Calls));
        Assert.Equal(53, service.ActiveCatalogEngine.Catalog.Tracks.Count);

        // 2. Within 6h TTL (5h 59m later): force=false skips fetch completely
        version = 2;
        currentNow = currentNow.AddHours(5).AddMinutes(59);
        Assert.False(await service.RefreshCloudCatalogIfNeededAsync(force: false));
        Assert.Equal(1, Volatile.Read(ref mirror1Calls));

        // 3. Explicit force=true bypasses 6h TTL and updates catalog
        Assert.True(await service.RefreshCloudCatalogIfNeededAsync(force: true));
        Assert.Equal(2, Volatile.Read(ref mirror1Calls));
        Assert.Equal(54, service.ActiveCatalogEngine.Catalog.Tracks.Count);

        // 4. After >= 6h TTL: force=false refreshes automatically
        version = 3;
        currentNow = currentNow.AddHours(6).AddMinutes(1);
        Assert.True(await service.RefreshCloudCatalogIfNeededAsync(force: false));
        Assert.Equal(3, Volatile.Read(ref mirror1Calls));
        Assert.Equal(55, service.ActiveCatalogEngine.Catalog.Tracks.Count);

        // 5. OnlineModeEnabled=false blocks even force=true with zero network requests
        await settings.SaveAsync(settings.Current with { OnlineModeEnabled = false });
        version = 4;
        currentNow = currentNow.AddHours(12);
        Assert.False(await service.RefreshCloudCatalogIfNeededAsync(force: true));
        Assert.Equal(3, Volatile.Read(ref mirror1Calls));
        Assert.Equal(55, service.ActiveCatalogEngine.Catalog.Tracks.Count);
    }

    [Fact]
    public async Task HotSwap_DoesNotInterruptActivePlayingTrackWhileSwitchingUpcomingImmediatelyAndTransitioningAtEndAt()
    {
        Directory.CreateDirectory(_tempRoot);
        var cachePath = Path.Combine(_tempRoot, "hotswap", "radio-catalog-v1.json");
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 22, 6, 0, 15, TimeSpan.Zero));
        var cloudJson = BuildCatalogJson(trackCount: 70, idPrefix: "hotswap-cloud");

        using var http = new HttpClient(new StubHandler(req =>
        {
            if (req.RequestUri?.AbsoluteUri == Mirror1Url)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(cloudJson, Encoding.UTF8, "application/json"),
                    RequestMessage = req
                };
            }

            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = req };
        }));

        var settings = new InMemorySettingsService(onlineModeEnabled: true);
        var hitsService = new HitsService(
            settings,
            catalogEngine: null,
            cloudCachePath: cachePath,
            cloudHttpClient: http,
            cloudCatalogUrls: TestMirrors,
            utcNow: () => clock.GetUtcNow());

        // Refresh snapshot without triggering background race yet (disable online temporarily for deterministic setup)
        await settings.SaveAsync(settings.Current with { OnlineModeEnabled = false });
        await hitsService.RefreshAsync(clock.GetUtcNow());

        var session = new RecordingHitsPlaybackSession();
        var vm = new HitsStatusViewModel(
            hitsService,
            session,
            providers: null,
            audioCache: null,
            audiusCooldown: null,
            timeProvider: clock,
            coverService: null,
            libraryService: null,
            settingsService: settings);

        await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
        Assert.True(vm.IsSessionActive);
        Assert.False(vm.IsPaused);
        Assert.Equal(1, session.PlayCount);

        var playingTrackBeforeSwap = vm.CurrentTrack!;
        Assert.NotNull(playingTrackBeforeSwap);
        Assert.DoesNotContain("hotswap-cloud", playingTrackBeforeSwap.Track.Id, StringComparison.Ordinal);
        Assert.True(clock.GetUtcNow() < playingTrackBeforeSwap.EndAt);

        // Enable online mode and trigger cloud hot-swap mid-song!
        await settings.SaveAsync(settings.Current with { OnlineModeEnabled = true });
        var swapped = await hitsService.RefreshCloudCatalogIfNeededAsync(force: true);
        Assert.True(swapped);

        // 1. Active playing track A MUST NOT be interrupted or replaced mid-song!
        Assert.Equal(1, session.PlayCount);
        Assert.Equal(playingTrackBeforeSwap.Track.Id, vm.CurrentTrack!.Track.Id);
        Assert.Equal(playingTrackBeforeSwap.Track.Title, vm.DisplayTitle);
        Assert.Equal(playingTrackBeforeSwap.Track.Id, session.CurrentTrack!.Id);

        // 2. UpcomingTracks MUST switch immediately to the new cloud catalog!
        Assert.NotEmpty(vm.UpcomingTracks);
        Assert.All(vm.UpcomingTracks, item => Assert.Contains("hotswap-cloud", item.TrackId, StringComparison.Ordinal));

        // 3. Explicit user RefreshCommand triggers force cloud check without interrupting active track A
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(1, session.PlayCount);
        Assert.Equal(playingTrackBeforeSwap.Track.Id, vm.CurrentTrack!.Track.Id);

        // 4. Once track A naturally reaches its EndAt, Tick() seamlessly transitions to the new cloud catalog!
        clock.SetUtcNow(playingTrackBeforeSwap.EndAt.AddSeconds(1));
        vm.Tick();
        Assert.Equal(2, session.PlayCount);
        Assert.Contains("hotswap-cloud", vm.CurrentTrack!.Track.Id, StringComparison.Ordinal);
        Assert.Contains("hotswap-cloud", session.CurrentTrack!.Id, StringComparison.Ordinal);
    }

    private static HttpResponseMessage CreateInvalidResponse(HttpRequestMessage req, string failureCase)
    {
        switch (failureCase)
        {
            case "corrupt-json":
                return OkJson(req, "{ \"schema_version\": 1, broken");
            case "wrong-schema":
                return OkJson(req, BuildCatalogJson(60, "bad-schema", schemaVersion: 2));
            case "wrong-algorithm":
                return OkJson(req, BuildCatalogJson(60, "bad-algo", scheduleAlgorithm: "legacy-v0"));
            case "too-few-channels":
                return OkJson(req, BuildCatalogJson(60, "bad-ch", channelCount: 3));
            case "too-few-tracks":
                return OkJson(req, BuildCatalogJson(49, "bad-cnt"));
            case "zero-duration":
                return OkJson(req, BuildCatalogJson(60, "bad-dur0", overrideFirstDurationMs: 0));
            case "negative-duration":
                return OkJson(req, BuildCatalogJson(60, "bad-durneg", overrideFirstDurationMs: -5000));
            case "duplicate-id":
                return OkJson(req, BuildCatalogJson(60, "bad-dup", duplicateSecondTrackId: true));
            case "audius-id":
                return OkJson(req, BuildCatalogJson(60, "bad-aud", overrideFirstTrackId: "Track-AuDiUs-99"));
            case "http-url-id":
                return OkJson(req, BuildCatalogJson(60, "bad-http", overrideFirstTrackId: "http:evil-track"));
            case "https-url-id":
                return OkJson(req, BuildCatalogJson(60, "bad-https", overrideFirstTrackId: "https:evil-track"));
            case "scheme-url-id":
                return OkJson(req, BuildCatalogJson(60, "bad-scheme", overrideFirstTrackId: "online://bad/track"));
            case "declared-over-2mb":
            {
                var oversized = new byte[(2 * 1024 * 1024) + 64];
                Array.Fill(oversized, (byte)' ');
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(oversized),
                    RequestMessage = req
                };
            }
            case "chunked-over-2mb":
            {
                var oversized = new byte[(2 * 1024 * 1024) + 4096];
                Array.Fill(oversized, (byte)' ');
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContentWithoutLength(oversized),
                    RequestMessage = req
                };
            }
            case "unsafe-redirect-302":
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found) { RequestMessage = req };
                redirect.Headers.Location = new Uri("https://evil.example.com/catalog.json");
                return redirect;
            }
            case "unsafe-final-host":
            {
                var valid = BuildCatalogJson(60, "evil-host");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(valid, Encoding.UTF8, "application/json"),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://evil.example.com/catalog.json")
                };
            }
            case "unsafe-http-downgrade":
            {
                var valid = BuildCatalogJson(60, "http-down");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(valid, Encoding.UTF8, "application/json"),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://cdn.jsdelivr.net/gh/shanbei2033/prismwave-hits@main/radio/radio-catalog-v1.json")
                };
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(failureCase), failureCase, null);
        }
    }

    private static HttpResponseMessage OkJson(HttpRequestMessage req, string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
        RequestMessage = req
    };

    private static string BuildCatalogJson(
        int trackCount,
        string idPrefix,
        int schemaVersion = 1,
        string scheduleAlgorithm = "prism-radio-v1",
        int channelCount = 4,
        long? overrideFirstDurationMs = null,
        bool duplicateSecondTrackId = false,
        string? overrideFirstTrackId = null)
    {
        var allChannels = new object[]
        {
            new
            {
                id = "curated-fm",
                name_zh_hans = "精选综合 FM",
                name_zh_hant = "精選綜合 FM",
                name_en = "Curated FM",
                tagline_zh_hans = "云端同步歌单",
                tagline_zh_hant = "雲端同步歌單",
                tagline_en = "Cloud synced playlist",
                uses_dayparts = true
            },
            new
            {
                id = "cpop-fm",
                name_zh_hans = "华语金曲 FM",
                name_zh_hant = "華語金曲 FM",
                name_en = "Mandopop FM",
                tagline_zh_hans = "华语精选",
                tagline_zh_hant = "華語精選",
                tagline_en = "Mandopop selection",
                uses_dayparts = false
            },
            new
            {
                id = "western-fm",
                name_zh_hans = "欧美流行 FM",
                name_zh_hant = "歐美流行 FM",
                name_en = "Western Pop FM",
                tagline_zh_hans = "欧美精选",
                tagline_zh_hant = "歐美精選",
                tagline_en = "Western selection",
                uses_dayparts = false
            },
            new
            {
                id = "night-citypop-fm",
                name_zh_hans = "深夜微醺 FM",
                name_zh_hant = "深夜微醺 FM",
                name_en = "Late Night FM",
                tagline_zh_hans = "深夜精选",
                tagline_zh_hant = "深夜精選",
                tagline_en = "Late night selection",
                uses_dayparts = false
            }
        };

        var channels = allChannels.Take(channelCount).ToArray();
        var channelIds = new[] { "curated-fm", "cpop-fm", "western-fm", "night-citypop-fm" }.Take(channelCount).ToArray();
        var dayparts = new[] { "morning", "afternoon", "evening", "latenight" };

        var tracks = new List<object>(trackCount);
        for (var i = 1; i <= trackCount; i++)
        {
            var id = $"{idPrefix}-{i:000}";
            if (i == 1 && overrideFirstTrackId is not null)
            {
                id = overrideFirstTrackId;
            }
            else if (i == 2 && duplicateSecondTrackId)
            {
                id = overrideFirstTrackId ?? $"{idPrefix}-001";
            }

            var durationMs = i == 1 && overrideFirstDurationMs.HasValue
                ? overrideFirstDurationMs.Value
                : 210_000L + (i % 7) * 10_000L;

            tracks.Add(new
            {
                id,
                title = $"Cloud Song {idPrefix} #{i}",
                artist = $"Artist {i}",
                album = $"Album {i}",
                duration_ms = durationMs,
                channels = channelIds,
                dayparts
            });
        }

        return JsonSerializer.Serialize(new
        {
            schema_version = schemaVersion,
            schedule_algorithm = scheduleAlgorithm,
            timezone = "Asia/Shanghai",
            channels,
            tracks
        });
    }

    private sealed class StreamContentWithoutLength(byte[] payload) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => stream.WriteAsync(payload, 0, payload.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private sealed class AsyncStubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;
    }

    private sealed class InMemorySettingsService(bool onlineModeEnabled) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new(
            "zh-CN",
            false,
            onlineModeEnabled,
            AudioOutputPolicy.WasapiSharedId,
            "auto",
            true,
            220,
            [],
            [],
            [],
            [],
            [],
            [],
            new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.MinValue, new Dictionary<string, object?>()));

        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingHitsPlaybackSession : IHitsPlaybackSession
    {
        public int BeginCount { get; private set; }
        public int PlayCount { get; private set; }
        public bool IsActive { get; private set; }
        public TrackModel? CurrentTrack { get; private set; }
        public double PositionSeconds { get; private set; }
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying { get; private set; }
        public string? Error => null;
        public event EventHandler? StateChanged;

        public long Begin()
        {
            BeginCount++;
            IsActive = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return BeginCount;
        }

        public void Play(TrackModel track)
        {
            PlayCount++;
            CurrentTrack = track;
            IsPlaying = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void PlayLive(TrackModel track, double offset)
        {
            PositionSeconds = offset;
            Play(track);
        }

        public void Pause()
        {
            IsPlaying = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Resume()
        {
            IsPlaying = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Seek(double seconds) => PositionSeconds = seconds;
        public void Stop() => IsPlaying = false;

        public void End()
        {
            IsActive = false;
            CurrentTrack = null;
            IsPlaying = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
