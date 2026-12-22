using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Library;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Search;
using PrismWave_WinUI.ViewModels.Settings;
using Xunit;
using Xunit.Abstractions;

namespace PrismWave_WinUI.Tests;

public sealed class NavidromeProtocolAndIntegrationTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        $"PrismWave.NavidromeTests.{Guid.NewGuid():N}");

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
    public async Task ConnectionTest_SuccessWrongPasswordUnreachableSubpathAndNonSubsonic()
    {
        Directory.CreateDirectory(_tempRoot);
        var settings = new InMemorySettingsService(CreateDefaultSettings());
        var credentials = new InMemoryCredentialStore();
        using var service = new NavidromeService(settings, credentials, cacheFilePath: Path.Combine(_tempRoot, "cache.json"));

        // 1. Real root server connection success + strict token auth (no plaintext p=)
        using (var server = new FakeNavidromeServer(username: "alice", password: "Correct#Password99"))
        {
            var ok = await service.TestConnectionAsync(server.BaseUrl, "alice", "Correct#Password99");
            Assert.True(ok.Success, ok.ErrorMessage);
            Assert.Equal("navidrome", ok.ServerType);
            Assert.Equal("0.53.3", ok.ServerVersion);
            Assert.Equal("1.16.1", ok.ApiVersion);
            Assert.Null(ok.ErrorMessage);
            Assert.False(server.PlaintextPasswordParamSeen);
            var pingReq = Assert.Single(server.Requests);
            Assert.Equal("/rest/ping.view", pingReq.Path);
            Assert.Equal("alice", pingReq.Query["u"]);
            Assert.Equal("1.16.1", pingReq.Query["v"]);
            Assert.Equal("PrismWave", pingReq.Query["c"]);
            Assert.Equal("json", pingReq.Query["f"]);
            Assert.True(pingReq.Query["s"].Length >= 12);
            Assert.Equal(32, pingReq.Query["t"].Length);

            // 2. Wrong password rejected with Subsonic error code 40
            var wrongPw = await service.TestConnectionAsync(server.BaseUrl, "alice", "WrongPassword");
            Assert.False(wrongPw.Success);
            Assert.NotNull(wrongPw.ErrorMessage);
            Assert.Contains("40", wrongPw.ErrorMessage);

            // 3. Edit existing server test connection reusing stored password when newPassword is null
            var saved = await service.SaveServerAsync(
                new NavidromeServerConfig("srv-auth", "Home NAS", server.BaseUrl, "alice"),
                "Correct#Password99");
            var reused = await service.TestConnectionAsync(saved.Id, server.BaseUrl, "alice", newPassword: null);
            Assert.True(reused.Success, reused.ErrorMessage);

            // 4. Non-Subsonic HTML response rejected clearly
            server.NonSubsonicMode = true;
            var nonSubsonic = await service.TestConnectionAsync(server.BaseUrl, "alice", "Correct#Password99");
            Assert.False(nonSubsonic.Success);
            Assert.NotNull(nonSubsonic.ErrorMessage);
            Assert.Contains("Subsonic", nonSubsonic.ErrorMessage);
        }

        // 5. Reverse-proxy subpath /music/rest/...
        using (var proxyServer = new FakeNavidromeServer(username: "bob", password: "ProxyPass!42", basePath: "/music"))
        {
            var subpathOk = await service.TestConnectionAsync(proxyServer.BaseUrl + "/", "bob", "ProxyPass!42");
            Assert.True(subpathOk.Success, subpathOk.ErrorMessage);
            Assert.Contains(proxyServer.Requests, r => r.Path == "/music/rest/ping.view");
        }

        // 6. Unreachable address (closed ephemeral loopback port)
        int closedPort;
        using (var tempListener = new TcpListener(IPAddress.Loopback, 0))
        {
            tempListener.Start();
            closedPort = ((IPEndPoint)tempListener.LocalEndpoint).Port;
        }

        var unreachable = await service.TestConnectionAsync($"http://127.0.0.1:{closedPort}", "alice", "Correct#Password99");
        Assert.False(unreachable.Success);
        Assert.False(string.IsNullOrWhiteSpace(unreachable.ErrorMessage));

        // 7. Invalid scheme rejected
        var badScheme = await service.TestConnectionAsync("ftp://nas.local:4533", "alice", "Correct#Password99");
        Assert.False(badScheme.Success);
        Assert.Contains("http", badScheme.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SyncAll_PaginatesSearch3Over500SongsAndMapsFullMetadataAndCache()
    {
        Directory.CreateDirectory(_tempRoot);
        var cachePath = Path.Combine(_tempRoot, "navidrome-library-cache.json");
        using var server = new FakeNavidromeServer(username: "syncer", password: "SyncPassword!1");

        const int totalSongs = 525; // Forces 2 search3 pages (500 + 25)
        var songs = Enumerable.Range(1, totalSongs).Select(i => new FakeNavidromeServer.SongSpec(
            Id: $"song-{i:D4}",
            Title: $"Track {i:D4}",
            Artist: $"Artist {i % 10}",
            Album: $"Album {i % 25}",
            AlbumId: $"alb-{i % 25}",
            DurationSeconds: 180 + (i % 60),
            AlbumArtist: $"AlbumArtist {i % 10}",
            Genre: "Electronic",
            CoverArtId: i % 5 == 0 ? null : $"cover-{i % 25}",
            BitRateKbps: 1411,
            SamplingRateHz: 44100,
            ChannelCount: 2,
            SizeBytes: 12_345_678,
            Suffix: "flac",
            ContentType: "audio/flac",
            Starred: i == 1 || i == 525)).ToList();
        server.SetSongs(songs);

        var settings = new InMemorySettingsService(CreateDefaultSettings());
        var credentials = new InMemoryCredentialStore();
        using var service = new NavidromeService(settings, credentials, cacheFilePath: cachePath);
        await service.SaveServerAsync(
            new NavidromeServerConfig("nas-main", "家里 NAS", server.BaseUrl, "syncer"),
            "SyncPassword!1");

        var sync = await service.SyncAllAsync();

        Assert.Null(sync.FatalError);
        Assert.Empty(sync.Warnings);
        Assert.Equal(totalSongs, sync.Tracks.Count);

        var search3Calls = server.Requests.Where(r => r.Path == "/rest/search3.view").ToList();
        Assert.Equal(2, search3Calls.Count);
        Assert.Equal("0", search3Calls[0].Query["songOffset"]);
        Assert.Equal("500", search3Calls[0].Query["songCount"]);
        Assert.Equal("500", search3Calls[1].Query["songOffset"]);

        var first = sync.Tracks.Single(t => t.Id == "navidrome:nas-main:song-0001");
        Assert.Equal("subsonic://nas-main/song/song-0001", first.Path);
        Assert.Equal("subsonic-cover://nas-main/cover-1", first.CoverPath);
        Assert.True(first.IsRemote);
        Assert.Equal("navidrome", first.Provider);
        Assert.True(first.IsFavorite);
        Assert.Equal(1411, first.BitrateKbps);
        Assert.Equal(44100, first.SampleRateHz);
        Assert.Equal(2, first.Channels);
        Assert.Equal(12_345_678, first.FileSizeBytes);
        Assert.Equal("FLAC", first.Codec);
        Assert.Equal("AlbumArtist 1", first.AlbumArtist);
        Assert.Equal("Electronic", first.Genre);
        Assert.Equal("nas-main:song-0001", first.OnlineProviderTrackId);

        var coverless = sync.Tracks.Single(t => t.Id == "navidrome:nas-main:song-0005");
        Assert.Null(coverless.CoverPath);
        Assert.False(coverless.IsFavorite);

        var status = Assert.Single(sync.Statuses);
        Assert.True(status.IsConnected);
        Assert.Equal(totalSongs, status.TrackCount);
        Assert.Equal("0.53.3", status.ServerVersion);
        Assert.NotNull(status.LastSyncedAt);
        Assert.Null(status.Error);

        // Cache exists and cold-loads all 525 tracks with zero network requests
        Assert.True(File.Exists(cachePath));
        using var coldService = new NavidromeService(settings, credentials, cacheFilePath: cachePath);
        var cachedTracks = await coldService.LoadCachedTracksAsync();
        Assert.Equal(totalSongs, cachedTracks.Count);
    }

    [Theory]
    [InlineData(FakeNavidromeServer.Search3Behavior.ReturnEmpty)]
    [InlineData(FakeNavidromeServer.Search3Behavior.ReturnSubsonicError)]
    public async Task SyncAll_FallsBackToGetAlbumList2AndGetAlbumWhenSearch3Unavailable(
        FakeNavidromeServer.Search3Behavior mode)
    {
        Directory.CreateDirectory(_tempRoot);
        var cachePath = Path.Combine(_tempRoot, $"fallback-{mode}.json");
        using var server = new FakeNavidromeServer(username: "fallbackuser", password: "FallbackPass!2")
        {
            Search3Mode = mode
        };

        for (var alb = 1; alb <= 6; alb++)
        {
            for (var trk = 1; trk <= 3; trk++)
            {
                server.AddSong(new FakeNavidromeServer.SongSpec(
                    Id: $"fb-{alb}-{trk}",
                    Title: $"Fallback Song {alb}-{trk}",
                    Artist: $"Fallback Artist {alb}",
                    Album: $"Fallback Album {alb}",
                    AlbumId: $"fb-alb-{alb}",
                    CoverArtId: $"fb-cov-{alb}"));
            }
        }

        var settings = new InMemorySettingsService(CreateDefaultSettings());
        var credentials = new InMemoryCredentialStore();
        using var service = new NavidromeService(settings, credentials, cacheFilePath: cachePath);
        await service.SaveServerAsync(
            new NavidromeServerConfig("srv-fb", "Fallback Server", server.BaseUrl, "fallbackuser"),
            "FallbackPass!2");

        var result = await service.SyncAllAsync();

        Assert.Null(result.FatalError);
        Assert.Equal(18, result.Tracks.Count);
        Assert.Contains(server.Requests, r => r.Path == "/rest/search3.view");
        Assert.Contains(server.Requests, r => r.Path == "/rest/getAlbumList2.view");
        Assert.Equal(6, server.Requests.Count(r => r.Path == "/rest/getAlbum.view"));
    }

    [Fact]
    public async Task SyncAll_OfflinePreservesCachedTracksAndReportsWarningWithoutDroppingLibrary()
    {
        Directory.CreateDirectory(_tempRoot);
        var cachePath = Path.Combine(_tempRoot, "offline-cache.json");
        var settings = new InMemorySettingsService(CreateDefaultSettings());
        var credentials = new InMemoryCredentialStore();
        using var service = new NavidromeService(settings, credentials, cacheFilePath: cachePath);

        string baseUrl;
        using (var server = new FakeNavidromeServer(username: "offlineuser", password: "OfflinePass!3"))
        {
            baseUrl = server.BaseUrl;
            server.AddSong(new FakeNavidromeServer.SongSpec("s1", "Offline Kept 1", "Artist A", "Album A", "a1", CoverArtId: "c1"));
            server.AddSong(new FakeNavidromeServer.SongSpec("s2", "Offline Kept 2", "Artist B", "Album B", "a2", CoverArtId: "c2"));

            await service.SaveServerAsync(
                new NavidromeServerConfig("srv-off", "NAS Offline Test", baseUrl, "offlineuser"),
                "OfflinePass!3");
            var onlineSync = await service.SyncAllAsync();
            Assert.Equal(2, onlineSync.Tracks.Count);
            Assert.True(Assert.Single(onlineSync.Statuses).IsConnected);
        }
        // Server is now stopped/unreachable!

        var offlineSync = await service.SyncAllAsync();
        Assert.Equal(2, offlineSync.Tracks.Count);
        Assert.NotEmpty(offlineSync.Warnings);
        var status = Assert.Single(offlineSync.Statuses);
        Assert.False(status.IsConnected);
        Assert.Equal(2, status.TrackCount);
        Assert.False(string.IsNullOrWhiteSpace(status.Error));
    }

    [Fact]
    public async Task Security_CredentialsNeverLeakIntoSettingsCachePlaylistsFilenamesOrStartupLog()
    {
        Directory.CreateDirectory(_tempRoot);
        const string secretPassword = "SuperSecret_NavPass_987654321!";
        const string serverUser = "sec_admin_user";

        var settingsPath = Path.Combine(_tempRoot, "settings.json");
        var cachePath = Path.Combine(_tempRoot, "navidrome-library-cache.json");
        var audioCacheDir = Path.Combine(_tempRoot, "audio_cache");
        Directory.CreateDirectory(audioCacheDir);

        var capturedLogs = new ConcurrentQueue<string>();
        void OnLog(object? _, string line) => capturedLogs.Enqueue(line);
        StartupLog.LineWritten += OnLog;

        try
        {
            var migration = new FlutterPreferencesMigrationService();
            var settingsService = new SettingsService(migration, settingsPath);
            await settingsService.SaveAsync(settingsService.Current with { OnlineCacheDirectory = audioCacheDir });
            var credentialStore = new InMemoryCredentialStore();

            using var server = new FakeNavidromeServer(username: serverUser, password: secretPassword);
            server.AddSong(new FakeNavidromeServer.SongSpec(
                "sec-song-1",
                "Secret Guard Song",
                "Vault Artist",
                "Vault Album",
                "alb-sec",
                CoverArtId: "cov-sec",
                StructuredLyrics: [(1000, "Safe lyric line")]));

            using var navidrome = new NavidromeService(settingsService, credentialStore, cacheFilePath: cachePath);
            var saved = await navidrome.SaveServerAsync(
                new NavidromeServerConfig("srv-sec", "Vault NAS", server.BaseUrl, serverUser, Enabled: true, SyncFavorites: true, CacheAudio: true),
                secretPassword);

            // Verify credential stored strictly under navidrome:{serverId}
            var cred = await credentialStore.LoadAsync($"navidrome:{saved.Id}", CancellationToken.None);
            Assert.NotNull(cred);
            Assert.Equal(secretPassword, cred!.Secret);

            // Exercise every protocol & integration path (success + error paths!)
            var ping = await navidrome.TestConnectionAsync(server.BaseUrl, serverUser, secretPassword);
            Assert.True(ping.Success);

            var sync = await navidrome.SyncAllAsync();
            var track = Assert.Single(sync.Tracks);

            var resolver = new OnlinePlaybackResolver(new SpyOnlineProviderService(), navidromeService: navidrome);
            var resolution = await resolver.ResolveAsync(track);
            Assert.NotNull(resolution);

            using var audioCache = new OnlineAudioCache(settingsService, navidromeService: navidrome);
            await audioCache.CacheAsync(track, resolution!);

            await navidrome.TryGetServerLyricsAsync(saved.Id, "sec-song-1", track.Artist, track.Title);
            await navidrome.SetStarredAsync(saved.Id, "sec-song-1", true);

            // Trigger an error log path too (e.g. HTTP 500 on star + cache failure)
            server.ForceHttpStatus = HttpStatusCode.InternalServerError;
            await navidrome.SetStarredAsync(saved.Id, "sec-song-1", false);
            await audioCache.CacheAsync(
                track with { Id = "navidrome:srv-sec:sec-song-2", Path = "subsonic://srv-sec/song/sec-song-2" },
                resolution!);
            server.ForceHttpStatus = null;

            // Verify ForStorage strips all transient playback fields (for playlists.json safety)
            var resolvedTrack = OnlinePlaybackTrack.ApplyResolution(track, resolution!);
            Assert.Contains("t=", resolvedTrack.PlaybackUrl!, StringComparison.Ordinal);
            Assert.Contains("s=", resolvedTrack.PlaybackUrl!, StringComparison.Ordinal);
            var forStorage = OnlinePlaybackTrack.ForStorage(resolvedTrack);
            Assert.Null(forStorage.PlaybackUrl);
            Assert.Null(forStorage.PlaybackHeaders);
            Assert.Null(forStorage.OnlineCandidateKey);
            Assert.Null(forStorage.BackupSourceName);
            var playlistJson = JsonSerializer.Serialize(forStorage);

            // Gather every real salt and MD5 token observed on the wire
            var wireSecrets = server.Requests
                .SelectMany(r => new[]
                {
                    r.Query.TryGetValue("t", out var t) ? t : string.Empty,
                    r.Query.TryGetValue("s", out var s) ? s : string.Empty
                })
                .Where(v => v.Length >= 8)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            Assert.NotEmpty(wireSecrets);

            // 1. settings.json check
            var settingsJson = await File.ReadAllTextAsync(settingsPath);
            AssertNoSecrets(settingsJson, secretPassword, wireSecrets, "settings.json");

            // 2. navidrome-library-cache.json check (must also exclude BaseUrl and username!)
            var cacheJson = await File.ReadAllTextAsync(cachePath);
            AssertNoSecrets(cacheJson, secretPassword, wireSecrets, "navidrome-library-cache.json");
            Assert.DoesNotContain(serverUser, cacheJson, StringComparison.Ordinal);
            Assert.DoesNotContain(server.BaseUrl, cacheJson, StringComparison.Ordinal);

            // 3. playlist storage JSON check
            AssertNoSecrets(playlistJson, secretPassword, wireSecrets, "playlist ForStorage JSON");

            // 4. audio cache filenames check
            var cachedFiles = Directory.GetFiles(audioCacheDir);
            Assert.NotEmpty(cachedFiles);
            foreach (var file in cachedFiles)
            {
                var name = Path.GetFileName(file);
                AssertNoSecrets(name, secretPassword, wireSecrets, $"cache filename {name}");
                Assert.DoesNotContain(serverUser, name, StringComparison.OrdinalIgnoreCase);
            }

            // 5. StartupLog check across all emitted lines
            var allLogs = string.Join(Environment.NewLine, capturedLogs);
            AssertNoSecrets(allLogs, secretPassword, wireSecrets, "StartupLog");
        }
        finally
        {
            StartupLog.LineWritten -= OnLog;
        }
    }

    [Fact]
    public async Task Playback_DirectStreamCachePolicyReplayFreshTokenAndNoThirdPartyFallback()
    {
        Directory.CreateDirectory(_tempRoot);
        var cacheDir = Path.Combine(_tempRoot, "audio-cache-policy");
        var navCachePath = Path.Combine(_tempRoot, "nav-cache-policy.json");
        Directory.CreateDirectory(cacheDir);

        using var server = new FakeNavidromeServer(username: "player", password: "PlayPass!1");
        server.AddSong(new FakeNavidromeServer.SongSpec("p1", "Direct Stream Track", "Direct Artist", "Direct Album", "da1"));

        var settings = new InMemorySettingsService(CreateDefaultSettings(cacheDir));
        var credentials = new InMemoryCredentialStore();
        using var navidrome = new NavidromeService(settings, credentials, cacheFilePath: navCachePath);
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-play", "Play NAS", server.BaseUrl, "player", Enabled: true, SyncFavorites: true, CacheAudio: false),
            "PlayPass!1");

        var sync = await navidrome.SyncAllAsync();
        var track = Assert.Single(sync.Tracks);

        var spyProvider = new SpyOnlineProviderService();
        var resolver = new OnlinePlaybackResolver(spyProvider, navidromeService: navidrome);
        using var audioCache = new OnlineAudioCache(settings, navidromeService: navidrome);

        // 1. Direct resolution hits Navidrome only; CacheAudio=false writes ZERO files
        var res1 = await resolver.ResolveAsync(track);
        Assert.NotNull(res1);
        Assert.Equal("navidrome", res1!.Provider);
        Assert.Contains("/rest/stream.view", res1.PlaybackUrl, StringComparison.Ordinal);
        Assert.Contains("format=raw", res1.PlaybackUrl, StringComparison.Ordinal);
        Assert.Equal(0, spyProvider.TotalCalls);

        await audioCache.CacheAsync(track, res1);
        Assert.Null(audioCache.TryGetCachedTrack(track));
        Assert.Empty(Directory.GetFiles(cacheDir));

        // 2. Enable CacheAudio=true -> downloads WAV from FakeNavidromeServer and hits cache
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-play", "Play NAS", server.BaseUrl, "player", Enabled: true, SyncFavorites: true, CacheAudio: true),
            newPassword: null);
        Assert.True(navidrome.ShouldCacheAudio("srv-play"));
        await audioCache.CacheAsync(track, res1);
        var cachedTrack = audioCache.TryGetCachedTrack(track);
        Assert.NotNull(cachedTrack);
        Assert.StartsWith("file:///", cachedTrack!.PlaybackUrl!, StringComparison.OrdinalIgnoreCase);
        Assert.Single(Directory.GetFiles(cacheDir));

        // 3. Turn CacheAudio back off + test replay & retry with fresh salt/token via PlaybackService
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-play", "Play NAS", server.BaseUrl, "player", Enabled: true, SyncFavorites: true, CacheAudio: false),
            newPassword: null);

        var engineFactory = new RecordingFakeEngineFactory();
        var dispatcher = new SyncTestDispatcher();
        using var playback = new PlaybackService(settings, resolver, audioCache, dispatcher, engineFactory);

        playback.Play(track);
        Assert.Equal(PlaybackStatus.Buffering, playback.Status);
        var firstUrl = playback.CurrentTrack!.PlaybackUrl!;
        Assert.Contains("/rest/stream.view", firstUrl);

        // Simulate playback failure on Navidrome -> clear Chinese error, ZERO fallback to NetEase/QQ!
        var firstLoad = engineFactory.LastEngine.LastLoad!.Value;
        engineFactory.LastEngine.RaisePlaybackFailed("network stream error", firstLoad.Sequence, firstLoad.SourceKey);
        Assert.Equal(PlaybackStatus.Failed, playback.Status);
        Assert.Contains("Navidrome", playback.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, spyProvider.TotalCalls);

        // Retry via TogglePlayPause -> MUST re-resolve fresh salt/token (not reuse stale URL!)
        playback.TogglePlayPause();
        Assert.Equal(PlaybackStatus.Buffering, playback.Status);
        var retryUrl = playback.CurrentTrack!.PlaybackUrl!;
        Assert.NotEqual(firstUrl, retryUrl);
        Assert.Equal(0, spyProvider.TotalCalls);

        // 4. Disable server -> ResolveAsync returns null, PlaybackService fails cleanly with ZERO third-party fallback
        await navidrome.SetServerEnabledAsync("srv-play", false);
        Assert.Null(await resolver.ResolveAsync(track));
        Assert.Equal(0, spyProvider.TotalCalls);

        playback.Stop();
        playback.Play(track);
        Assert.Equal(PlaybackStatus.Failed, playback.Status);
        Assert.Contains("Navidrome", playback.Error ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, spyProvider.TotalCalls);
    }

    [Fact]
    public async Task RealLibMpv_StreamsAudioFromFakeNavidromeServer_AdvancesPositionAndSeeksMuted()
    {
        Directory.CreateDirectory(_tempRoot);
        var navCachePath = Path.Combine(_tempRoot, "mpv-nav-cache.json");
        var audioCacheDir = Path.Combine(_tempRoot, "mpv-audio-cache");
        Directory.CreateDirectory(audioCacheDir);

        // 6-second real 44.1kHz PCM WAV audio served over real local HTTP with Range support
        using var server = new FakeNavidromeServer(
            username: "mpvuser",
            password: "MpvStreamPassword!8",
            defaultWavDurationSeconds: 6.0);
        server.AddSong(new FakeNavidromeServer.SongSpec(
            Id: "mpv-song-1",
            Title: "Real HTTP PCM Stream",
            Artist: "Local Navidrome",
            Album: "Loopback Session",
            AlbumId: "alb-mpv",
            DurationSeconds: 6,
            Suffix: "wav",
            ContentType: "audio/wav"));

        var settings = new InMemorySettingsService(CreateDefaultSettings(audioCacheDir) with
        {
            AudioOutputMode = AudioOutputPolicy.CompatibilityId,
            AudioOutputDevice = "auto"
        });
        var credentials = new InMemoryCredentialStore();
        using var navidrome = new NavidromeService(settings, credentials, cacheFilePath: navCachePath);
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-mpv", "MPV Test NAS", server.BaseUrl, "mpvuser", Enabled: true, CacheAudio: false),
            "MpvStreamPassword!8");

        var sync = await navidrome.SyncAllAsync();
        var track = Assert.Single(sync.Tracks);

        var spyProvider = new SpyOnlineProviderService();
        var resolver = new OnlinePlaybackResolver(spyProvider, navidromeService: navidrome);
        using var audioCache = new OnlineAudioCache(settings, navidromeService: navidrome);
        var dispatcher = new SyncTestDispatcher();
        using var playback = new PlaybackService(settings, resolver, audioCache, dispatcher, new MpvPlaybackEngineFactory());

        // CRITICAL: zero volume (completely silent/muted) before loading!
        playback.SetVolume(0);
        Assert.Equal(0, playback.Volume);

        playback.Play(track);

        // Wait for real libmpv to open HTTP stream.view and enter Playing state
        var startDeadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < startDeadline && playback.Status != PlaybackStatus.Playing)
        {
            Assert.NotEqual(PlaybackStatus.Failed, playback.Status);
            await Task.Delay(50);
            dispatcher.Sample();
        }

        Assert.Equal(PlaybackStatus.Playing, playback.Status);
        Assert.True(playback.IsPlaying);
        Assert.True(server.StreamRequests >= 1, "Expected libmpv to hit real HTTP stream.view endpoint.");

        // Advance playback and assert real decoded position > 0.5 seconds
        var progressDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < progressDeadline && playback.PositionSeconds <= 0.5)
        {
            await Task.Delay(100);
            dispatcher.Sample();
        }

        output.WriteLine($"libmpv stream progress before seek: {playback.PositionSeconds:F2}s / {playback.DurationSeconds:F2}s (streamRequests={server.StreamRequests})");
        Assert.True(playback.PositionSeconds > 0.5, $"Expected real libmpv stream position > 0.5s, got {playback.PositionSeconds:F3}s.");

        // Perform Seek to 2.5s and verify position jumps >= 2.0s and continues advancing
        playback.Seek(2.5);
        await Task.Delay(350);
        dispatcher.Sample();
        var afterSeek = playback.PositionSeconds;
        await Task.Delay(350);
        dispatcher.Sample();
        var afterSeekLater = playback.PositionSeconds;

        output.WriteLine($"libmpv after Seek(2.5): {afterSeek:F2}s -> {afterSeekLater:F2}s (rangeRequests={server.RangeRequests})");
        Assert.True(afterSeek >= 2.0, $"Expected seek position >= 2.0s, got {afterSeek:F3}s.");
        Assert.True(afterSeekLater >= afterSeek, $"Expected playback to remain stable/advancing after seek ({afterSeek:F3}s -> {afterSeekLater:F3}s).");
        Assert.Equal(0, spyProvider.TotalCalls);

        playback.Stop();
    }

    [Fact]
    public async Task LibraryIntegration_MixedTracksNavidromeOnlyFavoritesSyncCustomCoverPreserveHideAndRenameGuard()
    {
        Directory.CreateDirectory(_tempRoot);
        var navCachePath = Path.Combine(_tempRoot, "lib-nav-cache.json");
        var coverCacheRoot = Path.Combine(_tempRoot, "cover-cache");

        using var server = new FakeNavidromeServer(username: "libuser", password: "LibPass!4");
        server.AddSong(new FakeNavidromeServer.SongSpec("nav-1", "Starred On Server", "Nav Artist", "Nav Album", "na1", CoverArtId: "nc1", Starred: true));
        server.AddSong(new FakeNavidromeServer.SongSpec("nav-2", "Unstarred On Server", "Nav Artist", "Nav Album", "na1", CoverArtId: "nc1", Starred: false));
        server.AddSong(new FakeNavidromeServer.SongSpec("nav-3", "Hide Me Song", "Nav Artist", "Other Album", "na2", CoverArtId: "nc2", Starred: false));

        var settings = new InMemorySettingsService(CreateDefaultSettings());
        var credentials = new InMemoryCredentialStore();
        using var navidrome = new NavidromeService(settings, credentials, cacheFilePath: navCachePath);
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-lib", "Studio NAS", server.BaseUrl, "libuser", Enabled: true, SyncFavorites: true),
            "LibPass!4");

        var pngBytes = FakeNavidromeServer.CreateSolidPng(16, 16, 10, 180, 90);
        using var coverHttp = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(pngBytes) { Headers = { ContentType = new("image/png") } }
        }));
        var coverService = new CoverService(settings, coverHttp, coverCacheRoot);
        var scanner = new StubLocalScanner();
        var dispatcher = new SyncTestDispatcher();
        var library = new LibraryService(settings, coverService, scanner, dispatcher, navidrome);

        // 1. Navidrome-only library (_folders.Count == 0) MUST NOT early-return empty!
        await library.InitializeAsync();
        Assert.Equal(3, library.Tracks.Count);
        Assert.Equal(0, scanner.Calls);

        // Server-starred song automatically appears in Favorites & FavoritePaths, NEVER in OnlineLibraryTracks!
        var fav = Assert.Single(library.Favorites);
        Assert.Equal("navidrome:srv-lib:nav-1", fav.Id);
        Assert.Contains(fav.Path, settings.Current.FavoritePaths);
        Assert.Empty(settings.Current.OnlineLibraryTracks ?? []);

        // 2. Mixed local + Navidrome + online tracks
        var localFolder = Path.Combine(_tempRoot, "local-music");
        Directory.CreateDirectory(localFolder);
        var localTrackPath = Path.Combine(localFolder, "local.wav");
        await File.WriteAllBytesAsync(localTrackPath, FakeNavidromeServer.GeneratePcmWav(0.2));
        scanner.Tracks = [new TrackModel("local:1", localTrackPath, "Local Song", "Local Artist", "Local Album", "00:01", null)];
        await library.AddFolderAsync(localFolder);
        await library.AddOnlineTrackAsync(new TrackModel("netease:100", "online://netease/100", "Online Song", "NetEase Artist", "Online Album", "03:00", null, IsRemote: true, Provider: "netease", OnlineProviderTrackId: "100"));
        Assert.Equal(5, library.Tracks.Count);

        // 3. Bidirectional favorite sync: star & unstar
        var nav2 = library.Tracks.Single(t => t.Id == "navidrome:srv-lib:nav-2");
        await library.ToggleFavoriteAsync(nav2);
        Assert.Contains("nav-2", server.StarredSongIds);
        Assert.True(server.IsStarred("nav-2"));
        Assert.Contains(nav2.Path, settings.Current.FavoritePaths);
        Assert.DoesNotContain(settings.Current.OnlineLibraryTracks ?? [], e => e.Path == nav2.Path);

        await library.ToggleFavoriteAsync(nav2);
        Assert.Contains("nav-2", server.UnstarredSongIds);
        Assert.False(server.IsStarred("nav-2"));
        Assert.DoesNotContain(nav2.Path, settings.Current.FavoritePaths);

        // 4. Manual cover preserved across SyncNavidromeAsync!
        var nav1 = library.Tracks.Single(t => t.Id == "navidrome:srv-lib:nav-1");
        var customCoverFile = await coverService.ApplyOnlineCoverAsync(
            nav1,
            new CoverSearchResultModel("apple:99", nav1.Title, nav1.Artist, nav1.Album, "https://covers.test/t.png", "https://covers.test/f.png", "apple", 100));
        Assert.True(File.Exists(customCoverFile));

        await library.SyncNavidromeAsync();
        var nav1AfterSync = library.Tracks.Single(t => t.Id == "navidrome:srv-lib:nav-1");
        Assert.Equal(customCoverFile, nav1AfterSync.CoverPath);

        // 5. RemoveTrackAsync hides Navidrome track in HiddenTrackPaths and keeps it hidden after resync
        var nav3 = library.Tracks.Single(t => t.Id == "navidrome:srv-lib:nav-3");
        await library.RemoveTrackAsync(nav3, deleteSourceFile: true);
        Assert.Contains(nav3.Path, settings.Current.HiddenTrackPaths);
        Assert.DoesNotContain(library.Tracks, t => t.Id == nav3.Id);
        await library.SyncNavidromeAsync();
        Assert.DoesNotContain(library.Tracks, t => t.Id == nav3.Id);

        // 6. RenameAlbumAsync rejects album containing Navidrome track with clear Chinese message
        var navAlbum = library.Albums.Single(a => a.Title == "Nav Album");
        var renameEx = await Assert.ThrowsAsync<InvalidOperationException>(() => library.RenameAlbumAsync(navAlbum, "Renamed Album"));
        Assert.Contains("Navidrome", renameEx.Message);
        Assert.Contains("暂不支持修改专辑标签", renameEx.Message);

        // 7. Offline favorite toggle persists locally without rolling back
        server.ForceHttpStatus = HttpStatusCode.ServiceUnavailable;
        await library.ToggleFavoriteAsync(nav2);
        Assert.Contains(nav2.Path, settings.Current.FavoritePaths);
        Assert.Contains(library.Favorites, f => f.Id == nav2.Id);
    }

    [Fact]
    public async Task MetadataEnrichment_ServerLyricsVsOnlineWordSynced_AutoCover_SearchAndProperties()
    {
        Directory.CreateDirectory(_tempRoot);
        var navCachePath = Path.Combine(_tempRoot, "meta-nav-cache.json");
        var lyricsCacheDir = Path.Combine(_tempRoot, "lyrics-cache");
        var coverCacheDir = Path.Combine(_tempRoot, "meta-cover-cache");

        using var server = new FakeNavidromeServer(username: "metauser", password: "MetaPass!5");
        server.AddSong(new FakeNavidromeServer.SongSpec(
            Id: "m-structured",
            Title: "Midnight Echo",
            Artist: "Nova Band",
            Album: "Starlight",
            AlbumId: "ma1",
            DurationSeconds: 200,
            CoverArtId: null, // Missing cover to test automatic cover enrichment!
            BitRateKbps: 960,
            SamplingRateHz: 48000,
            ChannelCount: 2,
            SizeBytes: 24_000_000,
            Suffix: "flac",
            ContentType: "audio/flac",
            StructuredLyrics:
            [
                (1000, "Server synced line one"),
                (5000, "Server synced line two")
            ]));
        server.AddSong(new FakeNavidromeServer.SongSpec(
            Id: "m-legacy",
            Title: "Old Echo",
            Artist: "Retro Band",
            Album: "Archive",
            AlbumId: "ma2",
            DurationSeconds: 180,
            CoverArtId: "cov-legacy",
            StructuredLyrics: null,
            LegacyLyrics: "[00:02.00]Legacy server lyric line"));

        var settings = new InMemorySettingsService(CreateDefaultSettings() with
        {
            OnlineModeEnabled = false,
            ExperimentalFeaturesEnabled = false,
            AmllLyricsEnabled = false,
            LunaBeatLyricsEnabled = false,
            ZennmnLyricsEnabled = false,
            NetEaseLyricsEnabled = false,
            QqLyricsEnabled = false,
            KugouLyricsEnabled = false,
            LrcLibLyricsEnabled = true,
            GdStudioLyricsEnabled = false
        });
        var credentials = new InMemoryCredentialStore();
        using var navidrome = new NavidromeService(settings, credentials, cacheFilePath: navCachePath);
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-meta", "家里 NAS", server.BaseUrl, "metauser"),
            "MetaPass!5");

        var sync = await navidrome.SyncAllAsync();
        var structuredTrack = sync.Tracks.Single(t => t.Id == "navidrome:srv-meta:m-structured");
        var legacyTrack = sync.Tracks.Single(t => t.Id == "navidrome:srv-meta:m-legacy");

        // 1. Offline mode: LyricsService loads OpenSubsonic structuredLyrics AND falls back to getLyrics.view
        using var onlineLyricsHttp = new HttpClient(new StubHttpHandler(request =>
        {
            var host = request.RequestUri?.Host ?? string.Empty;
            if (host.Contains("lrclib.net", StringComparison.OrdinalIgnoreCase))
            {
                // Return rich 8-line karaoke/word-synced LRC so Better(...) outranks 2-line server LRC
                var richWordLrc = string.Join("\n", Enumerable.Range(1, 8).Select(i =>
                    $"[00:{i * 5:00}.00]<00:{i * 5:00}.00>Word <00:{i * 5:00}.50>synced <00:{i * 5 + 1:00}.00>line {i}"));
                var json = JsonSerializer.Serialize(new
                {
                    id = 777,
                    trackName = "Midnight Echo",
                    artistName = "Nova Band",
                    albumName = "Starlight",
                    duration = 200,
                    instrumental = false,
                    syncedLyrics = richWordLrc
                });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var lyricsService = new LyricsService(
            settings,
            onlineLyricsHttp,
            lyricsCacheDir,
            itunesCatalog: null,
            communityTtml: null,
            cooldown: null,
            navidromeService: navidrome);

        var offlineStructured = await lyricsService.LoadLyricsDocumentAsync(structuredTrack);
        Assert.Equal("local", offlineStructured.Source);
        Assert.Equal("navidrome", offlineStructured.Provider);
        Assert.True(offlineStructured.IsSynced);
        Assert.Equal(2, offlineStructured.Lines.Count);
        Assert.Equal("Server synced line one", offlineStructured.Lines[0].Text);

        var offlineLegacy = await lyricsService.LoadLyricsDocumentAsync(legacyTrack);
        Assert.Equal("local", offlineLegacy.Source);
        Assert.Equal("navidrome", offlineLegacy.Provider);
        Assert.Equal("Legacy server lyric line", Assert.Single(offlineLegacy.Lines).Text);

        // 2. Online mode enabled: Better(...) prefers online word-synced lyrics over 2-line server LRC
        await settings.SaveAsync(settings.Current with { OnlineModeEnabled = true, ExperimentalFeaturesEnabled = true });
        var onlineBetter = await lyricsService.LoadLyricsDocumentAsync(structuredTrack);
        Assert.Equal("online", onlineBetter.Source);
        Assert.Equal("lrclib", onlineBetter.Provider);
        Assert.True(onlineBetter.HasTimedSegments);

        // 3. CoverService missing-cover auto-enrichment + PlaybackViewModel background fill
        using var itunesHttp = new HttpClient(new StubHttpHandler(request =>
        {
            if (request.RequestUri?.Host == "itunes.apple.com")
            {
                const string payload = """
                {
                  "results": [
                    {
                      "trackId": 55501,
                      "trackName": "Midnight Echo",
                      "artistName": "Nova Band",
                      "collectionName": "Starlight",
                      "trackTimeMillis": 200000,
                      "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/auto/100x100bb.jpg"
                    }
                  ]
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        var coverService = new CoverService(settings, itunesHttp, coverCacheDir);
        var autoCover = await coverService.TryResolveAutomaticCoverUrlAsync(structuredTrack);
        Assert.NotNull(autoCover);
        Assert.Contains("1200x1200bb", autoCover!, StringComparison.Ordinal);

        var playbackStub = new SimplePlaybackServiceStub();
        var playbackVm = new PlaybackViewModel(
            playbackStub,
            lyricsService,
            coverService,
            libraryService: null,
            settingsService: settings,
            dispatcher: new SyncTestDispatcher(),
            navidromeService: navidrome);
        playbackStub.SetCurrent(structuredTrack);

        var autoCoverDeadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < autoCoverDeadline && string.IsNullOrWhiteSpace(playbackVm.CurrentCoverPath))
        {
            await Task.Delay(30);
        }

        Assert.Equal(autoCover, playbackVm.CurrentCoverPath);
        Assert.Equal("Navidrome · 家里 NAS", playbackVm.CurrentTrackSourceLabel);

        // 4. Search integration: OnlineSearchService + SearchViewModel preserve Navidrome remote identity
        var libraryService = new LibraryService(settings, coverService, new StubLocalScanner(), new SyncTestDispatcher(), navidrome);
        await libraryService.InitializeAsync();
        var searchService = new OnlineSearchService(libraryService, new StubOnlineProviderWithMatch(), navidrome);

        var combined = await searchService.SearchAsync("Midnight Echo");
        Assert.True(combined.Count >= 2);
        var navSearchHit = combined[0]; // Library Navidrome track ranks ahead of third-party online result
        Assert.Equal("Midnight Echo", navSearchHit.Title);
        Assert.False(navSearchHit.IsLocal);
        Assert.Equal("navidrome", navSearchHit.ProviderKey);
        Assert.Equal("家里 NAS", navSearchHit.Provider);
        Assert.Equal("subsonic://srv-meta/song/m-structured", navSearchHit.Source);

        var searchVm = new SearchViewModel(searchService, playbackStub, settings, new NullAccountService(), libraryService);
        searchVm.PlaySearchResultCommand.Execute(navSearchHit);
        Assert.NotNull(playbackStub.LastPlayedTrack);
        Assert.True(NavidromeTrackIdentity.IsNavidromeTrack(playbackStub.LastPlayedTrack));
        Assert.Equal("subsonic://srv-meta/song/m-structured", playbackStub.LastPlayedTrack!.Path);
        Assert.Equal("navidrome", playbackStub.LastPlayedTrack.Provider);

        // 5. TrackPropertiesViewModel displays full Navidrome server & audio metadata
        var props = new TrackPropertiesViewModel(structuredTrack, navidrome);
        var valueMap = props.Values.ToDictionary(v => v.Label, v => v.Value);
        Assert.Equal("Navidrome · 家里 NAS", valueMap["来源"]);
        Assert.Equal("subsonic://srv-meta/song/m-structured", valueMap["位置"]);
        Assert.Equal("FLAC", valueMap["编码"]);
        Assert.Equal("960 kbps", valueMap["比特率"]);
        Assert.Equal("48 kHz", valueMap["采样率"]);
        Assert.Equal("Stereo", valueMap["声道"]);
        Assert.NotEqual("未知", valueMap["文件大小"]);

        // 6. NavidromeSettingsViewModel + LibraryViewModel subtitle summary
        using var navSettingsVm = new NavidromeSettingsViewModel(navidrome, libraryService, settings, new SyncTestDispatcher());
        Assert.True(navSettingsVm.HasServers);
        Assert.Equal(1, navSettingsVm.EnabledServerCount);
        Assert.Equal(2, navSettingsVm.TotalTrackCount);

        var folderVm = new LibraryFolderManagerViewModel(libraryService, new NullFolderPicker(), settings, navidrome);
        var libVm = new LibraryViewModel(libraryService, playbackStub, folderVm, navidrome);
        Assert.Equal(1, libVm.ServerCount);
        Assert.True(libVm.HasServers);
        Assert.Contains("台服务器", libVm.Subtitle);
    }

    [Fact]
    public async Task NavidromePlaceholderCleaning_TitleArtistSplit_AndColdScanCoverSuppression()
    {
        Directory.CreateDirectory(_tempRoot);
        var cachePath = Path.Combine(_tempRoot, "placeholder-cache.json");

        // 1. Direct unit checks on NavidromeTrackIdentity placeholder detection and cleaning
        Assert.True(NavidromeTrackIdentity.IsPlaceholderMetadata(null));
        Assert.True(NavidromeTrackIdentity.IsPlaceholderMetadata("   "));
        Assert.True(NavidromeTrackIdentity.IsPlaceholderMetadata("[Unknown Artist]"));
        Assert.True(NavidromeTrackIdentity.IsPlaceholderMetadata("  [unknown album]  "));
        Assert.True(NavidromeTrackIdentity.IsPlaceholderMetadata("Unknown Artist"));
        Assert.True(NavidromeTrackIdentity.IsPlaceholderMetadata("Unknown Album"));
        Assert.True(NavidromeTrackIdentity.IsPlaceholderMetadata("未知艺术家"));
        Assert.True(NavidromeTrackIdentity.IsPlaceholderMetadata("未知专辑"));
        Assert.True(NavidromeTrackIdentity.IsPlaceholderMetadata("群星"));
        Assert.Equal(string.Empty, NavidromeTrackIdentity.CleanMetadata("[Unknown Artist]"));
        Assert.Equal("周杰伦", NavidromeTrackIdentity.CleanMetadata("  周杰伦  "));

        using var server = new FakeNavidromeServer(username: "cleanuser", password: "CleanPass#2026");
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "p-1", "周杰伦 - 晴天", "[Unknown Artist]", "[Unknown Album]", "alb-unk",
            DurationSeconds: 269, AlbumArtist: "[Unknown Artist]", CoverArtId: "al-cold-placeholder"));
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "p-2", "Taylor Swift — Blank Space", "Unknown Artist", "Unknown Album", "alb-unk",
            DurationSeconds: 231, CoverArtId: "al-cold-2"));
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "p-3", "米津玄師 – Lemon", "未知艺术家", "未知专辑", "alb-unk",
            DurationSeconds: 255, CoverArtId: null));
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "p-4", "十年", "[Unknown Artist]", "[Unknown Album]", "alb-unk",
            DurationSeconds: 205, CoverArtId: "mf-embedded-cover-1"));
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "p-5", "01 - Intro", "[Unknown Artist]", "[Unknown Album]", "alb-unk",
            DurationSeconds: 90, CoverArtId: null));
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "p-6", "01. - Overture", "[Unknown Artist]", "[Unknown Album]", "alb-unk",
            DurationSeconds: 100, CoverArtId: null));
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "p-7", "1-01 - Prelude", "[Unknown Artist]", "[Unknown Album]", "alb-unk",
            DurationSeconds: 110, CoverArtId: null));
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "p-8", "[Unknown Artist] - Mystery Track", "[Unknown Artist]", "[Unknown Album]", "alb-unk",
            DurationSeconds: 180, CoverArtId: null));
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "p-9", "七里香", "周杰伦", "七里香", "alb-real",
            DurationSeconds: 299, CoverArtId: "al-real-album-9"));

        var settings = new InMemorySettingsService(CreateDefaultSettings());
        var credentials = new InMemoryCredentialStore();
        using var service = new NavidromeService(settings, credentials, cacheFilePath: cachePath);
        await service.SaveServerAsync(
            new NavidromeServerConfig("srv-clean", "CleanLab", server.BaseUrl, "cleanuser"),
            "CleanPass#2026");

        var sync = await service.SyncAllAsync();
        Assert.Null(sync.FatalError);
        Assert.Equal(9, sync.Tracks.Count);

        var byId = sync.Tracks.ToDictionary(t => t.Id, StringComparer.Ordinal);

        // Flat "Artist - Title" + cold-scan "al-..." on placeholder album -> split + cover suppressed
        var qingtian = byId["navidrome:srv-clean:p-1"];
        Assert.Equal("晴天", qingtian.Title);
        Assert.Equal("周杰伦", qingtian.Artist);
        Assert.Equal(string.Empty, qingtian.Album);
        Assert.Null(qingtian.AlbumArtist);
        Assert.Null(qingtian.CoverPath);

        // Em-dash & en-dash splits
        var blankSpace = byId["navidrome:srv-clean:p-2"];
        Assert.Equal("Blank Space", blankSpace.Title);
        Assert.Equal("Taylor Swift", blankSpace.Artist);
        Assert.Equal(string.Empty, blankSpace.Album);
        Assert.Null(blankSpace.CoverPath);

        var lemon = byId["navidrome:srv-clean:p-3"];
        Assert.Equal("Lemon", lemon.Title);
        Assert.Equal("米津玄師", lemon.Artist);
        Assert.Equal(string.Empty, lemon.Album);

        // No artist in filename, but embedded "mf-..." cover IS preserved even with placeholder album
        var tenYears = byId["navidrome:srv-clean:p-4"];
        Assert.Equal("十年", tenYears.Title);
        Assert.Equal(string.Empty, tenYears.Artist);
        Assert.Equal(string.Empty, tenYears.Album);
        Assert.Equal("subsonic-cover://srv-clean/mf-embedded-cover-1", tenYears.CoverPath);

        // Numeric track prefixes and placeholder left sides must NEVER be mis-split as artist names
        Assert.Equal("01 - Intro", byId["navidrome:srv-clean:p-5"].Title);
        Assert.Equal(string.Empty, byId["navidrome:srv-clean:p-5"].Artist);
        Assert.Equal("01. - Overture", byId["navidrome:srv-clean:p-6"].Title);
        Assert.Equal(string.Empty, byId["navidrome:srv-clean:p-6"].Artist);
        Assert.Equal("1-01 - Prelude", byId["navidrome:srv-clean:p-7"].Title);
        Assert.Equal(string.Empty, byId["navidrome:srv-clean:p-7"].Artist);
        Assert.Equal("[Unknown Artist] - Mystery Track", byId["navidrome:srv-clean:p-8"].Title);
        Assert.Equal(string.Empty, byId["navidrome:srv-clean:p-8"].Artist);

        // Real album + "al-..." cover IS preserved
        var qilixiang = byId["navidrome:srv-clean:p-9"];
        Assert.Equal("七里香", qilixiang.Title);
        Assert.Equal("周杰伦", qilixiang.Artist);
        Assert.Equal("七里香", qilixiang.Album);
        Assert.Equal("subsonic-cover://srv-clean/al-real-album-9", qilixiang.CoverPath);

        // Cached deserialization preserves the same cleaned state
        var cached = await service.LoadCachedTracksAsync();
        Assert.Equal(9, cached.Count);
        var cachedQingtian = cached.Single(t => t.Id == "navidrome:srv-clean:p-1");
        Assert.Equal("晴天", cachedQingtian.Title);
        Assert.Equal("周杰伦", cachedQingtian.Artist);
        Assert.Equal(string.Empty, cachedQingtian.Album);
        Assert.Null(cachedQingtian.CoverPath);
    }

    [Fact]
    public async Task UntaggedNavidromeTrack_AutomaticMetadataEnrichment_BackfillsLibraryProtectsManualCoversAndRetriggersLyrics()
    {
        Directory.CreateDirectory(_tempRoot);
        var coverCacheDir = Path.Combine(_tempRoot, "covers");
        var lyricsCacheDir = Path.Combine(_tempRoot, "lyrics");
        var artistPhotoDir = Path.Combine(_tempRoot, "artist-photos");
        var manualCoverFile = Path.Combine(_tempRoot, "manual-cover.png");
        await File.WriteAllBytesAsync(manualCoverFile, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        using var server = new FakeNavidromeServer(username: "enrich", password: "EnrichPass#2026");
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "u-ten", "十年", "[Unknown Artist]", "[Unknown Album]", "alb-unk",
            DurationSeconds: 205, CoverArtId: null));
        server.AddSong(new FakeNavidromeServer.SongSpec(
            "u-tagged", "晴天", "周杰伦", "叶惠美", "alb-real",
            DurationSeconds: 269, CoverArtId: null));

        var taggedPath = NavidromeTrackIdentity.CreateTrackPath("srv-enrich", "u-tagged");
        var settings = new InMemorySettingsService(CreateDefaultSettings() with
        {
            OnlineModeEnabled = true,
            ExperimentalFeaturesEnabled = true,
            CustomCoverPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [taggedPath] = manualCoverFile
            }
        });
        var credentials = new InMemoryCredentialStore();
        using var navidrome = new NavidromeService(settings, credentials, cacheFilePath: Path.Combine(_tempRoot, "enrich-cache.json"));
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-enrich", "Enrich NAS", server.BaseUrl, "enrich"),
            "EnrichPass#2026");

        var itunesQueryUrls = new ConcurrentQueue<string>();
        using var itunesHttp = new HttpClient(new StubHttpHandler(request =>
        {
            var url = request.RequestUri?.AbsoluteUri ?? string.Empty;
            if (request.RequestUri?.Host == "itunes.apple.com")
            {
                itunesQueryUrls.Enqueue(url);
                const string payload = """
                {
                  "results": [
                    {
                      "trackId": 99001,
                      "trackName": "十年",
                      "artistName": "陈奕迅",
                      "collectionName": "黑·白·灰",
                      "trackTimeMillis": 205000,
                      "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/ten-years/100x100bb.jpg"
                    }
                  ]
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var itunes = new ItunesCatalogService(itunesHttp, canQuery: () => settings.Current.OnlineModeEnabled);
        var coverService = new CoverService(settings, itunesHttp, coverCacheDir, itunes);

        // 1. Even if a caller passes a raw "[Unknown Artist]" / "[Unknown Album]" TrackModel directly,
        //    CoverService + ItunesCatalogService clean placeholders and resolve Cover + Artist + Album.
        var rawPlaceholderTrack = new TrackModel(
            Id: "navidrome:srv-enrich:u-ten",
            Path: NavidromeTrackIdentity.CreateTrackPath("srv-enrich", "u-ten"),
            Title: "十年",
            Artist: "[Unknown Artist]",
            Album: "[Unknown Album]",
            Duration: "03:25",
            CoverPath: null,
            IsRemote: true,
            Provider: NavidromeTrackIdentity.ProviderKey,
            DurationSeconds: 205);

        var resolved = await coverService.TryResolveAutomaticMetadataAsync(rawPlaceholderTrack);
        Assert.NotNull(resolved);
        Assert.Contains("1200x1200bb.jpg", resolved!.CoverUrl!, StringComparison.Ordinal);
        Assert.Equal("陈奕迅", resolved.Artist);
        Assert.Equal("黑·白·灰", resolved.Album);
        Assert.All(itunesQueryUrls, u => Assert.DoesNotContain("Unknown", u, StringComparison.OrdinalIgnoreCase));

        // 2. ArtistPhotoService refuses all placeholder names without issuing network requests
        using var throwingHttp = new HttpClient(new StubHttpHandler(_ => throw new InvalidOperationException("Must not query placeholders")));
        var artistPhotoService = new ArtistPhotoService(() => true, artistPhotoDir, throwingHttp);
        foreach (var placeholder in new[] { "[Unknown Artist]", "Unknown Artist", "未知艺术家", "群星", "Various Artists", "" })
        {
            Assert.Null(artistPhotoService.Find(placeholder));
            Assert.Null(await artistPhotoService.ResolveAsync(placeholder, (_, _) => throw new InvalidOperationException(), CancellationToken.None));
            Assert.Empty(await artistPhotoService.SearchAsync(placeholder, CancellationToken.None));
        }

        // 3. LibraryService.SyncNavidromeAsync schedules gentle background enrichment & updates Albums/Artists
        var libraryService = new LibraryService(settings, coverService, new StubLocalScanner(), new SyncTestDispatcher(), navidrome);
        var libraryChangedCount = 0;
        libraryService.LibraryChanged += (_, _) => Interlocked.Increment(ref libraryChangedCount);

        await libraryService.SyncNavidromeAsync();

        var enrichDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < enrichDeadline)
        {
            var candidate = libraryService.Tracks.FirstOrDefault(t => t.Id == "navidrome:srv-enrich:u-ten");
            if (candidate is not null
                && !string.IsNullOrWhiteSpace(candidate.CoverPath)
                && candidate.Artist == "陈奕迅"
                && candidate.Album == "黑·白·灰")
            {
                break;
            }

            await Task.Delay(30);
        }

        var enrichedTen = libraryService.Tracks.Single(t => t.Id == "navidrome:srv-enrich:u-ten");
        Assert.Contains("1200x1200bb.jpg", enrichedTen.CoverPath!, StringComparison.Ordinal);
        Assert.Equal("陈奕迅", enrichedTen.Artist);
        Assert.Equal("黑·白·灰", enrichedTen.Album);
        Assert.Contains(libraryService.Artists, a => a.Name == "陈奕迅");
        Assert.Contains(libraryService.Albums, a => a.Title == "黑·白·灰");
        Assert.True(libraryChangedCount >= 2);

        // 4. ApplyEnrichedMetadata NEVER overwrites existing real metadata or user CustomCoverPaths
        libraryService.ApplyEnrichedMetadata(taggedPath, "https://example.invalid/overwrite.jpg", "Wrong Artist", "Wrong Album");
        var protectedTagged = libraryService.Tracks.Single(t => t.Path == taggedPath);
        Assert.Equal(manualCoverFile, protectedTagged.CoverPath);
        Assert.Equal("周杰伦", protectedTagged.Artist);
        Assert.Equal("叶惠美", protectedTagged.Album);

        // 5. PlaybackViewModel playing an untagged track enriches Cover/Artist/Album, backfills LibraryService,
        //    and re-triggers lyrics lookup once Artist becomes available!
        using var lyricsHttp = new HttpClient(new StubHttpHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host.Equals("lrclib.net", StringComparison.OrdinalIgnoreCase)
                && uri.AbsolutePath.Equals("/api/get", StringComparison.OrdinalIgnoreCase)
                && uri.Query.Contains("artist_name=", StringComparison.OrdinalIgnoreCase))
            {
                const string json = """
                {
                  "id": 88001,
                  "trackName": "十年",
                  "artistName": "陈奕迅",
                  "albumName": "黑·白·灰",
                  "duration": 205,
                  "syncedLyrics": "[00:01.00]如果那两个字没有颤抖\n[00:05.00]我不会发现我难受\n[00:09.00]怎么说出口\n[00:13.00]也不过是分手\n[00:17.00]如果对于明天没有要求\n[00:21.00]牵牵手就像旅游"
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var lyricsService = new LyricsService(
            settings,
            lyricsHttp,
            lyricsCacheDir,
            itunesCatalog: null,
            communityTtml: null,
            cooldown: null,
            navidromeService: navidrome);

        var playbackStub = new SimplePlaybackServiceStub();
        var playbackVm = new PlaybackViewModel(
            playbackStub,
            lyricsService,
            coverService,
            libraryService: libraryService,
            settingsService: settings,
            dispatcher: new SyncTestDispatcher(),
            navidromeService: navidrome);

        var untaggedPlayingTrack = rawPlaceholderTrack with { Artist = string.Empty, Album = string.Empty };
        playbackStub.SetCurrent(untaggedPlayingTrack);

        var playbackDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < playbackDeadline
               && (!playbackVm.HasLyrics || playbackVm.CurrentArtist != "陈奕迅" || string.IsNullOrWhiteSpace(playbackVm.CurrentCoverPath)))
        {
            await Task.Delay(30);
        }

        Assert.Equal("陈奕迅", playbackVm.CurrentArtist);
        Assert.Equal("黑·白·灰", playbackVm.CurrentAlbum);
        Assert.Contains("1200x1200bb.jpg", playbackVm.CurrentCoverPath!, StringComparison.Ordinal);
        Assert.True(playbackVm.HasLyrics);
    }

    [Fact]
    public async Task OptionalPublicDemoNavidrome_ReadOnlyHandshakeProbe()
    {
        // Non-blocking read-only handshake probe against official demo.navidrome.org using isolated config.
        // Never fails CI when public internet or demo credentials change.
        Directory.CreateDirectory(_tempRoot);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var settings = new InMemorySettingsService(CreateDefaultSettings());
        var credentials = new InMemoryCredentialStore();
        using var service = new NavidromeService(settings, credentials, http, Path.Combine(_tempRoot, "demo-probe.json"));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var probe = await service.TestConnectionAsync("https://demo.navidrome.org", "demo", "demo", cts.Token);
        output.WriteLine(
            $"Public demo.navidrome.org probe: success={probe.Success}, type={probe.ServerType ?? "<none>"}, version={probe.ServerVersion ?? "<none>"}, api={probe.ApiVersion ?? "<none>"}, error={probe.ErrorMessage ?? "<none>"}");
        Assert.NotNull(probe);
    }

    private static void AssertNoSecrets(string text, string secretPassword, IReadOnlyList<string> wireSecrets, string location)
    {
        Assert.DoesNotContain(secretPassword, text, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?i)(?:^|[?&])(?:t|s|p)=", text);
        foreach (var tokenOrSalt in wireSecrets)
        {
            Assert.False(
                text.Contains(tokenOrSalt, StringComparison.OrdinalIgnoreCase),
                $"Sensitive wire credential fragment leaked into {location}.");
        }
    }

    private static SettingsSnapshot CreateDefaultSettings(string cacheDir = "") => new(
        "zh-CN",
        false,
        true,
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
        new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.MinValue, new Dictionary<string, object?>()),
        OnlineCacheDirectory: cacheDir);

    private sealed class InMemorySettingsService(SettingsSnapshot initial) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = initial;
        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryCredentialStore : IProviderCredentialStore
    {
        private readonly ConcurrentDictionary<string, ProviderCredential> _store = new(StringComparer.OrdinalIgnoreCase);

        public Task<ProviderCredential?> LoadAsync(string providerKey, CancellationToken cancellationToken) =>
            Task.FromResult(_store.TryGetValue(providerKey, out var value) ? value : null);

        public Task SaveAsync(ProviderCredential credential, CancellationToken cancellationToken)
        {
            _store[credential.ProviderKey] = credential;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string providerKey, CancellationToken cancellationToken)
        {
            _store.TryRemove(providerKey, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class SpyOnlineProviderService : IOnlineProviderService
    {
        public IReadOnlyList<string> SearchProviders => ["netease", "qq"];
        public int TotalCalls => SearchCalls + SearchProviderCalls + ResolveCalls + SearchAndResolveCalls;
        public int SearchCalls { get; private set; }
        public int SearchProviderCalls { get; private set; }
        public int ResolveCalls { get; private set; }
        public int SearchAndResolveCalls { get; private set; }

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(string query, CancellationToken cancellationToken = default)
        {
            SearchCalls++;
            return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>([]);
        }

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderAsync(string query, string provider, CancellationToken cancellationToken = default)
        {
            SearchProviderCalls++;
            return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>([]);
        }

        public Task<OnlinePlaybackResolution?> ResolveAsync(string provider, string providerTrackId, string? coverUrl = null, double durationSeconds = 0, CancellationToken cancellationToken = default)
        {
            ResolveCalls++;
            return Task.FromResult<OnlinePlaybackResolution?>(null);
        }

        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(TrackModel track, string? preferredProvider = null, CancellationToken cancellationToken = default)
        {
            SearchAndResolveCalls++;
            return Task.FromResult<OnlinePlaybackResolution?>(null);
        }

        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(TrackModel track, string? preferredProvider, OnlinePlaybackExclusions exclusions, int attempt, CancellationToken cancellationToken = default)
        {
            SearchAndResolveCalls++;
            return Task.FromResult<OnlinePlaybackResolution?>(null);
        }

        public void InvalidatePlaybackUrl(string playbackUrl) { }
    }

    private sealed class StubOnlineProviderWithMatch : IOnlineProviderService
    {
        public IReadOnlyList<string> SearchProviders => ["netease"];

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(
            [
                new OnlineProviderTrackModel("netease", "ne-99", "Midnight Echo", "Nova Band", "Starlight", 200)
            ]);

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderAsync(string query, string provider, CancellationToken cancellationToken = default) =>
            SearchAsync(query, cancellationToken);

        public Task<OnlinePlaybackResolution?> ResolveAsync(string provider, string providerTrackId, string? coverUrl = null, double durationSeconds = 0, CancellationToken cancellationToken = default) =>
            Task.FromResult<OnlinePlaybackResolution?>(null);

        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(TrackModel track, string? preferredProvider = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<OnlinePlaybackResolution?>(null);

        public void InvalidatePlaybackUrl(string playbackUrl) { }
    }

    private sealed class StubLocalScanner : ILocalMusicScanner
    {
        public int Calls { get; private set; }
        public IReadOnlyList<TrackModel> Tracks { get; set; } = [];

        public Task<LibraryScanResult> ScanAsync(
            IReadOnlyList<string> folders,
            IReadOnlyDictionary<string, string>? customCovers = null,
            IProgress<LibraryScanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new LibraryScanResult(
                Tracks,
                folders.Select(f => new LibraryFolderStatus(f, true, null)).ToList(),
                [],
                null));
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class SyncTestDispatcher : IUiDispatcher, IUiDispatcherTimer
    {
        public bool HasThreadAccess => true;
        public void Enqueue(Action action) => action();
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => this;
        public event EventHandler? Tick;
        public void Sample() => Tick?.Invoke(this, EventArgs.Empty);
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class RecordingFakeEngineFactory : IPlaybackEngineFactory
    {
        public RecordingFakeEngine LastEngine { get; private set; } = new();

        public IPlaybackEngine Create(AudioOutputRoute route, string outputDevice)
        {
            LastEngine = new RecordingFakeEngine();
            return LastEngine;
        }
    }

    private sealed class RecordingFakeEngine : IPlaybackEngine
    {
        public double PositionSeconds { get; set; }
        public double DurationSeconds { get; set; }
        public bool IsPlaying { get; set; }
        public string? Error { get; set; }
        public (TrackModel Track, double Volume, bool Autoplay, long Sequence, string SourceKey)? LastLoad { get; private set; }
        public event EventHandler<PlaybackLoadEventArgs>? PlaybackEnded;
        public event EventHandler<PlaybackLoadEventArgs>? PlaybackStarted;
        public event EventHandler<PlaybackFailedEventArgs>? PlaybackFailed;
        public event EventHandler? StateChanged;

        public bool Load(TrackModel track, double volume, bool autoplay, out string? error) =>
            Load(track, volume, autoplay, 1, track.Id, out error);

        public bool Load(TrackModel track, double volume, bool autoplay, long loadSequence, string sourceKey, out string? error)
        {
            LastLoad = (track, volume, autoplay, loadSequence, sourceKey);
            error = null;
            return true;
        }

        public void Play() => IsPlaying = true;
        public void Pause() => IsPlaying = false;
        public void Stop() => IsPlaying = false;
        public void Seek(double seconds) => PositionSeconds = seconds;
        public void SetVolume(double volume) { }
        public void Dispose() { }

        public void RaisePlaybackFailed(string message, long sequence, string sourceKey) =>
            PlaybackFailed?.Invoke(this, new PlaybackFailedEventArgs(message, sequence, sourceKey));

        public void RaiseUnused()
        {
            PlaybackEnded?.Invoke(this, new PlaybackLoadEventArgs(0, ""));
            PlaybackStarted?.Invoke(this, new PlaybackLoadEventArgs(0, ""));
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class SimplePlaybackServiceStub : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; private set; }
        public TrackModel? LastPlayedTrack { get; private set; }
        public IReadOnlyList<TrackModel> Queue => CurrentTrack is null ? [] : [CurrentTrack];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Paused;
        public double Volume => 0;
        public double PositionSeconds => 0;
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying => false;
        public string? Error => null;
        public event EventHandler? StateChanged;

        public void SetCurrent(TrackModel track)
        {
            CurrentTrack = track;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null)
        {
            LastPlayedTrack = track;
            CurrentTrack = track;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void SetVolume(double volume) { }
        public void Seek(double seconds) { }
        public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }
    }

    private sealed class NullAccountService : IOnlineAccountService
    {
        public event EventHandler<OnlineAccountSnapshot>? AccountChanged { add { } remove { } }
        public OnlineAccountSnapshot GetSnapshot(string providerKey) => new(providerKey, OnlineProviderAuthState.Disconnected);
        public Task<OnlineProviderSession?> GetSessionAsync(string providerKey, CancellationToken cancellationToken) => Task.FromResult<OnlineProviderSession?>(null);
        public Task<OnlineProviderSession?> HandleAuthenticationFailureAsync(string providerKey, CancellationToken cancellationToken) => Task.FromResult<OnlineProviderSession?>(null);
        public Task<OnlineLoginChallenge> CreateChallengeAsync(string providerKey, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<OnlineAccountSnapshot> PollAsync(string providerKey, CancellationToken cancellationToken) => Task.FromResult(GetSnapshot(providerKey));
        public Task SignOutAsync(string providerKey, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task InvalidateSessionAsync(string providerKey, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NullFolderPicker : IMusicFolderPicker
    {
        public Task<MusicFolderPickResult> PickAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(MusicFolderPickResult.Canceled());
    }
}
