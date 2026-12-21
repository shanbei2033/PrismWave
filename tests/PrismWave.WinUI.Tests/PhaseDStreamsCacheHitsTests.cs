using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Hits;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class PhaseDStreamsCacheHitsTests
{
    static PhaseDStreamsCacheHitsTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    // -------------------------------------------------------------------------
    // 1. QQ Search (shc6 -> shc -> smartbox, JSONP, GB18030, media_mid, HD cover)
    //    & Batched POST musicu.fcg (req_0..req_4, dual comm)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task QqSearch_UsesShc6JsonpGb18030_ParsesMediaMidAndUpgradesHdCover()
    {
        var handler = new QqSearchAndResolveHandler();
        using var client = new HttpClient(handler);
        var service = new OnlineProviderService(client);

        var results = await service.SearchProviderAsync("晴天 周杰伦", "qq");

        var track = Assert.Single(results);
        Assert.Equal("qq", track.Provider);
        Assert.Equal("SONG456", track.ProviderTrackId);
        Assert.Equal("晴天", track.Title);
        Assert.Equal("周杰伦", track.Artist);
        Assert.Equal("叶惠美", track.Album);
        Assert.Equal(269, track.DurationSeconds);
        Assert.Equal("https://y.gtimg.cn/music/photo_new/T002R800x800M000ALB789.jpg", track.CoverUrl);
        Assert.Contains(handler.RequestedHosts, host => host == "shc6.y.qq.com");
        Assert.DoesNotContain(handler.RequestedUris, uri =>
            uri.Host == "c.y.qq.com" && uri.AbsolutePath.Contains("client_search_cp", StringComparison.Ordinal));

        var resolved = await service.ResolveAsync("qq", "SONG456", track.CoverUrl, track.DurationSeconds);

        Assert.NotNull(resolved);
        Assert.Equal("https://dl.stream.qqmusic.qq.com/M800MEDIA123.mp3", resolved.PlaybackUrl);
        Assert.Equal(OnlineQualityPreference.High, resolved.Quality);
        Assert.Equal(2, handler.MusicuPostBodies.Count);

        using var firstBody = JsonDocument.Parse(handler.MusicuPostBodies[0]);
        Assert.Equal(24, firstBody.RootElement.GetProperty("comm").GetProperty("ct").GetInt32());
        Assert.Equal(0, firstBody.RootElement.GetProperty("comm").GetProperty("cv").GetInt32());
        Assert.Equal("yqq", firstBody.RootElement.GetProperty("comm").GetProperty("platform").GetString());
        Assert.Equal("F000MEDIA123.flac", firstBody.RootElement.GetProperty("req_0").GetProperty("param").GetProperty("filename")[0].GetString());
        Assert.Equal("M800MEDIA123.mp3", firstBody.RootElement.GetProperty("req_1").GetProperty("param").GetProperty("filename")[0].GetString());
        Assert.Equal("M500MEDIA123.mp3", firstBody.RootElement.GetProperty("req_2").GetProperty("param").GetProperty("filename")[0].GetString());
        Assert.Equal("C400MEDIA123.m4a", firstBody.RootElement.GetProperty("req_3").GetProperty("param").GetProperty("filename")[0].GetString());
        Assert.False(firstBody.RootElement.GetProperty("req_4").GetProperty("param").TryGetProperty("filename", out _));

        using var secondBody = JsonDocument.Parse(handler.MusicuPostBodies[1]);
        Assert.Equal(11, secondBody.RootElement.GetProperty("comm").GetProperty("ct").GetInt32());
        Assert.Equal(13050008, secondBody.RootElement.GetProperty("comm").GetProperty("cv").GetInt32());
    }

    [Fact]
    public async Task QqSearch_FallsBackFromShc6ToShc_ThenSmartbox()
    {
        var shcHandler = new QqFallbackChainHandler(shc6Fails: true, shcFails: false);
        using var shcClient = new HttpClient(shcHandler);
        var shcService = new OnlineProviderService(shcClient);

        var fromShc = await shcService.SearchProviderAsync("夜曲", "qq");
        Assert.Equal("SHC_MID", Assert.Single(fromShc).ProviderTrackId);
        Assert.Equal(["shc6.y.qq.com", "shc.y.qq.com"], shcHandler.SearchHosts);

        var smartHandler = new QqFallbackChainHandler(shc6Fails: true, shcFails: true);
        using var smartClient = new HttpClient(smartHandler);
        var smartService = new OnlineProviderService(smartClient);

        var fromSmartbox = await smartService.SearchProviderAsync("夜曲", "qq");
        Assert.Equal("SMART_MID", Assert.Single(fromSmartbox).ProviderTrackId);
        Assert.Equal(["shc6.y.qq.com", "shc.y.qq.com", "c.y.qq.com"], smartHandler.SearchHosts);
    }

    // -------------------------------------------------------------------------
    // 2. NetEase POST interface3 player/url/v1 + freeTrialInfo rejection
    // -------------------------------------------------------------------------

    [Fact]
    public async Task NeteaseResolve_UsesInterface3V1PostWithPcCookie_AndRejectsFreeTrialInfoObject()
    {
        var trialHandler = new NeteaseV1Handler(returnTrialObject: true);
        using var trialClient = new HttpClient(trialHandler);
        var trialService = new OnlineProviderService(trialClient);

        var trialResolved = await trialService.ResolveAsync("netease", "999", durationSeconds: 240);

        Assert.Null(trialResolved);
        var postRequest = Assert.Single(trialHandler.V1Requests);
        Assert.Equal(HttpMethod.Post, postRequest.Method);
        Assert.Equal("interface3.music.163.com", postRequest.Uri.Host);
        Assert.Equal("/api/song/enhance/player/url/v1", postRequest.Uri.AbsolutePath);
        Assert.Contains("ids=%5B999%5D", postRequest.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("level=lossless", postRequest.Body, StringComparison.Ordinal);
        Assert.Contains("encodeType=flac", postRequest.Body, StringComparison.Ordinal);
        Assert.Contains("os=pc", postRequest.Cookie, StringComparison.Ordinal);
        Assert.Contains("appver=3.0.18.203152", postRequest.Cookie, StringComparison.Ordinal);
        Assert.Contains("channel=netease", postRequest.Cookie, StringComparison.Ordinal);
        Assert.Equal(0, trialHandler.LegacyGetCount);

        var fullHandler = new NeteaseV1Handler(returnTrialObject: false);
        using var fullClient = new HttpClient(fullHandler);
        var fullService = new OnlineProviderService(fullClient);

        var fullResolved = await fullService.ResolveAsync("netease", "1001", durationSeconds: 240);
        Assert.NotNull(fullResolved);
        Assert.Equal("https://m8.music.126.net/full-1001.flac", fullResolved.PlaybackUrl);
        Assert.Equal(OnlineQualityPreference.Lossless, fullResolved.Quality);
    }

    [Fact]
    public async Task NeteaseResolve_FallsBackToMusic163V1WhenInterface3Fails()
    {
        var handler = new NeteaseV1Handler(returnTrialObject: false, failInterface3: true);
        using var client = new HttpClient(handler);
        var service = new OnlineProviderService(client);

        var resolved = await service.ResolveAsync("netease", "2002", durationSeconds: 210);

        Assert.NotNull(resolved);
        Assert.Equal("https://m8.music.126.net/full-2002.flac", resolved.PlaybackUrl);
        Assert.Equal(["interface3.music.163.com", "music.163.com"], handler.V1Requests.Select(r => r.Uri.Host).ToArray());
    }

    // -------------------------------------------------------------------------
    // 3. 30s VIP Trial Byte-Rate Guard + GDStudio br/size Guard & Split 429
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(480_000, 240, true)]     // 30s 128 kbps trial (< 520 KB)
    [InlineData(1_200_000, 240, true)]   // 30s 320 kbps trial (< 240 * 8500 = 2_040_000)
    [InlineData(519_999, 95, true)]      // Under 520 KB floor on full track
    [InlineData(2_880_000, 240, false)]  // Real 96 kbps full song
    [InlineData(3_840_000, 240, false)]  // Real 128 kbps full song
    [InlineData(9_600_000, 240, false)]  // Real 320 kbps full song
    [InlineData(200_000, 60, false)]     // Short interlude (< 90s)
    public void AudioStreamTrialGuard_EvaluatesByteRateThresholds(
        long contentLength,
        double durationSeconds,
        bool expectedTrial)
    {
        Assert.Equal(expectedTrial, AudioStreamTrialGuard.IsLikelyTrialClip(contentLength, durationSeconds));
    }

    [Fact]
    public async Task GdStudioResolve_RejectsTrialByBrAndSize_AndAcceptsFullDuration()
    {
        var trialHandler = new GdStudioTrialAndSplitHandler(serveTrial: true);
        using var trialClient = new HttpClient(trialHandler);
        var trialService = new OnlineProviderService(trialClient);

        Assert.Null(await trialService.ResolveAsync("kuwo", "trial-track", durationSeconds: 240));

        var fullHandler = new GdStudioTrialAndSplitHandler(serveTrial: false);
        using var fullClient = new HttpClient(fullHandler);
        var fullService = new OnlineProviderService(fullClient);

        var resolved = await fullService.ResolveAsync("kuwo", "full-track", durationSeconds: 240);
        Assert.NotNull(resolved);
        Assert.Equal("https://cdn.example.test/full-kuwo.mp3", resolved.PlaybackUrl);
    }

    [Fact]
    public async Task GdStudio429_SplitsPlaybackAndMetadataDeferralTimestamps()
    {
        var clock = new ManualClock();
        var handler = new GdStudioTrialAndSplitHandler(serveTrial: false, throttleMetadata: true);
        using var client = new HttpClient(handler);
        var service = new OnlineProviderService(client, clock);

        // Metadata/search 429 defers only metadata calls, never active playback types=url.
        var searchFirst = await service.SearchProviderAsync("Song", "kuwo");
        Assert.Empty(searchFirst);
        var searchSecond = await service.SearchProviderAsync("Another", "kuwo");
        Assert.Empty(searchSecond);
        Assert.Equal(1, handler.MetadataCalls);

        var playbackResolved = await service.ResolveAsync("kuwo", "full-track", durationSeconds: 240);
        Assert.NotNull(playbackResolved);
        Assert.Equal(1, handler.PlaybackCalls);

        // Playback 429 defers playback independently after metadata reopens.
        clock.Advance(TimeSpan.FromSeconds(35));
        handler.ThrottleMetadata = false;
        handler.ThrottlePlayback = true;

        Assert.Null(await service.ResolveAsync("kuwo", "track-2", durationSeconds: 240));
        Assert.Null(await service.ResolveAsync("kuwo", "track-3", durationSeconds: 240));
        Assert.Equal(2, handler.PlaybackCalls);

        var reopenedSearch = await service.SearchProviderAsync("Third", "kuwo");
        Assert.NotEmpty(reopenedSearch);
        Assert.True(handler.MetadataCalls >= 2);
    }

    // -------------------------------------------------------------------------
    // 4. OnlineAudioCache Hardening (Magic Bytes + 30s Trial + VIP Key Isolation)
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("<html><body>403 Forbidden</body></html>", "application/octet-stream")]
    [InlineData("  {\"code\":403,\"msg\":\"denied\"}", "application/octet-stream")]
    [InlineData("[{\"error\":\"blocked\"}]", "audio/mpeg")]
    [InlineData("NOT_AN_AUDIO_CONTAINER_PAYLOAD", "application/octet-stream")]
    public async Task OnlineAudioCache_RejectsHtmlJsonAndInvalidMagicPayloads(string payload, string contentType)
    {
        using var directory = new TemporaryDirectory();
        var bytes = Encoding.UTF8.GetBytes(payload);
        using var client = new HttpClient(new ByteContentHandler(bytes, contentType));
        using var cache = new OnlineAudioCache(new FakeSettingsService(CreateSettings(directory.Path, 50_000_000)), client);
        var track = CreateRemoteTrack("poisoned", durationSeconds: 60);

        await cache.CacheAsync(track, new OnlinePlaybackResolution("https://cdn.test/song.mp3", "netease"));

        Assert.Null(cache.TryGetCachedTrack(track));
        Assert.Equal(0, cache.Status.FileCount);
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
    }

    [Theory]
    [MemberData(nameof(ValidAudioMagicHeaders))]
    public async Task OnlineAudioCache_AcceptsAllSupportedAudioContainerMagicBytes(string label, byte[] magicPrefix)
    {
        Assert.True(AudioStreamTrialGuard.HasValidAudioMagicBytes(magicPrefix), $"Expected {label} to pass magic check.");
        using var directory = new TemporaryDirectory();
        var payload = new byte[256];
        Buffer.BlockCopy(magicPrefix, 0, payload, 0, magicPrefix.Length);
        using var client = new HttpClient(new ByteContentHandler(payload, "application/octet-stream"));
        using var cache = new OnlineAudioCache(new FakeSettingsService(CreateSettings(directory.Path, 50_000_000)), client);
        var track = CreateRemoteTrack($"valid-{label}", durationSeconds: 60);

        await cache.CacheAsync(track, new OnlinePlaybackResolution($"https://cdn.test/{label}.bin", "netease"));

        Assert.NotNull(cache.TryGetCachedTrack(track));
        Assert.Equal(1, cache.Status.FileCount);
    }

    public static IEnumerable<object[]> ValidAudioMagicHeaders()
    {
        yield return ["id3", new byte[] { (byte)'I', (byte)'D', (byte)'3', 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }];
        yield return ["mp3-sync", new byte[] { 0xFF, 0xFB, 0x90, 0x64, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }];
        yield return ["adts-sync", new byte[] { 0xFF, 0xF1, 0x50, 0x80, 0x00, 0x1F, 0xFC, 0x00, 0x00, 0x00, 0x00, 0x00 }];
        yield return ["flac", new byte[] { (byte)'f', (byte)'L', (byte)'a', (byte)'C', 0x00, 0x00, 0x00, 0x22, 0x00, 0x00, 0x00, 0x00 }];
        yield return ["mp4-ftyp", new byte[] { 0x00, 0x00, 0x00, 0x20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'M', (byte)'4', (byte)'A', (byte)' ' }];
        yield return ["ogg", new byte[] { (byte)'O', (byte)'g', (byte)'g', (byte)'S', 0x00, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }];
        yield return ["riff", new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0x24, 0x00, 0x00, 0x00, (byte)'W', (byte)'A', (byte)'V', (byte)'E' }];
        yield return ["mac", new byte[] { (byte)'M', (byte)'A', (byte)'C', (byte)' ', 0x99, 0x0F, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }];
        yield return ["wvpk", new byte[] { (byte)'w', (byte)'v', (byte)'p', (byte)'k', 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }];
        yield return ["opus", new byte[] { (byte)'O', (byte)'p', (byte)'u', (byte)'s', (byte)'H', (byte)'e', (byte)'a', (byte)'d', 0x01, 0x02, 0x00, 0x00 }];
    }

    [Fact]
    public async Task OnlineAudioCache_Rejects30sVipTrialClips_AndAcceptsFullLengthStream()
    {
        using var directory = new TemporaryDirectory();
        var track = CreateRemoteTrack("vip-song", durationSeconds: 240);

        // 30s 320 kbps trial (~1.2 MB) < 240 * 8500 (2.04 MB) -> rejected
        var trialBytes = CreateMp3Bytes(1_200_000);
        using (var trialClient = new HttpClient(new ByteContentHandler(trialBytes, "audio/mpeg")))
        using (var cache = new OnlineAudioCache(new FakeSettingsService(CreateSettings(directory.Path, 50_000_000)), trialClient))
        {
            await cache.CacheAsync(track, new OnlinePlaybackResolution("https://cdn.test/trial.mp3", "netease"));
            Assert.Null(cache.TryGetCachedTrack(track));
            Assert.Empty(Directory.EnumerateFiles(directory.Path));
        }

        // Real full song (2.1 MB >= 2.04 MB) -> cached
        var fullBytes = CreateMp3Bytes(2_100_000);
        using (var fullClient = new HttpClient(new ByteContentHandler(fullBytes, "audio/mpeg")))
        using (var cache = new OnlineAudioCache(new FakeSettingsService(CreateSettings(directory.Path, 50_000_000)), fullClient))
        {
            await cache.CacheAsync(track, new OnlinePlaybackResolution("https://cdn.test/full.mp3", "netease"));
            Assert.NotNull(cache.TryGetCachedTrack(track));
            Assert.Equal(1, cache.Status.FileCount);
        }
    }

    [Fact]
    public async Task OnlineAudioCache_VipCacheKeyIsolatesFreeAndVipWithoutWipingCache()
    {
        using var directory = new TemporaryDirectory();
        var account = new ToggleAccountService();
        var settings = new FakeSettingsService(CreateSettings(directory.Path, 50_000_000));
        using var client = new HttpClient(new ByteContentHandler(CreateFlacBytes(2048), "audio/flac"));
        using var cache = new OnlineAudioCache(settings, client, account);
        var track = CreateRemoteTrack("upgradeable", durationSeconds: 60);
        var cacheChangedCount = 0;
        cache.CacheChanged += (_, _) => cacheChangedCount++;

        // Signed out: cache free track
        await cache.CacheAsync(track, new OnlinePlaybackResolution(
            "https://cdn.test/free.mp3", "netease", IsAuthenticatedSource: false));
        var freeHit = cache.TryGetCachedTrack(track);
        Assert.NotNull(freeHit);

        // Sign into NetEase VIP: old free cache must NOT be returned; VIP entry caches under distinct key
        account.SetAuthenticated(true);
        Assert.True(cacheChangedCount >= 2);
        Assert.Null(cache.TryGetCachedTrack(track));

        await cache.CacheAsync(track, new OnlinePlaybackResolution(
            "https://cdn.test/vip.flac", "netease", IsAuthenticatedSource: true));
        var vipHit = cache.TryGetCachedTrack(track);
        Assert.NotNull(vipHit);
        Assert.NotEqual(freeHit.PlaybackUrl, vipHit.PlaybackUrl);
        Assert.Equal(2, cache.Status.FileCount);

        // Signing back out preserves the earlier free file without wiping the whole cache
        account.SetAuthenticated(false);
        var restoredFreeHit = cache.TryGetCachedTrack(track);
        Assert.NotNull(restoredFreeHit);
        Assert.Equal(freeHit.PlaybackUrl, restoredFreeHit.PlaybackUrl);
    }

    [Fact]
    public async Task OnlineAudioCache_NonAccountProvidersStillHitCacheWhileNeteaseVipIsSignedIn()
    {
        using var directory = new TemporaryDirectory();
        var account = new ToggleAccountService();
        account.SetAuthenticated(true);
        var settings = new FakeSettingsService(CreateSettings(directory.Path, 50_000_000));
        using var client = new HttpClient(new ByteContentHandler(CreateMp3Bytes(2048), "audio/mpeg"));
        using var cache = new OnlineAudioCache(settings, client, account);
        var kuwoTrack = CreateRemoteTrack("kuwo-1", durationSeconds: 60) with
        {
            Path = "online://kuwo/kuwo-1",
            Provider = "kuwo"
        };

        await cache.CacheAsync(kuwoTrack, new OnlinePlaybackResolution(
            "https://cdn.test/kuwo-1.mp3", "kuwo", IsAuthenticatedSource: false));

        var hit = cache.TryGetCachedTrack(kuwoTrack);
        Assert.NotNull(hit);
        Assert.StartsWith("file://", hit.PlaybackUrl, StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // 5. PlaybackService Serialized Next-Track Queue Pre-Caching
    // -------------------------------------------------------------------------

    [Fact]
    public async Task PlaybackService_SerializesNextTrackPrecacheAfterCurrentCacheAndSmoothPlayback()
    {
        var track1 = CreateRemoteTrack("q1", durationSeconds: 60);
        var track2 = CreateRemoteTrack("q2", durationSeconds: 60);
        var settings = new FakeSettingsService(CreateSettings(Path.GetTempPath(), 50_000_000));
        var resolver = new TrackingPlaybackResolver();
        var cache = new TrackingAudioCache();
        var factory = new FakePlaybackEngineFactory();
        var dispatcher = new SyncUiDispatcher();
        using var playback = new PlaybackService(settings, resolver, cache, dispatcher, factory)
        {
            NextTrackPrecacheDelay = TimeSpan.FromMilliseconds(30)
        };

        playback.Play(track1, [track1, track2]);
        var engine = factory.Created.Single();
        var (_, _, sequence, key) = engine.LastLoad!.Value;
        engine.IsPlaying = true;
        engine.RaisePlaybackStarted(sequence, key);

        // Current track cache starts first and blocks on gate; next track must wait.
        await cache.FirstCacheStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(80);
        Assert.DoesNotContain(track2.Id, resolver.ResolvedTrackIds);

        // Once current track cache finishes, next track is silently resolved and cached.
        cache.ReleaseFirstCache.TrySetResult();
        await cache.SecondCacheCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Contains(track2.Id, resolver.ResolvedTrackIds);
        Assert.Equal(track1.Id, playback.CurrentTrack?.Id);
        Assert.Equal(PlaybackStatus.Playing, playback.Status);
    }

    [Fact]
    public async Task PlaybackService_CancelsAndReschedulesNextTrackPrecacheOnReorderAndSingleMode()
    {
        var track1 = CreateRemoteTrack("r1", durationSeconds: 60);
        var track2 = CreateRemoteTrack("r2", durationSeconds: 60);
        var track3 = CreateRemoteTrack("r3", durationSeconds: 60);
        var settings = new FakeSettingsService(CreateSettings(Path.GetTempPath(), 50_000_000));
        var resolver = new TrackingPlaybackResolver();
        var cache = new TrackingAudioCache(holdFirst: false);
        var factory = new FakePlaybackEngineFactory();
        using var playback = new PlaybackService(settings, resolver, cache, new SyncUiDispatcher(), factory)
        {
            NextTrackPrecacheDelay = TimeSpan.FromMilliseconds(120)
        };

        playback.Play(track1, [track1, track2, track3]);
        var engine = factory.Created.Single();
        var (_, _, sequence, key) = engine.LastLoad!.Value;
        engine.IsPlaying = true;
        engine.RaisePlaybackStarted(sequence, key);

        // Reorder before delay elapses so track3 becomes next instead of track2.
        playback.ReorderQueue([playback.CurrentTrack!, track3, track2]);
        await cache.WaitForCachedTrackAsync(track3.Id, TimeSpan.FromSeconds(2));
        Assert.DoesNotContain(track2.Id, resolver.ResolvedTrackIds);

        // Switch to Single mode (no separate next track) and verify clean Dispose.
        playback.CycleMode();
        Assert.Equal(PlaybackMode.Single, playback.Mode);
        Assert.Null(playback.PeekUpcomingTrack());
    }

    // -------------------------------------------------------------------------
    // 6. OnlineAccountService Manual MUSIC_U Cookie Sign-In
    // -------------------------------------------------------------------------

    [Fact]
    public async Task OnlineAccountService_SignInWithNeteaseCookieAsync_VerifiesPersistsAndFiresEvent()
    {
        var handler = new NeteaseAccountValidationHandler();
        var store = new InMemoryCredentialStore();
        using var account = new OnlineAccountService(
            store,
            new HttpClient(handler, disposeHandler: false),
            new HttpClient(new NeteaseAccountValidationHandler(), disposeHandler: false));
        var events = new List<OnlineAccountSnapshot>();
        account.AccountChanged += (_, s) => events.Add(s);

        // Full cookie header with extra ignored fields
        var snapshot = await account.SignInWithNeteaseCookieAsync(
            "Cookie: MUSIC_U=valid-vip-token-0123456789; __csrf=csrf123; ignored=drop");

        Assert.Equal(OnlineProviderAuthState.Authenticated, snapshot.State);
        Assert.Equal("黑胶VIP用户", snapshot.DisplayName);
        Assert.Equal("https://p1.music.126.net/avatar.jpg", snapshot.AvatarUrl);
        Assert.Equal(OnlineProviderAuthState.Authenticated, events[^1].State);
        Assert.Single(store.Saved);
        Assert.Contains("MUSIC_U", store.Saved[0].Secret, StringComparison.Ordinal);
        Assert.DoesNotContain("ignored", store.Saved[0].Secret, StringComparison.Ordinal);

        // Bare token paste also succeeds
        var bareSnapshot = await account.SignInWithNeteaseCookieAsync("valid-bare-token-0123456789abcdef");
        Assert.Equal(OnlineProviderAuthState.Authenticated, bareSnapshot.State);
        var eventsBeforeInvalid = events.Count;

        // Expired/invalid cookie while already Authenticated fails cleanly without persisting,
        // leaking token, overwriting the valid Authenticated snapshot, or broadcasting Failed AccountChanged.
        var invalidSnapshot = await account.SignInWithNeteaseCookieAsync("MUSIC_U=expired-secret-token-9999999");
        Assert.Equal(OnlineProviderAuthState.Failed, invalidSnapshot.State);
        Assert.DoesNotContain("expired-secret-token", invalidSnapshot.ToString(), StringComparison.Ordinal);
        Assert.Equal(OnlineProviderAuthState.Authenticated, account.GetSnapshot("netease").State);
        Assert.NotNull(await account.GetSessionAsync("netease", CancellationToken.None));
        Assert.Equal(eventsBeforeInvalid, events.Count);
        Assert.Equal(2, store.Saved.Count);

        // Non-ASCII bare token is rejected cleanly while preserving authenticated session.
        var nonAsciiSnapshot = await account.SignInWithNeteaseCookieAsync("无效令牌测试非ASCII字符串12345");
        Assert.Equal(OnlineProviderAuthState.Failed, nonAsciiSnapshot.State);
        Assert.Equal(OnlineProviderAuthState.Authenticated, account.GetSnapshot("netease").State);
        Assert.Equal(eventsBeforeInvalid, events.Count);
    }

    // -------------------------------------------------------------------------
    // 7. HITS Radio: No OnlineProviderTrackId Leak, Degraded Audius China Bypass,
    //    Live Offset Clamp & Expiry Bail, NextTrack Cache-First <50ms Rollover
    // -------------------------------------------------------------------------

    [Fact]
    public async Task HitsService_DoesNotLeakStationTrackIdIntoOnlineProviderTrackIdForAudiusOrEditorial()
    {
        using var directory = new TemporaryDirectory();
        var scheduleJson = """
            {
              "schema_version": 1,
              "station_id": "prismwave-hits",
              "edition_date": "2026-07-10",
              "timezone": "UTC",
              "generated_at": "2026-07-10T09:50:00Z",
              "service_windows": [],
              "off_air_windows": [],
              "tracks": [
                {
                  "slot": 1,
                  "station_track_id": "hits:aud-slot-1",
                  "window": "Morning",
                  "start_at": "2026-07-10T10:00:00Z",
                  "end_at": "2026-07-10T10:04:00Z",
                  "duration_ms": 240000,
                  "title": "Audius Song",
                  "artist": "Indie Artist",
                  "album": "Indie Album",
                  "audio_provider": "audius",
                  "provider_track_id": "aud-123",
                  "cover_url": "https://y.gtimg.cn/music/photo_new/T002R300x300M000abc.jpg"
                },
                {
                  "slot": 2,
                  "station_track_id": "hits:ed-slot-2",
                  "window": "Morning",
                  "start_at": "2026-07-10T10:04:00Z",
                  "end_at": "2026-07-10T10:08:00Z",
                  "duration_ms": 240000,
                  "title": "Editorial Song",
                  "artist": "Editor",
                  "album": "Editorial",
                  "audio_provider": "editorial",
                  "provider_track_id": "hits:ed-slot-2",
                  "audio_url": "https://audio.test/editorial.mp3"
                },
                {
                  "slot": 3,
                  "station_track_id": "hits:ne-slot-3",
                  "window": "Morning",
                  "start_at": "2026-07-10T10:08:00Z",
                  "end_at": "2026-07-10T10:12:00Z",
                  "duration_ms": 240000,
                  "title": "NetEase Song",
                  "artist": "CN Artist",
                  "album": "CN Album",
                  "audio_provider": "netease",
                  "provider_track_id": "987654",
                  "audio_url": "https://audio.test/netease.mp3"
                }
              ]
            }
            """;
        var manifestJson = """
            {
              "schema_version": 1,
              "station_id": "prismwave-hits",
              "active_edition_date": "2026-07-10",
              "schedule_url": "https://hits.test/2026-07-10.json"
            }
            """;
        using var client = new HttpClient(new HitsStubHandler(manifestJson, scheduleJson));
        var service = new HitsService(client, new Uri("https://hits.test/latest.json"), directory.Path);

        await service.RefreshAsync(DateTimeOffset.Parse("2026-07-10T10:01:00Z"));

        Assert.Equal(3, service.Current.Tracks.Count);
        Assert.Null(service.Current.Tracks[0].Track.OnlineProviderTrackId);
        Assert.Equal("https://y.gtimg.cn/music/photo_new/T002R800x800M000abc.jpg", service.Current.Tracks[0].Track.CoverPath);
        Assert.Null(service.Current.Tracks[1].Track.OnlineProviderTrackId);
        Assert.Equal("987654", service.Current.Tracks[2].Track.OnlineProviderTrackId);
    }

    [Fact]
    public async Task HitsStatusViewModel_DegradedAudius_SkipsDirectAudiusImmediatelyAndMatchesChinaSuite()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-07-10T10:01:00Z"));
        var cooldown = new HostCooldownGuard(TimeSpan.FromSeconds(180), clock);
        cooldown.RecordTransportFailure("api.audius.co");

        var item = new HitsScheduleItemModel(
            1,
            "station-1",
            "Morning",
            clock.GetUtcNow().AddSeconds(-60),
            clock.GetUtcNow().AddSeconds(180),
            new TrackModel(
                "station-1",
                "hits://audius/aud-9",
                "說好不哭",
                "周杰倫",
                "Single",
                "04:00",
                null,
                true,
                "audius",
                "https://api.audius.co/v1/tracks/aud-9/stream",
                DurationSeconds: 240));
        var hits = new FakeHitsService(CreateSnapshot(item, next: null, nowUtc: clock.GetUtcNow(), offset: 60));
        var session = new RecordingHitsSession();
        var providers = new ChinaSuiteStubProviders();
        var vm = new HitsStatusViewModel(hits, session, providers, audioCache: null, audiusCooldown: cooldown, timeProvider: clock);

        await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
        await session.WaitForPlayCountAsync(1, TimeSpan.FromSeconds(2));

        // Direct Audius must be bypassed completely; only the China QQ match (diff 6s <= 10s, Trad->Simp) plays!
        var played = Assert.Single(session.PlayedTracks);
        Assert.Equal("qq", played.Provider);
        Assert.Equal("qq-clean", played.OnlineProviderTrackId);
        Assert.Equal("station-1", played.Id);
        Assert.Contains("qq", providers.SearchedProviders);
        Assert.Contains("kuwo", providers.SearchedProviders);
        Assert.Contains("kugou", providers.SearchedProviders);
    }

    [Fact]
    public async Task HitsStatusViewModel_ClampsLiveOffsetToDurationMinus2s_AndBailsWhenSlotExpired()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2026-07-10T10:03:59Z"));
        var cooldown = new HostCooldownGuard(TimeSpan.FromSeconds(180), clock);
        cooldown.RecordTransportFailure("api.audius.co");

        // Slot runs 10:00:00..10:04:00 (240s), current time is 10:03:59 (239s), China stream is 232s -> clamp to 230s.
        var nearEnd = new HitsScheduleItemModel(
            1,
            "near-end",
            "Morning",
            DateTimeOffset.Parse("2026-07-10T10:00:00Z"),
            DateTimeOffset.Parse("2026-07-10T10:04:00Z"),
            new TrackModel(
                "near-end",
                "hits://audius/near",
                "Midnight",
                "Artist",
                "Album",
                "04:00",
                null,
                true,
                "audius",
                "https://api.audius.co/v1/tracks/near/stream",
                DurationSeconds: 240));
        var hits = new FakeHitsService(CreateSnapshot(nearEnd, next: null, nowUtc: clock.GetUtcNow(), offset: 239));
        var session = new RecordingHitsSession();
        var providers = new ShorterChinaProvider(resolvedDurationSeconds: 232);
        var vm = new HitsStatusViewModel(hits, session, providers, audioCache: null, audiusCooldown: cooldown, timeProvider: clock);

        await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
        await session.WaitForPlayCountAsync(1, TimeSpan.FromSeconds(2));

        Assert.Equal(230.0, session.PlayedOffsets[0], precision: 2);

        // Expired slot (nowUtc >= EndAt) must bail cleanly without calling PlayLive.
        clock.Set(DateTimeOffset.Parse("2026-07-10T10:04:05Z"));
        Assert.False(HitsStatusViewModel.TryComputeLiveOffsetSeconds(nearEnd, clock.GetUtcNow(), 232, out _));

        var expiredSession = new RecordingHitsSession();
        var expiredHits = new FakeHitsService(CreateSnapshot(nearEnd, next: null, nowUtc: clock.GetUtcNow(), offset: 245));
        var expiredVm = new HitsStatusViewModel(expiredHits, expiredSession, providers, audioCache: null, audiusCooldown: cooldown, timeProvider: clock);
        await expiredVm.PrepareHitsSessionCommand.ExecuteAsync(null);
        await Task.Delay(50);
        Assert.Empty(expiredSession.PlayedTracks);
    }

    [Fact]
    public async Task HitsStatusViewModel_PrewarmsNextTrack_AndRollsOverFromLocalCacheInUnder50ms()
    {
        using var directory = new TemporaryDirectory();
        var clock = new ManualClock(DateTimeOffset.Parse("2026-07-10T10:02:00Z"));
        var settings = new FakeSettingsService(CreateSettings(directory.Path, 50_000_000));
        using var audioClient = new HttpClient(new ByteContentHandler(CreateMp3Bytes(4096), "audio/mpeg"));
        using var audioCache = new OnlineAudioCache(settings, audioClient);

        var current = new HitsScheduleItemModel(
            1,
            "slot-1",
            "Morning",
            DateTimeOffset.Parse("2026-07-10T10:00:00Z"),
            DateTimeOffset.Parse("2026-07-10T10:03:00Z"),
            new TrackModel(
                "slot-1",
                "hits://direct/slot-1",
                "First Live",
                "Artist A",
                "Album A",
                "03:00",
                null,
                true,
                "direct",
                "https://audio.test/slot-1.mp3",
                DurationSeconds: 60));
        var next = new HitsScheduleItemModel(
            2,
            "slot-2",
            "Morning",
            DateTimeOffset.Parse("2026-07-10T10:03:00Z"),
            DateTimeOffset.Parse("2026-07-10T10:04:00Z"),
            new TrackModel(
                "slot-2",
                "hits://audius/aud-next",
                "Next Live",
                "Artist B",
                "Album B",
                "01:00",
                null,
                true,
                "audius",
                "https://api.audius.co/v1/tracks/aud-next/stream",
                DurationSeconds: 60));

        var hits = new FakeHitsService(CreateSnapshot(current, next, clock.GetUtcNow(), offset: 120));
        var session = new RecordingHitsSession();
        var providers = new NextTrackPrewarmProviders();
        var vm = new HitsStatusViewModel(hits, session, providers, audioCache, timeProvider: clock);

        var cachedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        audioCache.CacheChanged += (_, _) =>
        {
            if (audioCache.TryGetCachedTrack(HitsStatusViewModel.CreateCanonicalCacheTrack(next)) is not null)
            {
                cachedTcs.TrySetResult();
            }
        };

        await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
        await cachedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var searchesBeforeRollover = providers.SearchCalls;

        // Rollover to slot-2: must hit local disk cache immediately with zero extra network calls!
        clock.Set(DateTimeOffset.Parse("2026-07-10T10:03:01Z"));
        var sw = Stopwatch.StartNew();
        hits.Publish(CreateSnapshot(next, next: null, clock.GetUtcNow(), offset: 1));
        sw.Stop();

        Assert.Equal(2, session.PlayedTracks.Count);
        Assert.Equal("slot-2", session.PlayedTracks[1].Id);
        Assert.StartsWith("file://", session.PlayedTracks[1].PlaybackUrl, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(searchesBeforeRollover, providers.SearchCalls);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(50), $"Rollover took {sw.Elapsed.TotalMilliseconds:0.##}ms");
    }

    // -------------------------------------------------------------------------
    // Helpers & Fakes
    // -------------------------------------------------------------------------

    private static byte[] CreateMp3Bytes(int length)
    {
        var bytes = new byte[length];
        bytes[0] = (byte)'I';
        bytes[1] = (byte)'D';
        bytes[2] = (byte)'3';
        bytes[3] = 0x04;
        return bytes;
    }

    private static byte[] CreateFlacBytes(int length)
    {
        var bytes = new byte[length];
        bytes[0] = (byte)'f';
        bytes[1] = (byte)'L';
        bytes[2] = (byte)'a';
        bytes[3] = (byte)'C';
        return bytes;
    }

    private static TrackModel CreateRemoteTrack(string id, double durationSeconds) => new(
        id,
        $"online://netease/{id}",
        $"Title {id}",
        "Artist",
        "Album",
        "04:00",
        null,
        IsRemote: true,
        Provider: "netease",
        DurationSeconds: durationSeconds);

    private static SettingsSnapshot CreateSettings(string directory, long maximum) => new(
        "zh-CN",
        false,
        true,
        "wasapi_shared",
        "auto",
        true,
        220,
        [],
        [],
        [],
        [],
        [],
        [],
        new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.MinValue, new Dictionary<string, object?>()),
        OnlineCacheMaximumBytes: maximum,
        OnlineCacheDirectory: directory);

    private static HitsStateSnapshot CreateSnapshot(
        HitsScheduleItemModel current,
        HitsScheduleItemModel? next,
        DateTimeOffset nowUtc,
        double offset) => new(
        HitsStatusKind.Ready,
        "On air",
        "2026-07-10",
        nowUtc,
        next is null ? [current] : [current, next],
        current,
        next,
        offset,
        false,
        false);

    private sealed class ManualClock(DateTimeOffset? start = null) : TimeProvider
    {
        private DateTimeOffset _now = start ?? new DateTimeOffset(2026, 7, 15, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
        public void Set(DateTimeOffset value) => _now = value;
    }

    private sealed class QqSearchAndResolveHandler : HttpMessageHandler
    {
        public List<string> RequestedHosts { get; } = [];
        public List<Uri> RequestedUris { get; } = [];
        public List<string> MusicuPostBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            RequestedHosts.Add(uri.Host);
            RequestedUris.Add(uri);

            if (uri.Host == "shc6.y.qq.com" && uri.AbsolutePath == "/soso/fcgi-bin/client_search_cp")
            {
                const string jsonp = """
                    MusicJsonCallback({"code":0,"data":{"song":{"list":[{
                      "mid":"SONG456",
                      "title":"晴天",
                      "singer":[{"name":"周杰伦"}],
                      "album":{"mid":"ALB789","name":"叶惠美"},
                      "file":{"media_mid":"MEDIA123"},
                      "interval":269
                    }]}}})
                    """;
                var gbBytes = Encoding.GetEncoding("GB18030").GetBytes(jsonp);
                var content = new ByteArrayContent(gbBytes);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/javascript") { CharSet = "GB18030" };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }

            if (request.Method == HttpMethod.Post && uri.Host == "u.y.qq.com" && uri.AbsolutePath == "/cgi-bin/musicu.fcg")
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                MusicuPostBodies.Add(body);
                var payload = MusicuPostBodies.Count == 1
                    ? """{"code":0,"req_0":{"data":{"midurlinfo":[{"purl":""}]}},"req_1":{"data":{"midurlinfo":[{"purl":""}]}}}"""
                    : """{"code":0,"req_0":{"data":{"midurlinfo":[{"purl":""}]}},"req_1":{"data":{"sip":["https://dl.stream.qqmusic.qq.com/"],"midurlinfo":[{"filename":"M800MEDIA123.mp3","purl":"M800MEDIA123.mp3"}]}}}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class QqFallbackChainHandler(bool shc6Fails, bool shcFails) : HttpMessageHandler
    {
        public List<string> SearchHosts { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (!uri.AbsolutePath.Contains("musicu.fcg", StringComparison.Ordinal))
            {
                SearchHosts.Add(uri.Host);
            }
            if (uri.Host == "shc6.y.qq.com" && shc6Fails)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            if (uri.Host == "shc.y.qq.com")
            {
                if (shcFails)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"code":0,"data":{"song":{"list":[{"mid":"SHC_MID","title":"夜曲","singer":[{"name":"周杰伦"}],"album":{"mid":"A1","name":"十一月的萧邦"},"interval":226}]}}}""",
                        Encoding.UTF8,
                        "application/json")
                });
            }

            if (uri.Host == "c.y.qq.com" && uri.AbsolutePath.Contains("smartbox_new.fcg", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"code":0,"data":{"song":{"itemlist":[{"mid":"SMART_MID","name":"夜曲","singer":"周杰伦"}]}}}""",
                        Encoding.UTF8,
                        "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed record CapturedV1Request(HttpMethod Method, Uri Uri, string Body, string Cookie);

    private sealed class NeteaseV1Handler(bool returnTrialObject, bool failInterface3 = false) : HttpMessageHandler
    {
        public List<CapturedV1Request> V1Requests { get; } = [];
        public int LegacyGetCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/song/enhance/player/url/v1")
            {
                var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
                var cookie = request.Headers.TryGetValues("Cookie", out var values) ? string.Join("; ", values) : string.Empty;
                V1Requests.Add(new CapturedV1Request(request.Method, uri, body, cookie));
                if (failInterface3 && uri.Host == "interface3.music.163.com")
                {
                    return new HttpResponseMessage(HttpStatusCode.BadGateway);
                }

                var id = body.Contains("2002", StringComparison.Ordinal) ? "2002" : "1001";
                var json = returnTrialObject
                    ? """{"code":200,"data":[{"id":999,"url":"https://m8.music.126.net/trial.mp3","br":320000,"freeTrialInfo":{"start":0,"end":30}}]}"""
                    : $"{{\"code\":200,\"data\":[{{\"id\":{id},\"url\":\"https://m8.music.126.net/full-{id}.flac\",\"br\":999000,\"type\":\"flac\",\"freeTrialInfo\":null}}]}}";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }

            if (uri.AbsolutePath == "/api/song/enhance/player/url")
            {
                LegacyGetCount++;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class GdStudioTrialAndSplitHandler(
        bool serveTrial,
        bool throttleMetadata = false) : HttpMessageHandler
    {
        public bool ThrottleMetadata { get; set; } = throttleMetadata;
        public bool ThrottlePlayback { get; set; }
        public int MetadataCalls { get; private set; }
        public int PlaybackCalls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.Host != "music-api.gdstudio.xyz")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            if (uri.Query.Contains("types=url", StringComparison.OrdinalIgnoreCase))
            {
                PlaybackCalls++;
                if (ThrottlePlayback)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
                }

                var json = serveTrial
                    ? """{"url":"https://cdn.example.test/trial-30s.mp3","br":320,"size":1200}"""
                    : """{"url":"https://cdn.example.test/full-kuwo.mp3","br":320,"size":9600}""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }

            MetadataCalls++;
            if (ThrottleMetadata)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            }

            if (uri.Query.Contains("types=pic", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"url":"https://img4.kuwo.cn/star/albumcover/500/1.jpg"}""", Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """[{"id":"kw-1","name":"Song","artist":["Artist"],"album":"Album","pic":"https://img4.kuwo.cn/star/albumcover/120/1.jpg"}]""",
                    Encoding.UTF8,
                    "application/json")
            });
        }
    }

    private sealed class ByteContentHandler(byte[] content, string contentType) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content)
                {
                    Headers = { ContentType = new MediaTypeHeaderValue(contentType) }
                }
            });
    }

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

    private sealed class ToggleAccountService : IOnlineAccountService
    {
        private bool _authenticated;
        public event EventHandler<OnlineAccountSnapshot>? AccountChanged;

        public void SetAuthenticated(bool authenticated)
        {
            _authenticated = authenticated;
            AccountChanged?.Invoke(this, GetSnapshot("netease"));
        }

        public OnlineAccountSnapshot GetSnapshot(string providerKey) => new(
            providerKey,
            _authenticated && providerKey.Equals("netease", StringComparison.OrdinalIgnoreCase)
                ? OnlineProviderAuthState.Authenticated
                : OnlineProviderAuthState.Disconnected);

        public Task<OnlineLoginChallenge> CreateChallengeAsync(string providerKey, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<OnlineAccountSnapshot> PollAsync(string providerKey, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<OnlineProviderSession?> GetSessionAsync(string providerKey, CancellationToken cancellationToken) => Task.FromResult<OnlineProviderSession?>(null);
        public Task<OnlineProviderSession?> HandleAuthenticationFailureAsync(string providerKey, CancellationToken cancellationToken) => Task.FromResult<OnlineProviderSession?>(null);
        public Task InvalidateSessionAsync(string providerKey, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SignOutAsync(string providerKey, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TrackingPlaybackResolver : IOnlinePlaybackResolver
    {
        private readonly object _gate = new();
        private readonly List<string> _resolved = [];
        public IReadOnlyList<string> ResolvedTrackIds { get { lock (_gate) return _resolved.ToArray(); } }

        public Task<OnlinePlaybackResolution?> ResolveAsync(TrackModel track, CancellationToken cancellationToken = default)
        {
            lock (_gate) _resolved.Add(track.Id);
            return Task.FromResult<OnlinePlaybackResolution?>(new OnlinePlaybackResolution(
                $"https://cdn.test/{track.Id}.mp3",
                track.Provider,
                track.Id));
        }

        public void InvalidatePlaybackUrl(string playbackUrl) { }
    }

    private sealed class TrackingAudioCache(bool holdFirst = true) : IOnlineAudioCache
    {
        private readonly object _gate = new();
        private readonly HashSet<string> _cachedIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TaskCompletionSource> _waiters = new(StringComparer.Ordinal);
        private int _cacheCalls;

        public TaskCompletionSource FirstCacheStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFirstCache { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondCacheCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public OnlineAudioCacheStatus Status => new(string.Empty, 0, OnlineAudioCache.DefaultMaximumBytes, _cachedIds.Count, false);
        public event EventHandler? CacheChanged;

        public TrackModel? TryGetCachedTrack(TrackModel track)
        {
            lock (_gate)
            {
                return _cachedIds.Contains(track.Id)
                    ? track with { PlaybackUrl = $"file:///cache/{track.Id}.mp3", OnlineCandidateKey = $"cache:{track.Id}" }
                    : null;
            }
        }

        public async Task CacheAsync(TrackModel track, OnlinePlaybackResolution resolution, CancellationToken cancellationToken = default)
        {
            var call = Interlocked.Increment(ref _cacheCalls);
            if (call == 1 && holdFirst)
            {
                FirstCacheStarted.TrySetResult();
                await ReleaseFirstCache.Task.WaitAsync(cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                _cachedIds.Add(track.Id);
                if (_waiters.TryGetValue(track.Id, out var waiter))
                {
                    waiter.TrySetResult();
                }
            }

            if (call >= 2)
            {
                SecondCacheCompleted.TrySetResult();
            }

            CacheChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task WaitForCachedTrackAsync(string id, TimeSpan timeout)
        {
            Task task;
            lock (_gate)
            {
                if (_cachedIds.Contains(id)) return Task.CompletedTask;
                if (!_waiters.TryGetValue(id, out var tcs))
                {
                    tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters[id] = tcs;
                }

                task = tcs.Task;
            }

            return task.WaitAsync(timeout);
        }

        public void Invalidate(TrackModel cachedTrack) { }
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Refresh() { }
    }

    private sealed class SyncUiDispatcher : IUiDispatcher, IUiDispatcherTimer
    {
        public bool HasThreadAccess => true;
        public void Enqueue(Action action) => action();
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => this;
        public event EventHandler? Tick { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class FakePlaybackEngineFactory : IPlaybackEngineFactory
    {
        public List<FakePlaybackEngine> Created { get; } = [];
        public IPlaybackEngine Create(AudioOutputRoute route, string outputDevice)
        {
            var engine = new FakePlaybackEngine();
            Created.Add(engine);
            return engine;
        }
    }

    private sealed class FakePlaybackEngine : IPlaybackEngine
    {
        public bool IsUsingSilentOutput => false;
        public bool HasPhysicalOutput => true;
        public double PositionSeconds { get; set; }
        public double DurationSeconds { get; set; } = 60;
        public bool IsPlaying { get; set; }
        public string? Error => null;
        public (double Volume, bool Autoplay, long Sequence, string SourceKey)? LastLoad { get; private set; }
        public event EventHandler<PlaybackLoadEventArgs>? PlaybackEnded { add { } remove { } }
        public event EventHandler<PlaybackLoadEventArgs>? PlaybackStarted;
        public event EventHandler<PlaybackFailedEventArgs>? PlaybackFailed { add { } remove { } }
        public event EventHandler? StateChanged { add { } remove { } }

        public bool Load(TrackModel track, double volume, bool autoplay, out string? error) =>
            Load(track, volume, autoplay, 0, string.Empty, out error);

        public bool Load(TrackModel track, double volume, bool autoplay, long loadSequence, string sourceKey, out string? error)
        {
            error = null;
            LastLoad = (volume, autoplay, loadSequence, sourceKey);
            return true;
        }

        public void RaisePlaybackStarted(long sequence, string sourceKey) =>
            PlaybackStarted?.Invoke(this, new PlaybackLoadEventArgs(sequence, sourceKey));

        public void Play() => IsPlaying = true;
        public void Pause() => IsPlaying = false;
        public void Stop() => IsPlaying = false;
        public void Seek(double seconds) => PositionSeconds = seconds;
        public void SetVolume(double volume) { }
        public void Dispose() { }
    }

    private sealed class NeteaseAccountValidationHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var cookie = request.Headers.TryGetValues("Cookie", out var values) ? string.Join("; ", values) : string.Empty;
            var valid = cookie.Contains("valid-", StringComparison.Ordinal);
            var json = valid
                ? """{"code":200,"account":{"id":42},"profile":{"nickname":"黑胶VIP用户","avatarUrl":"https://p1.music.126.net/avatar.jpg"}}"""
                : """{"code":301,"account":null,"profile":null}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class InMemoryCredentialStore : IProviderCredentialStore
    {
        private readonly Dictionary<string, ProviderCredential> _store = new(StringComparer.OrdinalIgnoreCase);
        public List<ProviderCredential> Saved { get; } = [];

        public Task<ProviderCredential?> LoadAsync(string providerKey, CancellationToken cancellationToken) =>
            Task.FromResult(_store.GetValueOrDefault(providerKey));

        public Task SaveAsync(ProviderCredential credential, CancellationToken cancellationToken)
        {
            _store[credential.ProviderKey] = credential;
            Saved.Add(credential);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string providerKey, CancellationToken cancellationToken)
        {
            _store.Remove(providerKey);
            return Task.CompletedTask;
        }
    }

    private sealed class HitsStubHandler(string manifest, string schedule) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri!.AbsolutePath.EndsWith("latest.json", StringComparison.Ordinal)
                ? manifest
                : schedule;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class FakeHitsService(HitsStateSnapshot current) : IHitsService
    {
        public HitsStateSnapshot Current { get; private set; } = current;
        public event EventHandler? StateChanged;
        public Task RefreshAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void UpdatePosition(DateTimeOffset nowUtc) => StateChanged?.Invoke(this, EventArgs.Empty);

        public void Publish(HitsStateSnapshot next)
        {
            Current = next;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class RecordingHitsSession : IHitsPlaybackSession
    {
        private readonly object _gate = new();
        private readonly List<(int Count, TaskCompletionSource Tcs)> _waiters = [];

        public List<TrackModel> PlayedTracks { get; } = [];
        public List<double> PlayedOffsets { get; } = [];
        public bool IsActive { get; private set; }
        public TrackModel? CurrentTrack => PlayedTracks.LastOrDefault();
        public double PositionSeconds => PlayedOffsets.LastOrDefault();
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying => IsActive && CurrentTrack is not null;
        public string? Error => null;
        public event EventHandler? StateChanged;

        public long Begin() { IsActive = true; return 1; }
        public void Play(TrackModel track) => PlayLive(track, 0);

        public void PlayLive(TrackModel track, double offset)
        {
            lock (_gate)
            {
                PlayedTracks.Add(track);
                PlayedOffsets.Add(offset);
                foreach (var waiter in _waiters)
                {
                    if (PlayedTracks.Count >= waiter.Count)
                    {
                        waiter.Tcs.TrySetResult();
                    }
                }
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task WaitForPlayCountAsync(int count, TimeSpan timeout)
        {
            Task task;
            lock (_gate)
            {
                if (PlayedTracks.Count >= count) return Task.CompletedTask;
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((count, tcs));
                task = tcs.Task;
            }

            return task.WaitAsync(timeout);
        }

        public void Pause() { }
        public void Resume() { }
        public void Seek(double seconds) { }
        public void Stop() { }
        public void End() => IsActive = false;
    }

    private sealed class ChinaSuiteStubProviders : IOnlineProviderService
    {
        private readonly object _gate = new();
        private readonly List<string> _searched = [];
        public IReadOnlyList<string> SearchProviders => ["audius", "netease", "qq", "kuwo", "migu", "kugou"];
        public IReadOnlyList<string> SearchedProviders { get { lock (_gate) return _searched.ToArray(); } }
        public void InvalidatePlaybackUrl(string playbackUrl) { }

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>([]);

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderAsync(string query, string provider, CancellationToken cancellationToken = default)
        {
            lock (_gate) _searched.Add(provider);
            IReadOnlyList<OnlineProviderTrackModel> rows = provider switch
            {
                // Mismatched remix edition and >10s duration diff must be rejected
                "netease" =>
                [
                    new("netease", "ne-remix", "说好不哭 (DJ Remix)", "周杰伦", "Single", 240),
                    new("netease", "ne-long", "说好不哭", "周杰伦", "Single", 260)
                ],
                // Simplified Chinese match within <=10s tolerance (diff 6s) must win
                "qq" => [new("qq", "qq-clean", "说好不哭", "周杰伦", "Single", 234)],
                _ => []
            };
            return Task.FromResult(rows);
        }

        public Task<OnlinePlaybackResolution?> ResolveAsync(string provider, string providerTrackId, string? coverUrl = null, double durationSeconds = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult<OnlinePlaybackResolution?>(new OnlinePlaybackResolution(
                $"https://cdn.test/{provider}/{providerTrackId}.mp3",
                provider,
                providerTrackId,
                DurationSeconds: durationSeconds));

        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(TrackModel track, string? preferredProvider = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<OnlinePlaybackResolution?>(null);
    }

    private sealed class ShorterChinaProvider(double resolvedDurationSeconds) : IOnlineProviderService
    {
        public IReadOnlyList<string> SearchProviders => ["netease"];
        public void InvalidatePlaybackUrl(string playbackUrl) { }
        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>([new("netease", "ne-short", "Midnight", "Artist", "Album", resolvedDurationSeconds)]);
        public Task<OnlinePlaybackResolution?> ResolveAsync(string provider, string providerTrackId, string? coverUrl = null, double durationSeconds = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult<OnlinePlaybackResolution?>(new OnlinePlaybackResolution(
                "https://cdn.test/short.mp3", provider, providerTrackId, DurationSeconds: resolvedDurationSeconds));
        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(TrackModel track, string? preferredProvider = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<OnlinePlaybackResolution?>(null);
    }

    private sealed class NextTrackPrewarmProviders : IOnlineProviderService
    {
        public int SearchCalls { get; private set; }
        public IReadOnlyList<string> SearchProviders => ["netease"];
        public void InvalidatePlaybackUrl(string playbackUrl) { }
        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(string query, CancellationToken cancellationToken = default)
        {
            SearchCalls++;
            return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(
                [new("netease", "ne-next", "Next Live", "Artist B", "Album B", 60)]);
        }

        public Task<OnlinePlaybackResolution?> ResolveAsync(string provider, string providerTrackId, string? coverUrl = null, double durationSeconds = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult<OnlinePlaybackResolution?>(new OnlinePlaybackResolution(
                "https://cdn.test/next-live.mp3",
                provider,
                providerTrackId,
                DurationSeconds: 60,
                Quality: OnlineQualityPreference.Standard));

        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(TrackModel track, string? preferredProvider = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<OnlinePlaybackResolution?>(null);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"PrismWave.PhaseD.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch
            {
            }
        }
    }
}
