using System.Net;
using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class PhaseAInfrastructureTests
{
    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public ManualTimeProvider(DateTimeOffset? start = null)
        {
            _utcNow = start ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow += delta;
    }

    // -------------------------------------------------------------------------
    // ArtworkUrlNormalizer
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(
        "https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/100x100bb.jpg",
        "https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/1200x1200bb.jpg")]
    [InlineData(
        "https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/600x600bb-75.webp",
        "https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/1200x1200bb.jpg")]
    [InlineData(
        "http://is2-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/300x300bb.png",
        "https://is2-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/1200x1200bb.jpg")]
    public void ArtworkUrlNormalizer_UpgradesAppleThumbnailsBelow1200(string input, string expected)
    {
        Assert.Equal(expected, ArtworkUrlNormalizer.UpgradeToHd(input));
        Assert.Equal(new Uri(expected), ArtworkUrlNormalizer.UpgradeToHd(new Uri(input)));
    }

    [Theory]
    [InlineData("https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/1200x1200bb.jpg")]
    [InlineData("https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/1500x1500bb.jpg")]
    [InlineData("https://is1-ssl.mzstatic.com/image/thumb/Music126/v4/aa/bb/cc/3000x3000bb.png")]
    public void ArtworkUrlNormalizer_NeverDowngradesAppleArtworkAtOrAbove1200(string input)
    {
        Assert.Equal(input, ArtworkUrlNormalizer.UpgradeToHd(input));
    }

    [Theory]
    [InlineData(
        "https://p1.music.126.net/abc123/456.jpg?param=130y130",
        "https://p1.music.126.net/abc123/456.jpg")]
    [InlineData(
        "http://p2.music.126.net/abc123/456.jpg?param=300y300&quality=80",
        "https://p2.music.126.net/abc123/456.jpg")]
    [InlineData(
        "https://p1.music.126.net/abc123/456.jpg?param=1000y1000",
        "https://p1.music.126.net/abc123/456.jpg?param=1000y1000")]
    [InlineData(
        "https://p1.music.126.net/abc123/456.jpg?param=1200y1200&quality=90",
        "https://p1.music.126.net/abc123/456.jpg?param=1200y1200&quality=90")]
    public void ArtworkUrlNormalizer_HandlesNetEaseResizeParams(string input, string expected)
    {
        Assert.Equal(expected, ArtworkUrlNormalizer.UpgradeToHd(input));
    }

    [Theory]
    [InlineData("https://p1.music.126.net/abc.jpg?param=130y130&auth_key=xyz")]
    [InlineData("https://p1.music.126.net/abc.jpg?token=abc123&param=200y200")]
    [InlineData("https://p1.music.126.net/abc.jpg?param=200y200&sign=deadbeef")]
    [InlineData("https://p1.music.126.net/abc.jpg?param=200y200&t=12345&e=67890")]
    [InlineData("https://p1.music.126.net/abc.jpg?wsSecret=secret&param=200y200")]
    [InlineData("https://p1.music.126.net/abc.jpg?param=200y200&custom=1")]
    public void ArtworkUrlNormalizer_NeverRewritesSignedOrExtraParamNetEaseUrls(string signedUrl)
    {
        Assert.Equal(signedUrl, ArtworkUrlNormalizer.UpgradeToHd(signedUrl));
    }

    [Theory]
    [InlineData(
        "https://y.gtimg.cn/music/photo_new/T002R300x300M000001abc.jpg",
        "https://y.gtimg.cn/music/photo_new/T002R800x800M000001abc.jpg")]
    [InlineData(
        "https://y.gtimg.cn/music/photo_new/T002R300x300M000001abc.jpg?max_age=2592000",
        "https://y.gtimg.cn/music/photo_new/T002R800x800M000001abc.jpg?max_age=2592000")]
    [InlineData(
        "https://y.gtimg.cn/music/photo_new/T002R300x300M000001abc.jpg?max_age=2592000&sign=secret",
        "https://y.gtimg.cn/music/photo_new/T002R300x300M000001abc.jpg?max_age=2592000&sign=secret")]
    [InlineData(
        "http://y.qq.com/music/photo_new/T001R150x150M000002xyz.jpg",
        "https://y.qq.com/music/photo_new/T001R800x800M000002xyz.jpg")]
    [InlineData(
        "https://y.gtimg.cn/music/photo_new/T002R800x800M000001abc.jpg",
        "https://y.gtimg.cn/music/photo_new/T002R800x800M000001abc.jpg")]
    [InlineData(
        "https://api.deezer.com/album/123456/image",
        "https://api.deezer.com/album/123456/image?size=xl")]
    [InlineData(
        "https://api.deezer.com/album/123456/image?size=medium",
        "https://api.deezer.com/album/123456/image?size=medium")]
    [InlineData(
        "https://e-cdns-images.dzcdn.net/images/cover/abc/250x250-000000-80-0-0.jpg",
        "https://e-cdns-images.dzcdn.net/images/cover/abc/1000x1000-000000-80-0-0.jpg")]
    [InlineData(
        "https://imge.kugou.com/stdmusic/240/20230101/abc.jpg",
        "https://imge.kugou.com/stdmusic/480/20230101/abc.jpg")]
    [InlineData(
        "https://imge.kugou.com/stdmusic/{size}/20230101/abc.jpg",
        "https://imge.kugou.com/stdmusic/480/20230101/abc.jpg")]
    [InlineData(
        "https://imge.kugou.com/stdmusic/%7Bsize%7D/20230101/abc.jpg",
        "https://imge.kugou.com/stdmusic/480/20230101/abc.jpg")]
    [InlineData(
        "https://img4.kuwo.cn/star/albumcover/120/12/34/56.jpg",
        "https://img4.kuwo.cn/star/albumcover/500/12/34/56.jpg")]
    [InlineData(
        "http://127.0.0.1:8080/local-test-cover.jpg",
        "http://127.0.0.1:8080/local-test-cover.jpg")]
    public void ArtworkUrlNormalizer_UpgradesOtherCdnsAndPreservesLocalUrls(string input, string expected)
    {
        Assert.Equal(expected, ArtworkUrlNormalizer.UpgradeToHd(input));
    }

    // -------------------------------------------------------------------------
    // ChineseScriptNormalizer
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("周杰倫", "周杰伦")]
    [InlineData("說好不哭", "说好不哭")]
    [InlineData("鄧紫棋 - 光年之外", "邓紫棋 - 光年之外")]
    [InlineData("陳奕迅 愛情轉移", "陈奕迅 爱情转移")]
    [InlineData("蘇打綠 現場版", "苏打绿 现场版")]
    [InlineData("鄭潤澤", "郑润泽")]
    [InlineData("蕭敬騰 演唱會", "萧敬腾 演唱会")]
    public void ChineseScriptNormalizer_ConvertsTraditionalToSimplified(string input, string expected)
    {
        Assert.Equal(expected, ChineseScriptNormalizer.ToSimplified(input));
    }

    [Fact]
    public void ChineseScriptNormalizer_ProtectsJapaneseKanaAndAppliesNfkc()
    {
        const string japanese = "アイドル・紅蓮華 カラオケ ライブ あいうえお アイウエオ";
        var simplified = ChineseScriptNormalizer.ToSimplified(japanese);

        Assert.Contains("アイドル", simplified);
        Assert.Contains("カラオケ", simplified);
        Assert.Contains("ライブ", simplified);
        Assert.Contains("あいうえお", simplified);
        Assert.Contains("アイウエオ", simplified);
        Assert.Equal("周杰伦 123 (Live)", ChineseScriptNormalizer.NormalizeNfkcSimplified("周杰倫　１２３　（Ｌｉｖｅ）"));
        Assert.True(ChineseScriptNormalizer.MappingCount >= 400);
    }

    [Theory]
    [InlineData("晴天", true)]
    [InlineData("アイドル", true)]
    [InlineData("사랑해", true)]
    [InlineData("Bohemian Rhapsody", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ChineseScriptNormalizer_DetectsCjk(string? input, bool expected)
    {
        Assert.Equal(expected, ChineseScriptNormalizer.ContainsCjk(input));
    }

    // -------------------------------------------------------------------------
    // HostCooldownGuard
    // -------------------------------------------------------------------------

    [Fact]
    public void HostCooldownGuard_TripsOnTransport429And5xx_NeverTripsOn404OrCancel()
    {
        var clock = new ManualTimeProvider();
        var guard = new HostCooldownGuard(TimeSpan.FromSeconds(180), clock);

        Assert.False(guard.IsDegraded("api.amll.dev"));

        // HTTP 404 MUST NEVER trip cooldown.
        guard.RecordHttpStatus("api.amll.dev", HttpStatusCode.NotFound);
        Assert.False(guard.IsDegraded("api.amll.dev"));
        Assert.True(guard.TryAcquireRequest("api.amll.dev", out var probeBefore));
        Assert.False(probeBefore);

        // Transport failure trips 180s cooldown.
        guard.RecordTransportFailure("api.amll.dev");
        Assert.True(guard.IsDegraded("API.AMLL.DEV"));
        Assert.False(guard.TryAcquireRequest("api.amll.dev", out _));

        // 2xx clears cooldown.
        guard.RecordHttpStatus("api.amll.dev", HttpStatusCode.OK);
        Assert.False(guard.IsDegraded("api.amll.dev"));

        // 429 with Retry-After honors retryAfter duration.
        guard.RecordHttpStatus("itunes.apple.com", HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(60));
        Assert.True(guard.IsDegraded("itunes.apple.com"));
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True(guard.IsDegraded("itunes.apple.com"));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(guard.IsDegraded("itunes.apple.com"));

        // 503 trips default cooldown.
        guard.RecordHttpStatus("fastly.jsdelivr.net", HttpStatusCode.ServiceUnavailable);
        Assert.True(guard.IsDegraded("fastly.jsdelivr.net"));
    }

    [Fact]
    public void HostCooldownGuard_EnforcesSingleFlightExpiryProbeAndReleaseOnCancel()
    {
        var clock = new ManualTimeProvider();
        var guard = new HostCooldownGuard(TimeSpan.FromSeconds(180), clock);

        guard.RecordTransportFailure("2755337087.github.io");
        clock.Advance(TimeSpan.FromSeconds(180));

        // First caller after expiry acquires the single-flight probe.
        Assert.True(guard.TryAcquireRequest("2755337087.github.io", out var firstIsProbe));
        Assert.True(firstIsProbe);

        // While probe is in flight, concurrent callers are blocked and host reports degraded.
        Assert.True(guard.IsDegraded("2755337087.github.io"));
        Assert.False(guard.TryAcquireRequest("2755337087.github.io", out var secondIsProbe));
        Assert.False(secondIsProbe);

        // Simulating caller cancellation: ReleaseProbe frees the probe without tripping cooldown.
        guard.ReleaseProbe("2755337087.github.io");
        Assert.False(guard.IsDegraded("2755337087.github.io"));

        // Next caller can now acquire the recovery probe.
        Assert.True(guard.TryAcquireRequest("2755337087.github.io", out var retryIsProbe));
        Assert.True(retryIsProbe);

        // Probe succeeds -> host returns to normal healthy state.
        guard.RecordSuccess("2755337087.github.io");
        Assert.True(guard.TryAcquireRequest("2755337087.github.io", out var healthyIsProbe));
        Assert.False(healthyIsProbe);
    }

    [Fact]
    public void HostCooldownGuard_Http404OnExpiredProbeRestoresHealthyConcurrentAccess()
    {
        var clock = new ManualTimeProvider();
        var guard = new HostCooldownGuard(TimeSpan.FromSeconds(180), clock);

        guard.RecordTransportFailure("fastly.jsdelivr.net");
        clock.Advance(TimeSpan.FromSeconds(180));

        // First caller after expiry runs recovery probe and receives HTTP 404 (host reachable, song missing).
        Assert.True(guard.TryAcquireRequest("fastly.jsdelivr.net", out var isProbe));
        Assert.True(isProbe);
        guard.RecordHttpStatus("fastly.jsdelivr.net", HttpStatusCode.NotFound);

        // Host is restored to healthy state: concurrent parallel requests are no longer throttled to single-flight probes.
        Assert.False(guard.IsDegraded("fastly.jsdelivr.net"));
        Assert.True(guard.TryAcquireRequest("fastly.jsdelivr.net", out var firstParallelProbe));
        Assert.False(firstParallelProbe);
        Assert.True(guard.TryAcquireRequest("fastly.jsdelivr.net", out var secondParallelProbe));
        Assert.False(secondParallelProbe);
    }

    // -------------------------------------------------------------------------
    // LyricsTextMatcher
    // -------------------------------------------------------------------------

    [Fact]
    public void LyricsTextMatcher_Has37TimingShiftEditionTagsWithWordBoundaries()
    {
        Assert.Equal(37, LyricsTextMatcher.TimingShiftEditionTags.Count);

        // ASCII word boundary guards: "demo" must NOT match "Demon Slayer", "dj" must NOT match "adjacent".
        Assert.False(LyricsTextMatcher.ContainsEditionKeyword("Demon Slayer", "demo"));
        Assert.False(LyricsTextMatcher.ContainsEditionKeyword("Adjacent Hearts", "dj"));
        Assert.False(LyricsTextMatcher.ContainsEditionKeyword("Deliverance", "live"));

        // Genuine edition keywords DO match.
        Assert.True(LyricsTextMatcher.ContainsEditionKeyword("Song (Demo)", "demo"));
        Assert.True(LyricsTextMatcher.ContainsEditionKeyword("Song (DJ)", "dj"));
        Assert.True(LyricsTextMatcher.ContainsEditionKeyword("Song - DJ Mix", "dj"));
        Assert.True(LyricsTextMatcher.ContainsEditionKeyword("Song (Remastered 2020)", "remaster"));
        Assert.True(LyricsTextMatcher.ContainsEditionKeyword("Gurenge (TV Version)", "tv ver"));
        Assert.True(LyricsTextMatcher.ContainsEditionKeyword("晴天 (現場版)", "现场"));

        Assert.False(LyricsTextMatcher.HasMismatchedEditionTag("Demon Slayer", "OST", "Demon Slayer"));
        Assert.False(LyricsTextMatcher.HasMismatchedEditionTag("Adjacent", "Album", "Adjacent"));
        Assert.True(LyricsTextMatcher.HasMismatchedEditionTag("晴天", "葉惠美", "晴天 (Live)"));
        Assert.True(LyricsTextMatcher.HasMismatchedEditionTag("晴天", "葉惠美", "晴天 (DJ版)"));
        Assert.False(LyricsTextMatcher.HasMismatchedEditionTag("晴天 (現場)", "演唱會", "晴天 (现场)"));
        Assert.True(LyricsTextMatcher.ExtractVersionTags("晴天 (Live)").SetEquals(LyricsTextMatcher.ExtractVersionTags("晴天 (现场)")));
    }

    [Fact]
    public void LyricsTextMatcher_MatchesTitlesArtistsAndNoiseAcrossScripts()
    {
        Assert.Equal("晴天", LyricsTextMatcher.CoreTitle("晴天 (Live) [2020] feat. 某人"));
        Assert.Equal("说好不哭", LyricsTextMatcher.NormalizeKey("說好不哭 (Live)"));
        Assert.Equal(1.0, LyricsTextMatcher.TextSimilarity("說好不哭", "说好不哭"), 5);

        Assert.True(LyricsTextMatcher.AreArtistsCompatible("周杰伦", "周杰倫"));
        Assert.True(LyricsTextMatcher.AreArtistsCompatible("Jay Chou", "周杰伦 (Jay Chou)"));
        Assert.True(LyricsTextMatcher.AreArtistsCompatible("邓紫棋", "G.E.M. 鄧紫棋"));
        Assert.False(LyricsTextMatcher.AreArtistsCompatible("周杰伦", "陈奕迅"));
        Assert.False(LyricsTextMatcher.AreArtistsCompatible("A", "Taylor Swift"));
        Assert.False(LyricsTextMatcher.AreArtistsCompatible("Taylor Swift", "T"));
        Assert.True(LyricsTextMatcher.AreArtistsCompatible("A", "A"));

        Assert.True(LyricsTextMatcher.IsCoverOrTributeNoise("晴天 (翻唱版)"));
        Assert.True(LyricsTextMatcher.IsCoverOrTributeNoise("Hello", "Piano Tribute Album"));
        Assert.False(LyricsTextMatcher.IsCoverOrTributeNoise("Demon Slayer", "Mugen Train"));
    }

    [Fact]
    public void LyricsTextMatcher_IsRichWordHit_EnforcesCoverageAndWordMinimums()
    {
        static LyricLineModel TimedLine(double t, int words)
        {
            var segments = Enumerable.Range(0, words)
                .Select(i => new LyricSegmentModel(t + i * 0.2, t + (i + 1) * 0.2, $"w{i}"))
                .ToArray();
            return new LyricLineModel(t, "00:00", string.Concat(segments.Select(s => s.Text)), segments);
        }

        // Rich hit: 6 lines, all word-synced, 24 words total -> true.
        var richDoc = new LyricsDocumentModel(
            Enumerable.Range(0, 6).Select(i => TimedLine(i * 3, 4)).ToArray(),
            "online",
            "AMLL",
            true);
        Assert.True(LyricsTextMatcher.IsRichWordHit(richDoc));

        // Too few lines (5 < 6) -> false.
        var shortDoc = new LyricsDocumentModel(
            Enumerable.Range(0, 5).Select(i => TimedLine(i * 3, 6)).ToArray(),
            "online",
            "AMLL",
            true);
        Assert.False(LyricsTextMatcher.IsRichWordHit(shortDoc));

        // Too few words (18 < 20) -> false.
        var fewWordsDoc = new LyricsDocumentModel(
            Enumerable.Range(0, 6).Select(i => TimedLine(i * 3, 3)).ToArray(),
            "online",
            "AMLL",
            true);
        Assert.False(LyricsTextMatcher.IsRichWordHit(fewWordsDoc));

        // Coverage below 0.55 (3 of 6 timed = 0.50, even with 30 words) -> false.
        var lowCoverageLines = new List<LyricLineModel>();
        for (var i = 0; i < 3; i++)
        {
            lowCoverageLines.Add(TimedLine(i * 3, 10));
        }

        for (var i = 3; i < 6; i++)
        {
            lowCoverageLines.Add(new LyricLineModel(i * 3, "00:10", "plain line"));
        }

        var lowCoverageDoc = new LyricsDocumentModel(lowCoverageLines, "online", "AMLL", true);
        Assert.False(LyricsTextMatcher.IsRichWordHit(lowCoverageDoc));
        Assert.False(LyricsTextMatcher.IsRichWordHit(null));
    }

    // -------------------------------------------------------------------------
    // Models (LyricsModels & SettingsModels)
    // -------------------------------------------------------------------------

    [Fact]
    public void LyricsModels_AndSettingsSnapshot_PreserveDefaultsAndExposeNewProperties()
    {
        var lineWithoutTrans = new LyricLineModel(1.0, "00:01", "Hello");
        Assert.Null(lineWithoutTrans.Translation);
        Assert.False(lineWithoutTrans.HasTranslation);

        var lineWithTrans = new LyricLineModel(2.0, "00:02", "Hello", null, "你好");
        Assert.Equal("你好", lineWithTrans.Translation);
        Assert.True(lineWithTrans.HasTranslation);

        var display = new LyricLineDisplayModel(lineWithTrans);
        Assert.Equal("你好", display.Translation);
        Assert.True(display.HasTranslation);

        var searchResult = new LyricsSearchResultModel("1", "Title", "Artist", "Album", 200, "[00:01.00]Hello", "Hello", "NetEase")
        {
            TranslationLyrics = "[00:01.00]你好"
        };
        Assert.Equal("[00:01.00]你好", searchResult.TranslationLyrics);

        // Verify legacy SettingsSnapshot JSON without the 8 lyric toggles defaults all 8 to true.
        const string legacyJson = """
        {
          "language": "zh-CN",
          "experimentalFeaturesEnabled": false,
          "onlineModeEnabled": true,
          "audioOutputMode": "wasapi-shared",
          "audioOutputDevice": "auto",
          "fadeEnabled": true,
          "fadeDurationMs": 220,
          "libraryFolders": [],
          "favoritePaths": [],
          "favoriteOrderPaths": [],
          "trackOrderPaths": [],
          "hiddenTrackPaths": [],
          "searchHistory": [],
          "migration": {
            "sourceFile": "",
            "sourceFound": false,
            "migratedKeyCount": 0,
            "migratedAt": "0001-01-01T00:00:00+00:00",
            "values": {}
          }
        }
        """;

        var deserialized = JsonSerializer.Deserialize<SettingsSnapshot>(
            legacyJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(deserialized);
        Assert.True(deserialized!.AmllLyricsEnabled);
        Assert.True(deserialized.LunaBeatLyricsEnabled);
        Assert.True(deserialized.ZennmnLyricsEnabled);
        Assert.True(deserialized.NetEaseLyricsEnabled);
        Assert.True(deserialized.QqLyricsEnabled);
        Assert.True(deserialized.KugouLyricsEnabled);
        Assert.True(deserialized.LrcLibLyricsEnabled);
        Assert.True(deserialized.GdStudioLyricsEnabled);
    }
}
