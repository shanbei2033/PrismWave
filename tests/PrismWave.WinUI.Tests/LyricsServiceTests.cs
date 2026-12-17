using System.Net;
using System.Diagnostics;
using System.Text;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class LyricsServiceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), $"PrismWaveLyricsTests-{Guid.NewGuid():N}");

    public LyricsServiceTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    [Fact]
    public async Task LoadLyricsDocumentAsync_ExplicitLocalPrefersMatchingSidecarWithoutNetwork()
    {
        var audioPath = Path.Combine(_tempDirectory, "Song.mp3");
        await File.WriteAllBytesAsync(audioPath, Array.Empty<byte>());
        await File.WriteAllTextAsync(Path.ChangeExtension(audioPath, ".lrc"), "[00:01.25]Local line");
        var settings = new FakeSettingsService(CreateSettings());
        var handler = new StubHttpMessageHandler(_ => throw new InvalidOperationException("Network should not be used."));
        var service = new LyricsService(settings, new HttpClient(handler), Path.Combine(_tempDirectory, "cache"));

        var document = await service.LoadLyricsDocumentAsync(CreateTrack(audioPath), sourceOverride: "local");

        Assert.Equal("local", document.Source);
        Assert.Equal("sidecar", document.Provider);
        Assert.Equal("Local line", Assert.Single(document.Lines).Text);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task LoadLyricsDocumentAsync_ForceOnlineLoadsLrclibAndReusesCache()
    {
        const string response = """
            {
              "id": 42,
              "trackName": "Song",
              "artistName": "Artist",
              "albumName": "Album",
              "duration": 120,
              "instrumental": false,
              "syncedLyrics": "[00:02.00]Online line",
              "plainLyrics": "Online line"
            }
            """;
        var settings = new FakeSettingsService(CreateSettings());
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(response, Encoding.UTF8, "application/json")
        });
        var cache = Path.Combine(_tempDirectory, "cache");
        var track = CreateTrack("remote://42", isRemote: true);
        var service = new LyricsService(settings, new HttpClient(handler), cache);

        var online = await service.LoadLyricsDocumentAsync(track, forceOnline: true);
        var cached = await service.LoadLyricsDocumentAsync(
            track,
            sourceOverride: "online",
            forceOnline: false);

        Assert.Equal("online", online.Source);
        Assert.Equal("lrclib", online.Provider);
        Assert.Equal("Online line", Assert.Single(online.Lines).Text);
        Assert.Equal("Online line", Assert.Single(cached.Lines).Text);
        Assert.True(handler.RequestCount >= 2);
        Assert.Single(Directory.EnumerateFiles(cache, "*.json"));
    }

    [Fact]
    public async Task SetOffsetSecondsAsync_RoundsToTenthsAndRemovesZero()
    {
        var settings = new FakeSettingsService(CreateSettings());
        var service = new LyricsService(settings, new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))), Path.Combine(_tempDirectory, "cache"));
        var track = CreateTrack("C:\\Music\\Song.flac");

        await service.SetOffsetSecondsAsync(track, 0.26);

        Assert.Equal(0.3, service.GetOffsetSeconds(track));
        Assert.Equal(0.3, settings.Current.LyricsOffsets![track.Path]);

        await service.SetOffsetSecondsAsync(track, 0);

        Assert.Equal(0, service.GetOffsetSeconds(track));
        Assert.DoesNotContain(track.Path, settings.Current.LyricsOffsets!);
        Assert.Equal(2, settings.SaveCount);
    }

    [Fact]
    public void DefaultRequestTimeout_AllowsSlowLyricsProviders()
    {
        Assert.True(LyricsService.DefaultRequestTimeout >= TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task LoadLyricsDocumentAsync_UsesFirstUsableConcurrentLineFallbackAfterWordSearch()
    {
        const string exactResponse = """
            {"id":1,"trackName":"Song","artistName":"Artist","duration":120,"instrumental":false,"syncedLyrics":"[00:01]Exact"}
            """;
        const string searchResponse = """
            [{"id":2,"trackName":"Song","artistName":"Artist","duration":120,"instrumental":false,"syncedLyrics":"[00:01]Search"}]
            """;
        var handler = new RacingHttpMessageHandler(exactResponse, searchResponse);
        var service = new LyricsService(
            new FakeSettingsService(CreateSettings()),
            new HttpClient(handler),
            Path.Combine(_tempDirectory, "race-cache"));
        var stopwatch = Stopwatch.StartNew();

        var document = await service.LoadLyricsDocumentAsync(
            CreateTrack("remote://race", isRemote: true),
            forceOnline: true);

        stopwatch.Stop();
        Assert.Equal("Search", Assert.Single(document.Lines).Text);
        Assert.True(handler.RequestCount >= 2);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Online fallback took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task LoadLyricsDocumentAsync_PrefersQrcBeforeLineSyncedFallback()
    {
        const string encrypted = "28308A27A460E589D0583A2625C428682F393E78386138F7";
        var handler = new WordFirstHttpMessageHandler(encrypted);
        var service = new LyricsService(
            new FakeSettingsService(CreateSettings()),
            new HttpClient(handler),
            Path.Combine(_tempDirectory, "word-first-cache"));

        var document = await service.LoadLyricsDocumentAsync(
            CreateTrack("remote://word-first", isRemote: true),
            forceOnline: true);

        Assert.Equal("qqmusic-qrc", document.Provider);
        Assert.True(document.HasTimedSegments);
        Assert.Equal("Hi", Assert.Single(document.Lines).Text);
        Assert.Contains(handler.Paths, path => path.Contains("musicu", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Paths, path => path.StartsWith("lrclib.net/api/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SearchOnlineLyricsAsync_MergesProvidersAndRanksQrcFirst()
    {
        const string encrypted = "28308A27A460E589D0583A2625C428682F393E78386138F7";
        var handler = new WordFirstHttpMessageHandler(encrypted);
        var service = new LyricsService(
            new FakeSettingsService(CreateSettings()),
            new HttpClient(handler),
            Path.Combine(_tempDirectory, "word-search-cache"));

        var results = await service.SearchOnlineLyricsAsync(
            CreateTrack("remote://word-search", isRemote: true),
            "Song Artist");

        Assert.True(results.Count >= 2);
        Assert.Equal(LyricsSyncKind.WordSynced, results[0].LyricsKind);
        Assert.Equal("qqmusic-qrc", results[0].Provider);
        Assert.Contains(results, result => result.Provider == "lrclib");
    }

    [Fact]
    public async Task SearchOnlineLyricsAsync_FallsBackToQqWhenLrclibIsEmpty()
    {
        const string suggestions = """
            {"code":0,"data":{"song":{"itemlist":[{"id":"2151366","mid":"000n1aKC2HX4eh","name":"Song","singer":"Artist"}]}}}
            """;
        const string qqLyrics = """
            {"retcode":0,"lyric":"[00:01.00]QQ line"}
            """;
        var handler = new ProviderFallbackHttpMessageHandler(suggestions, qqLyrics);
        var service = new LyricsService(
            new FakeSettingsService(CreateSettings()),
            new HttpClient(handler),
            Path.Combine(_tempDirectory, "qq-cache"));

        var results = await service.SearchOnlineLyricsAsync(CreateTrack(@"C:\Music\Song.flac"), "Song Artist");

        var result = Assert.Single(results);
        Assert.Equal("qqmusic", result.Provider);
        Assert.Equal("[00:01.00]QQ line", result.SyncedLyrics);
        Assert.Contains(handler.Requests, request => request.Host == "lrclib.net" && request.Path.EndsWith("/search", StringComparison.Ordinal));
        Assert.Contains(handler.Requests, request => request.Host == "c.y.qq.com" && request.Path.Contains("smartbox", StringComparison.Ordinal));
        Assert.Contains(handler.Requests, request => request.Host == "c.y.qq.com" && request.Path.Contains("fcg_query_lyric", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SearchOnlineLyricsAsync_UsesQqQrcWhenAvailable()
    {
        const string encrypted = "28308A27A460E589D0583A2625C428682F393E78386138F7";
        var handler = new QqQrcHttpMessageHandler(encrypted);
        var service = new LyricsService(
            new FakeSettingsService(CreateSettings()),
            new HttpClient(handler),
            Path.Combine(_tempDirectory, "qrc-cache"));

        var results = await service.SearchOnlineLyricsAsync(CreateTrack(@"C:\Music\Song.flac"), "Song Artist");

        var result = Assert.Single(results);
        Assert.Equal("[0,1000]Hi(0,1000)", result.SyncedLyrics);
        var document = LyricsParser.Parse(result.SyncedLyrics!, provider: result.Provider);
        Assert.True(Assert.Single(document.Lines).HasTimedSegments);
        Assert.Contains(handler.Paths, path => path.Contains("musicu", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TryLoadWordSyncedLyricsDocumentAsync_ReturnsOnlyExactQrcResult()
    {
        const string encrypted = "28308A27A460E589D0583A2625C428682F393E78386138F7";
        var service = new LyricsService(
            new FakeSettingsService(CreateSettings()),
            new HttpClient(new QqQrcHttpMessageHandler(encrypted)),
            Path.Combine(_tempDirectory, "word-upgrade-cache"));
        var method = typeof(LyricsService).GetMethod("TryLoadWordSyncedLyricsDocumentAsync");

        Assert.NotNull(method);
        var operation = Assert.IsAssignableFrom<Task<LyricsDocumentModel?>>(
            method.Invoke(service, new object[] { CreateTrack(@"C:\Music\Song.flac"), CancellationToken.None }));
        var document = await operation;

        Assert.NotNull(document);
        Assert.Equal("qqmusic-qrc", document.Provider);
        Assert.True(Assert.Single(document.Lines).HasTimedSegments);
    }

    [Fact]
    public async Task LoadSearchResultAsync_MarksSelectedLyricsAsManual()
    {
        var service = new LyricsService(
            new FakeSettingsService(CreateSettings()),
            new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))),
            Path.Combine(_tempDirectory, "manual-cache"));
        var result = new LyricsSearchResultModel(
            "manual",
            "Song",
            "Artist",
            "Album",
            120,
            "[00:01]Selected",
            null,
            "lrclib");

        var document = await service.LoadSearchResultAsync(CreateTrack(@"C:\Music\Song.flac"), result);
        var selectionProperty = typeof(LyricsDocumentModel).GetProperty("SelectionKind");

        Assert.NotNull(selectionProperty);
        Assert.Equal("Manual", selectionProperty.GetValue(document)?.ToString());
    }

    private const string Ttml = """<tt xmlns="http://www.w3.org/ns/ttml"><body><p begin="1"><span begin="1" end="2">test</span></p></body></tt>""";
    private static HttpResponseMessage AmllGet(string lyrics = Ttml) => JsonResponse(System.Text.Json.JsonSerializer.Serialize(new
    {
        status = 200, data = new { id = 8765432101234567L, format = "ttml", lyrics, authorIds = new[] { 123 }, authorUsernames = new[] { "tester" } }
    }));
    private static HttpResponseMessage AmllSearch(string items = "") => JsonResponse("{\"status\":200,\"data\":{\"items\":[" + items + "]}}");
    private const string Item = """{"id":8765432101234567,"musicNames":["Song"],"artistNames":["Artist"],"albumNames":["Album"]}""";
    private static HttpResponseMessage Miss() => new(HttpStatusCode.NotFound);
    private sealed class Handler(Func<Uri, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<Uri> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Enqueue(request.RequestUri!);
            return respond(request.RequestUri!, token);
        }
    }
    private LyricsService Service(Handler handler, FakeSettingsService? settings = null, int milliseconds = 2000) =>
        new(settings ?? new FakeSettingsService(CreateSettings()), new HttpClient(handler), _tempDirectory)
        { SourceBudget = TimeSpan.FromMilliseconds(milliseconds) };

    [Fact]
    public async Task DelayedAmllWinsOverDirectNeteaseLineAndCachesOnlyWinner()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(async (uri, ct) =>
        {
            if (uri.Host == "music.163.com") return JsonResponse("""{"lrc":{"lyric":"[00:01]early"}}""");
            if (uri.Host != "api.amll.dev") return Miss();
            await release.Task.WaitAsync(ct);
            return AmllGet();
        });
        var track = CreateTrack("cached.flac", true) with { OnlineProviderTrackId = "123456" };
        var lookup = Service(handler).LoadLyricsDocumentAsync(track);
        Assert.False(lookup.IsCompleted);
        Assert.Empty(Directory.GetFiles(_tempDirectory));
        release.SetResult();
        var doc = await lookup;
        Assert.True(doc.HasTimedSegments);
        Assert.Equal("AMLL", doc.Provider);
        Assert.Equal("online", doc.Source);
        Assert.Equal("8765432101234567", doc.EntryId);
        Assert.Equal("tester", Assert.Single(doc.AuthorUsernames!));
        Assert.Equal("123", Assert.Single(doc.AuthorIds!));
        Assert.Single(handler.Requests, u => u.Host == "music.163.com");
        Assert.Contains(handler.Requests, u => u.Query == "?ncmMusicId=123456");
        var count = handler.Requests.Count;
        var cached = await Service(handler).LoadLyricsDocumentAsync(track);
        Assert.True(cached.HasTimedSegments);
        Assert.Equal(count, handler.Requests.Count);
    }

    [Fact]
    public async Task MidPreservesLeadingZeroAndFallsBackToStructuredSearchOn404()
    {
        var handler = new Handler((uri, _) => Task.FromResult(uri.Host != "api.amll.dev" || uri.Query.StartsWith("?qqMusicId=")
            ? Miss() : uri.AbsolutePath.EndsWith("search") ? AmllSearch(Item) : AmllGet()));
        var track = CreateTrack("cached.flac") with { Provider = "qq", OnlineProviderTrackId = "0032UZe62rZk9K" };
        var doc = await Service(handler).LoadLyricsDocumentAsync(track);
        Assert.Equal("AMLL", doc.Provider);
        Assert.Equal(["?qqMusicId=0032UZe62rZk9K", "?musicName=Song&artistName=Artist&pageSize=5", "?id=8765432101234567"],
            handler.Requests.Where(u => u.Host == "api.amll.dev").Select(u => u.Query));
    }

    [Theory]
    [InlineData("01 - 1989.flac", "1989")]
    [InlineData("2024 - Night.mp3", "2024 - Night")]
    [InlineData("7 Rings", "7 Rings")]
    [InlineData("1-800-123-4567.mp3", "1-800-123-4567")]
    public async Task MissingArtistDoesNotSendPathOrLocalId(string title, string expected)
    {
        var handler = new Handler((u, _) => Task.FromResult(u.Host == "api.amll.dev" ? AmllSearch() : Miss()));
        var track = CreateTrack(@"C:\private\music.mp3") with { Id = "1234", Title = title, Artist = "" };
        var doc = await Service(handler).LoadLyricsDocumentAsync(track);
        Assert.True(doc.IsEmpty);
        Assert.False(doc.LookupIncomplete);
        var url = Assert.Single(handler.Requests, u => u.Host == "api.amll.dev");
        Assert.Equal($"?musicName={expected}&pageSize=5", Uri.UnescapeDataString(url.Query));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Artist")]
    public async Task AmbiguousOrOtherVersionsAreManualOnly(string artist)
    {
        var items = Item + "," + Item.Replace("8765432101234567", "7") + "," + Item.Replace("8765432101234567", "8").Replace("Song", "Song (Live)");
        var handler = new Handler((u, _) => Task.FromResult(u.Host == "api.amll.dev" ? AmllSearch(items) : Miss()));
        var track = CreateTrack("local") with { Artist = artist };
        var service = Service(handler);
        Assert.True((await service.LoadLyricsDocumentAsync(track)).IsEmpty);
        Assert.Equal(3, (await service.SearchOnlineLyricsAsync(track, "Song")).Count);
        Assert.DoesNotContain(handler.Requests, u => u.Host == "api.amll.dev" && u.AbsolutePath.EndsWith("get"));
    }

    [Fact]
    public async Task AutomaticLocalLineCanUpgradeButExplicitLocalAndOfflineStayLocal()
    {
        var track = CreateTrack(Path.Combine(_tempDirectory, "Song.flac"));
        await File.WriteAllBytesAsync(track.Path, []);
        await File.WriteAllTextAsync(Path.ChangeExtension(track.Path, ".lrc"), "[00:01]local");
        var handler = new Handler((u, _) => Task.FromResult(u.Host != "api.amll.dev" ? Miss() : u.AbsolutePath.EndsWith("search") ? AmllSearch(Item) : AmllGet()));
        var settings = new FakeSettingsService(CreateSettings() with { OnlineModeEnabled = false });
        var service = Service(handler, settings);
        Assert.Equal("local", (await service.LoadLyricsDocumentAsync(track)).Source);
        Assert.Empty(await service.SearchOnlineLyricsAsync(track, "Song"));
        Assert.Null(await service.TryLoadWordSyncedLyricsDocumentAsync(track));
        Assert.True((await service.LoadSearchResultAsync(track, new("7", "Song", "", "", 0, null, null, "AMLL"))).IsEmpty);
        Assert.Empty(handler.Requests);
        await settings.SaveAsync(CreateSettings());
        Assert.True((await service.LoadLyricsDocumentAsync(track)).HasTimedSegments);
        Assert.Equal("local", (await service.LoadLyricsDocumentAsync(track, "local")).Source);
    }
    [Fact]
    public async Task ManualEntryLoadsOnSelectionAndSurvivesLateAutoAndRestart()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(async (u, ct) =>
        {
            if (u.Host != "api.amll.dev") return Miss();
            if (u.Query.StartsWith("?q=")) return AmllSearch(Item + "," + Item);
            if (u.Query.StartsWith("?musicName="))
            {
                await release.Task.WaitAsync(ct);
                return AmllSearch(Item);
            }
            return AmllGet(release.Task.IsCompleted ? Ttml : Ttml.Replace("test", "selected"));
        });
        var settings = new FakeSettingsService(CreateSettings());
        var service = Service(handler, settings);
        var track = CreateTrack("local");
        var auto = service.LoadLyricsDocumentAsync(track);
        var pending = Assert.Single(await service.SearchOnlineLyricsAsync(track, "a & b"));
        Assert.Equal("待加载", pending.LyricsKindLabel);
        Assert.Contains(handler.Requests, u => u.Query == "?q=a%20%26%20b&pageSize=5");
        Assert.DoesNotContain(handler.Requests, u => u.Query.StartsWith("?id="));
        var manual = await service.LoadSearchResultAsync(track, pending);
        Assert.Equal(LyricsSelectionKind.Manual, manual.SelectionKind);
        release.SetResult();
        await auto;
        var restarted = await Service(handler, settings).LoadLyricsDocumentAsync(track);
        Assert.Equal("selected", Assert.Single(restarted.Lines).Text);
        Assert.Equal(LyricsSelectionKind.Manual, restarted.SelectionKind);
        Assert.Equal(1, settings.SaveCount);
    }

    [Fact]
    public async Task RateLimitHonorsRetryAfterAndKeepsOtherSearchResults()
    {
        var handler = new Handler((u, _) =>
        {
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new(TimeSpan.FromMinutes(1));
            return Task.FromResult(u.Host == "api.amll.dev" ? limited : u.Host == "lrclib.net"
                ? JsonResponse("""[{"id":1,"trackName":"Song","artistName":"Artist","plainLyrics":"plain"}]""") : Miss());
        });
        var service = Service(handler);
        for (var i = 0; i < 2; i++) Assert.Equal("lrclib", Assert.Single(await service.SearchOnlineLyricsAsync(CreateTrack("local"), "Song")).Provider);
        Assert.Single(handler.Requests, u => u.Host == "api.amll.dev");
    }

    [Fact]
    public async Task TimedOutAmllUsesNeteaseLineThenRetriesOnReconnect()
    {
        var connected = false;
        var handler = new Handler(async (u, ct) =>
        {
            if (u.Host == "music.163.com") return JsonResponse("""{"lrc":{"lyric":"[00:01]line"}}""");
            if (u.Host != "api.amll.dev") return Miss();
            if (!connected) await Task.Delay(Timeout.Infinite, ct);
            return AmllGet();
        });
        var service = Service(handler, milliseconds: 120);
        var track = CreateTrack("remote", true) with { OnlineProviderTrackId = "12" };
        var fallback = await service.LoadLyricsDocumentAsync(track);
        Assert.Equal("netease", fallback.Provider);
        Assert.False(fallback.HasTimedSegments);
        Assert.True(fallback.LookupIncomplete);
        connected = true;
        Assert.Equal("AMLL", (await service.LoadLyricsDocumentAsync(track)).Provider);
    }

    [Fact]
    public async Task CancellationAndBadXmlNeverPinOrReplaceLyrics()
    {
        var block = true;
        var handler = new Handler(async (u, ct) =>
        {
            if (u.Host != "api.amll.dev") return Miss();
            if (block) await Task.Delay(Timeout.Infinite, ct);
            return AmllGet("<tt");
        });
        var settings = new FakeSettingsService(CreateSettings());
        var service = Service(handler, settings);
        var track = CreateTrack("local");
        using var cts = new CancellationTokenSource();
        var load = service.LoadLyricsDocumentAsync(track, cancellationToken: cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);
        block = false;
        var failed = await service.LoadSearchResultAsync(track, new("8765432101234567", "Song", "", "", 0, null, null, "AMLL"));
        Assert.True(failed.IsEmpty);
        Assert.Equal(0, settings.SaveCount);
        Assert.Empty(Directory.GetFiles(_tempDirectory));
    }

    [Theory]
    [InlineData("Song (Live)")]
    [InlineData("Song Remix")]
    [InlineData("Song 翻唱")]
    public async Task AliasCannotHideDifferentRecording(string variant)
    {
        var item = Item.Replace("[\"Song\"]", $"[\"Song\",\"{variant}\"]");
        var handler = new Handler((u, _) => Task.FromResult(u.Host != "api.amll.dev" ? Miss()
            : u.AbsolutePath.EndsWith("search") ? AmllSearch(item) : AmllGet()));
        Assert.True((await Service(handler).LoadLyricsDocumentAsync(CreateTrack("local"))).IsEmpty);
        Assert.Single(handler.Requests, u => u.Host == "api.amll.dev");
    }

    [Fact]
    public async Task LegacyCacheStillLoadsWhileOfflineAndOnlineLineBeatsPlain()
    {
        var track = CreateTrack("legacy");
        var key = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("LEGACY"));
        var cache = Path.Combine(_tempDirectory, Convert.ToHexString(key).ToLowerInvariant() + ".json");
        await File.WriteAllTextAsync(cache, """{"lines":[{"timeSeconds":0,"timeLabel":"00:00","text":"old"}],"source":"online","provider":"lrclib","isSynced":false}""");
        var settings = new FakeSettingsService(CreateSettings() with { OnlineModeEnabled = false });
        var handler = new Handler((u, _) => Task.FromResult(u.Host == "lrclib.net" && u.AbsolutePath == "/api/get"
            ? JsonResponse("""{"id":1,"trackName":"Song","artistName":"Artist","syncedLyrics":"[00:01]new"}""") : Miss()));
        var service = Service(handler, settings);
        Assert.Equal("old", Assert.Single((await service.LoadLyricsDocumentAsync(track)).Lines).Text);
        Assert.Empty(handler.Requests);
        await settings.SaveAsync(CreateSettings());
        Assert.Equal("new", Assert.Single((await service.LoadLyricsDocumentAsync(track)).Lines).Text);
    }

    [Fact]
    public async Task QqLineSurvivesUnavailableAmllAndQrcEndpoints()
    {
        var handler = new Handler((u, _) => Task.FromResult(u.Host switch
        {
            "api.amll.dev" => JsonResponse("""{"status":503}"""),
            "c.y.qq.com" when u.AbsolutePath.Contains("smartbox") => JsonResponse(
                """{"data":{"song":{"itemlist":[{"id":1,"mid":"qqmid","name":"Song","singer":"Artist"}]}}}"""),
            "c.y.qq.com" when u.AbsolutePath.Contains("fcg_query_lyric") => JsonResponse("""{"lyric":"[00:01]fallback"}"""),
            "u.y.qq.com" or "c.y.qq.com" => new HttpResponseMessage(HttpStatusCode.BadGateway),
            _ => Miss()
        }));
        var doc = await Service(handler).LoadLyricsDocumentAsync(CreateTrack("local"));
        Assert.Equal("qqmusic", doc.Provider);
        Assert.Equal("fallback", Assert.Single(doc.Lines).Text);
        Assert.True(doc.LookupIncomplete);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Theory]
    [InlineData("provider-id")]
    [InlineData("candidate-key")]
    [InlineData("id")]
    [InlineData("descriptor")]
    public async Task NeteaseTrackLoadsYrcByIdWithoutSearch(string identity)
    {
        var track = CreateTrack("cached-audio.flac", true) with
        {
            OnlineProviderTrackId = identity == "provider-id" ? "185809" : null,
            OnlineCandidateKey = identity == "candidate-key" ? "netease:185809" : null,
            Id = identity == "id" ? "netease:185809" : "track",
            Path = identity == "descriptor" ? "online://netease/185809" : "cached-audio.flac"
        };
        var requests = new List<Uri>();
        using var client = new HttpClient(new StubHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri);
            if (uri.Host != "music.163.com") return JsonResponse("{}");
            Assert.Equal("/api/song/lyric/v1", uri.AbsolutePath);
            Assert.Contains("id=185809", uri.Query);
            return JsonResponse("""{"lrc":{"lyric":"[00:01]Line"},"yrc":{"lyric":"[1000,1200](1000,400,0)你(1400,800,0)好"}}""");
        }));
        var service = new LyricsService(new FakeSettingsService(CreateSettings()), client, Path.Combine(_tempDirectory, "id-cache"));
        var document = await service.LoadLyricsDocumentAsync(track, forceOnline: true);
        Assert.Equal("netease-yrc", document.Provider);
        var line = Assert.Single(document.Lines);
        Assert.Equal("你好", line.Text);
        Assert.Equal(1.4, line.TimedSegments[1].StartSeconds);
        Assert.Equal(2.2, line.TimedSegments[1].EndSeconds);
        Assert.Single(requests);
    }

    [Fact]
    public async Task NeteaseTrackFallsBackToItsOwnLrcWhenYrcIsAbsent()
    {
        using var client = new HttpClient(new StubHttpMessageHandler(request => JsonResponse(
            request.RequestUri!.Host == "music.163.com" ? """{"yrc":null,"lrc":{"lyric":"[00:01]原版歌词"}}""" : "{}")));
        var service = new LyricsService(new FakeSettingsService(CreateSettings()), client, Path.Combine(_tempDirectory, "lrc-cache"));
        var document = await service.LoadLyricsDocumentAsync(CreateTrack("online://netease/3451456590", true), forceOnline: true);
        Assert.Equal("netease", document.Provider);
        Assert.Equal("原版歌词", Assert.Single(document.Lines).Text);
        Assert.False(document.HasTimedSegments);
    }

    [Fact]
    public async Task ManualNeteaseSearchUsesEditedQueryAndIncludesNonExactMatches()
    {
        string? searchQuery = null;
        using var client = new HttpClient(new StubHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/cloudsearch/pc")
            {
                searchQuery = Uri.UnescapeDataString(uri.Query);
                return JsonResponse("""{"result":{"songs":[{"id":123,"name":"Song (Live)","ar":[{"name":"Other Artist"}],"al":{"name":"Live"},"dt":120000}]}}""");
            }
            return JsonResponse(uri.AbsolutePath == "/api/song/lyric/v1"
                ? """{"yrc":{"lyric":"[1000,1000](1000,1000,0)Live"}}""" : "{}");
        }));
        var service = new LyricsService(new FakeSettingsService(CreateSettings()), client, Path.Combine(_tempDirectory, "search-cache"));
        var results = await service.SearchOnlineLyricsAsync(CreateTrack("song.flac"), "Song Live Other Artist");
        Assert.Contains("s=Song Live Other Artist", searchQuery);
        Assert.Equal("Song (Live)", Assert.Single(results).TrackName);
        // A manual candidate may be useful, but must not automatically replace this track's lyrics.
        Assert.Null(await service.TryLoadWordSyncedLyricsDocumentAsync(CreateTrack("song.flac")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutomaticNeteaseSearchChecksArtistAndDuration(bool matching)
    {
        using var client = new HttpClient(new StubHttpMessageHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/cloudsearch/pc")
                return JsonResponse(matching
                    ? """{"result":{"songs":[{"id":123,"name":"Song","ar":[{"name":"Artist"}],"dt":120000}]}}"""
                    : """{"result":{"songs":[{"id":123,"name":"Song","ar":[{"name":"Artist"}],"dt":240000},{"id":456,"name":"Song","ar":[{"name":"Other Artist"}],"dt":120000}]}}""");
            return JsonResponse(uri.AbsolutePath == "/api/song/lyric/v1"
                ? """{"yrc":{"lyric":"[1000,1000](1000,1000,0)Exact"}}""" : "{}");
        }));
        var service = new LyricsService(new FakeSettingsService(CreateSettings()), client, Path.Combine(_tempDirectory, "exact-cache"));
        var result = await service.TryLoadWordSyncedLyricsDocumentAsync(CreateTrack("song.flac"));
        if (matching) Assert.Equal("netease-yrc", result?.Provider);
        else Assert.Null(result);
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static TrackModel CreateTrack(string path, bool isRemote = false)
    {
        return new TrackModel(
            path,
            path,
            "Song",
            "Artist",
            "Album",
            "02:00",
            null,
            isRemote,
            isRemote ? "NetEase" : "Local",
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
                new Dictionary<string, object?>()));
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

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(respond(request));
        }
    }

    private sealed class RacingHttpMessageHandler(string exactResponse, string searchResponse) : HttpMessageHandler
    {
        private int _requestCount;
        public int RequestCount => _requestCount;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            var isSearch = request.RequestUri?.AbsolutePath.EndsWith("/search", StringComparison.Ordinal) == true;
            await Task.Delay(isSearch ? 25 : 800, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(isSearch ? searchResponse : exactResponse, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class ProviderFallbackHttpMessageHandler(string suggestions, string qqLyrics) : HttpMessageHandler
    {
        public List<(string Host, string Path)> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add((uri.Host, uri.AbsolutePath));
            var content = uri.Host switch
            {
                "lrclib.net" => "[]",
                "c.y.qq.com" when uri.AbsolutePath.Contains("smartbox", StringComparison.Ordinal) => suggestions,
                "c.y.qq.com" when uri.AbsolutePath.Contains("fcg_query_lyric", StringComparison.Ordinal) => qqLyrics,
                _ => "{}"
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class QqQrcHttpMessageHandler(string encrypted) : HttpMessageHandler
    {
        public List<string> Paths { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Paths.Add(uri.AbsolutePath);
            if (uri.Host == "lrclib.net")
            {
                return Json("[]");
            }

            if (uri.AbsolutePath.Contains("smartbox", StringComparison.Ordinal))
            {
                return Json("{\"data\":{\"song\":{\"itemlist\":[{\"id\":\"1\",\"mid\":\"mid\",\"name\":\"Song\",\"singer\":\"Artist\"}]}}}");
            }

            if (uri.AbsolutePath.Contains("musicu", StringComparison.Ordinal))
            {
                return Json($"{{\"req\":{{\"code\":0,\"data\":{{\"qrc\":1,\"crypt\":1,\"lyric\":\"{encrypted}\"}}}}}}");
            }

            if (uri.AbsolutePath.Contains("lyric_download", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"<content><![CDATA[{encrypted}]]></content>", Encoding.UTF8, "text/xml")
                };
            }

            await Task.Delay(150, cancellationToken);
            return Json("{\"lyric\":\"[00:01]Line fallback\"}");
        }

        private static HttpResponseMessage Json(string content)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class WordFirstHttpMessageHandler(string encrypted) : HttpMessageHandler
    {
        public List<string> Paths { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Paths.Add($"{uri.Host}{uri.AbsolutePath}");
            if (uri.Host == "lrclib.net")
            {
                return Json("""
                    [{"id":2,"trackName":"Song","artistName":"Artist","duration":120,"instrumental":false,"syncedLyrics":"[00:01]Line fallback"}]
                    """);
            }

            if (uri.AbsolutePath.Contains("smartbox", StringComparison.Ordinal))
            {
                return Json("{\"data\":{\"song\":{\"itemlist\":[{\"id\":\"1\",\"mid\":\"mid\",\"name\":\"Song\",\"singer\":\"Artist\"}]}}}");
            }

            if (uri.AbsolutePath.Contains("musicu", StringComparison.Ordinal))
            {
                return Json($"{{\"req\":{{\"code\":0,\"data\":{{\"qrc\":1,\"crypt\":1,\"lyric\":\"{encrypted}\"}}}}}}");
            }

            if (uri.AbsolutePath.Contains("client_search", StringComparison.Ordinal))
            {
                return Json("{\"data\":{\"song\":{\"list\":[]}}}");
            }

            if (uri.AbsolutePath.Contains("lyric_download", StringComparison.Ordinal))
            {
                await Task.Delay(80, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"<content><![CDATA[{encrypted}]]></content>", Encoding.UTF8, "text/xml")
                };
            }

            return Json("{\"lyric\":\"[00:01]Line fallback\"}");
        }

        private static HttpResponseMessage Json(string content)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            };
        }
    }
}
