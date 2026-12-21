using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class PhaseCLyricsSuperchargeTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"PrismWavePhaseCTests-{Guid.NewGuid():N}");

    public PhaseCLyricsSuperchargeTests()
    {
        Directory.CreateDirectory(_tempDir);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    #region QqQrcDecoderTests

    [Fact]
    public void QqQrcDecoder_VerifiesNonStandardSBoxesAndDiffersFromFipsTripleDes()
    {
        // Verify Tencent's two historical S-box deviations directly.
        Assert.Equal(15, QqQrcDecoder.GetSBoxValueForTest(1, 23));
        Assert.Equal(10, QqQrcDecoder.GetSBoxValueForTest(3, 53));

        // Verify non-standard 3DES produces a completely different block than standard FIPS TripleDES.
        var plainBlock = new byte[] { 0x78, 0x9C, 0x8B, 0x36, 0xD0, 0x31, 0x34, 0x30 };
        var qqEncrypted = QqQrcDecoder.EncryptForTest(plainBlock);
        var qqDecrypted = QqQrcDecoder.DecryptBlocksForTest(qqEncrypted);
        Assert.Equal(plainBlock, qqDecrypted);

        var key = Encoding.ASCII.GetBytes("!@#)(*$%123ZXC!@!@#)(NHL");
        using var fips = TripleDES.Create();
        fips.Mode = CipherMode.ECB;
        fips.Padding = PaddingMode.None;
        fips.Key = key;
        var fipsEncrypted = fips.CreateEncryptor().TransformFinalBlock(plainBlock, 0, plainBlock.Length);
        Assert.NotEqual(fipsEncrypted, qqEncrypted);

        // Old standard-FIPS TripleDES fixture must NOT decrypt anymore.
        Assert.Null(QqQrcDecoder.Decrypt("28308A27A460E589D0583A2625C428682F393E78386138F7"));
    }

    [Fact]
    public void QqQrcDecoder_DecryptsKnownNonStandardVectorAndHandlesTrailingZeroPadding()
    {
        // Independent precomputed QQ non-standard 3DES vector for zlib("[0,1000]Hi(0,1000)") + 3 trailing 0x00 bytes.
        const string knownVector = "BB1DB48DC814CA52F0A56DB8E43CE554A4E2EE0C0CD02F5B";
        Assert.Equal("[0,1000]Hi(0,1000)", QqQrcDecoder.Decrypt(knownVector));

        const string sampleQrc = "[0,2000]你(0,500)好(500,500)世(1000,500)界(1500,500)\n[2500,1500]Hello (2500,700)World(3200,800)";
        for (var trailingZeros = 0; trailingZeros <= 7; trailingZeros++)
        {
            var hex = QqQrcDecoder.EncryptLyricsForTest(sampleQrc, trailingZeroBytes: trailingZeros);
            Assert.Equal(sampleQrc, QqQrcDecoder.Decrypt(hex));
        }

        // Corrupted payload must fail Adler-32 / zlib validation and return null.
        var corrupted = QqQrcDecoder.EncryptForTest(new byte[16]);
        Assert.Null(QqQrcDecoder.Decrypt(Convert.ToHexString(corrupted)));
        Assert.Null(QqQrcDecoder.Decrypt(string.Empty));
        Assert.Null(QqQrcDecoder.Decrypt("ABC"));
    }

    [Fact]
    public void QqQrcDecoder_RejectsOversizedInflatedPayload()
    {
        // Compress > 2 MB of repeated 'A' (compresses tiny, inflates past 2 MB limit).
        var huge = new string('A', (2 * 1024 * 1024) + 1024);
        var hex = QqQrcDecoder.EncryptLyricsForTest(huge);
        Assert.Null(QqQrcDecoder.Decrypt(hex));
    }

    #endregion

    #region AmllTtmlParserTests

    [Fact]
    public void AmllTtmlParser_ExtractsHeadItunesTranslationsPreferringSimplifiedChinese()
    {
        const string xml = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:ttm="http://www.w3.org/ns/ttml#metadata"
                xmlns:itunes="http://music.apple.com/lyric-ttml-internal">
              <head>
                <metadata>
                  <iTunesMetadata xmlns="http://music.apple.com/lyric-ttml-internal">
                    <translations>
                      <translation type="subtitle" xml:lang="ja">
                        <text for="L1">こんにちは世界</text>
                        <text for="L2">さようなら</text>
                      </translation>
                      <translation type="subtitle" xml:lang="zh-Hans">
                        <text for="L1">你好世界</text>
                      </translation>
                    </translations>
                  </iTunesMetadata>
                </metadata>
              </head>
              <body>
                <div>
                  <p begin="00:10.000" end="00:13.000" itunes:key="L1">
                    <span begin="00:10.000" end="00:11.200">Hello </span>
                    <span begin="00:11.200" end="00:13.000">world</span>
                  </p>
                  <p begin="00:14.000" end="00:16.000" itunes:key="L2">
                    <span begin="00:14.000" end="00:16.000">Goodbye</span>
                  </p>
                </div>
              </body>
            </tt>
            """;

        var doc = AmllTtmlParser.Parse(xml);

        Assert.Equal(2, doc.Lines.Count);
        Assert.Equal("Hello world", doc.Lines[0].Text);
        Assert.Equal("Hello world", string.Concat(doc.Lines[0].TimedSegments.Select(s => s.Text)));
        Assert.Equal("你好世界", doc.Lines[0].Translation);
        Assert.True(doc.Lines[0].HasTranslation);

        // Falls back to first available translation when zh-Hans lacks that line key.
        Assert.Equal("Goodbye", doc.Lines[1].Text);
        Assert.Equal("さようなら", doc.Lines[1].Translation);
    }

    [Fact]
    public void AmllTtmlParser_ExtractsInlineTranslationSpanWithoutPollutingPrimaryTextOrSegments()
    {
        const string xml = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:ttm="http://www.w3.org/ns/ttml#metadata">
              <body>
                <div>
                  <p begin="00:05.000" end="00:08.000">
                    <span begin="00:05.000" end="00:06.500">Star</span><span begin="00:06.500" end="00:08.000">light</span>
                    <span ttm:role="x-bg"><span begin="00:07.000" end="00:08.000">ooh</span></span>
                    <span ttm:role="x-roman">sutāraito</span>
                    <span ttm:role="x-translation" xml:lang="en">Starlight EN</span>
                    <span ttm:role="x-translation" xml:lang="zh-CN">星光</span>
                  </p>
                </div>
              </body>
            </tt>
            """;

        var doc = AmllTtmlParser.Parse(xml);
        var line = Assert.Single(doc.Lines);
        Assert.Equal("Starlight", line.Text);
        Assert.Equal("Starlight", string.Concat(line.TimedSegments.Select(s => s.Text)));
        Assert.Equal(2, line.TimedSegments.Count);
        Assert.Equal("星光", line.Translation);
    }

    [Fact]
    public void AmllTtmlParser_SecurityBoundsRemainEnforced()
    {
        const string xxe = """
            <!DOCTYPE tt [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>
            <tt xmlns="http://www.w3.org/ns/ttml"><body><div><p begin="1">&xxe;</p></div></body></tt>
            """;
        Assert.Throws<XmlException>(() => AmllTtmlParser.Parse(xxe));
        var tooDeep = "<tt xmlns=\"http://www.w3.org/ns/ttml\"><body>"
            + string.Concat(Enumerable.Repeat("<div>", 34))
            + "<p begin=\"1\">x</p>"
            + string.Concat(Enumerable.Repeat("</div>", 34))
            + "</body></tt>";
        Assert.Throws<XmlException>(() => AmllTtmlParser.Parse(tooDeep));
    }

    #endregion

    #region AmllLyricsClientTests

    [Fact]
    public async Task AmllLyricsClient_ProbesAppleMusicIdFromItunesAndValidatesResponseIds()
    {
        var requests = new ConcurrentQueue<Uri>();
        const string ttml = """<tt xmlns="http://www.w3.org/ns/ttml"><body><p begin="1"><span begin="1" end="2">Word</span></p></body></tt>""";
        var handler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            requests.Enqueue(uri);
            if (uri.Host == "itunes.apple.com" && uri.AbsolutePath == "/search")
            {
                return Task.FromResult(Json("""
                    {"resultCount":1,"results":[{"kind":"song","trackId":1461280616,"trackName":"說好不哭","artistName":"周杰倫","collectionName":"說好不哭","trackTimeMillis":222000}]}
                    """));
            }

            if (uri.Host == "api.amll.dev" && uri.Query == "?appleMusicId=1461280616")
            {
                return Task.FromResult(Json(JsonSerializer.Serialize(new
                {
                    status = 200,
                    data = new
                    {
                        id = 999111222L,
                        format = "ttml",
                        lyrics = ttml,
                        appleMusicIds = new[] { "1461280616" },
                        musicNames = new[] { "说好不哭" },
                        artistNames = new[] { "周杰伦" }
                    }
                })));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var http = new HttpClient(handler);
        var itunes = new ItunesCatalogService(http);
        var client = new AmllLyricsClient(http, () => true);
        var track = CreateTrack("song.flac", title: "说好不哭", artist: "周杰伦", album: "说好不哭", durationSeconds: 222);

        var doc = await client.FindAsync(track, ncmId: null, entryId: null, CancellationToken.None, itunes);

        Assert.NotNull(doc);
        Assert.Equal("AMLL", doc.Provider);
        Assert.Equal("Word", Assert.Single(doc.Lines).Text);
        Assert.Contains(requests, u => u.Host == "api.amll.dev" && u.Query == "?appleMusicId=1461280616");
        Assert.DoesNotContain(requests, u => u.Host == "api.amll.dev" && u.AbsolutePath.EndsWith("/search", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AmllLyricsClient_RetriesSimplifiedChineseAndRejectsMismatchedEditionTags()
    {
        var requests = new ConcurrentQueue<Uri>();
        const string ttml = """<tt xmlns="http://www.w3.org/ns/ttml"><body><p begin="1"><span begin="1" end="2">好听</span></p></body></tt>""";
        var handler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            requests.Enqueue(uri);
            if (uri.Host == "api.amll.dev" && uri.AbsolutePath.EndsWith("/search", StringComparison.Ordinal))
            {
                var q = Uri.UnescapeDataString(uri.Query);
                if (q.Contains("musicName=说好不哭", StringComparison.Ordinal))
                {
                    return Task.FromResult(Json("""
                        {"status":200,"data":{"items":[
                          {"id":1001,"musicNames":["说好不哭 (Live)"],"artistNames":["周杰伦"]},
                          {"id":1002,"musicNames":["说好不哭 (with 五月天阿信)"],"artistNames":["周杰伦"]}
                        ]}}
                        """));
                }

                return Task.FromResult(Json("""{"status":200,"data":{"items":[]}}"""));
            }

            if (uri.Host == "api.amll.dev" && uri.Query == "?id=1002")
            {
                return Task.FromResult(Json(JsonSerializer.Serialize(new
                {
                    status = 200,
                    data = new { id = 1002L, format = "ttml", lyrics = ttml, musicNames = new[] { "说好不哭 (with 五月天阿信)" }, artistNames = new[] { "周杰伦" } }
                })));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var http = new HttpClient(handler);
        var client = new AmllLyricsClient(http, () => true);
        var track = CreateTrack("song.flac", title: "說好不哭", artist: "周杰倫", durationSeconds: 222);

        var doc = await client.FindAsync(track, ncmId: null, entryId: null, CancellationToken.None);

        Assert.NotNull(doc);
        Assert.Equal("1002", doc.EntryId);
        Assert.Contains(requests, u => Uri.UnescapeDataString(u.Query).Contains("musicName=说好不哭", StringComparison.Ordinal));
    }

    #endregion

    #region CommunityTtmlLyricsClientTests

    [Fact]
    public async Task CommunityTtml_AmllStatic_FastPathsAndNoSteveXmhOrCooldownOn404()
    {
        var requests = new ConcurrentQueue<Uri>();
        const string ttml = """<tt xmlns="http://www.w3.org/ns/ttml"><body><p begin="1"><span begin="1" end="2">Fast</span></p></body></tt>""";
        var handler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            requests.Enqueue(uri);
            if (uri.AbsoluteUri == "https://fastly.jsdelivr.net/gh/amll-dev/amll-ttml-db@main/ncm-lyrics/185809.ttml")
            {
                return Task.FromResult(Text(ttml));
            }

            if (uri.AbsoluteUri == "https://fastly.jsdelivr.net/gh/amll-dev/amll-ttml-db@main/qq-lyrics/0032UZe62rZk9K.ttml")
            {
                return Task.FromResult(Text(ttml));
            }

            if (uri.AbsoluteUri == "https://fastly.jsdelivr.net/gh/amll-dev/amll-ttml-db@main/am-lyrics/1461280616.ttml")
            {
                return Task.FromResult(Text(ttml));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var cooldown = new HostCooldownGuard();
        using var http = new HttpClient(handler);
        var client = new CommunityTtmlLyricsClient(http, () => true, cooldown: cooldown, cacheDirectory: Path.Combine(_tempDir, "static"));

        // 1. 0ms NetEase fast path (zero iTunes calls)
        var ncmDoc = await client.FindAmllStaticAsync(CreateTrack("a.flac"), ncmId: "185809");
        Assert.NotNull(ncmDoc);
        Assert.DoesNotContain(requests, u => u.Host == "itunes.apple.com");

        // 2. 0ms QQ fast path
        var qqDoc = await client.FindAmllStaticAsync(CreateTrack("b.flac") with { Provider = "qq", OnlineProviderTrackId = "0032UZe62rZk9K" });
        Assert.NotNull(qqDoc);

        // 3. Apple Music direct path
        var amDoc = await client.FindAmllStaticAsync(CreateTrack("c.flac"), directAppleMusicIds: ["1461280616"]);
        Assert.NotNull(amDoc);

        // 4. 404 miss: must NOT retry Steve-xmh, must NOT retry cdn.jsdelivr.net, and must NOT trip cooldown!
        requests.Clear();
        var miss = await client.FindAmllStaticAsync(CreateTrack("d.flac"), ncmId: "999999999");
        Assert.Null(miss);
        Assert.False(cooldown.IsDegraded("fastly.jsdelivr.net"));
        Assert.DoesNotContain(requests, u => u.AbsoluteUri.Contains("Steve-xmh", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(requests, u => u.Host == "cdn.jsdelivr.net");
    }

    [Fact]
    public async Task CommunityTtml_LunaBeat_ResolvesManifestIndexRelativeToApiV1AndSongPathRelativeToTtmlHub()
    {
        var requests = new ConcurrentQueue<Uri>();
        const string ttml = """<tt xmlns="http://www.w3.org/ns/ttml"><body><p begin="2"><span begin="2" end="3">Luna</span></p></body></tt>""";
        var handler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            requests.Enqueue(uri);
            return Task.FromResult(uri.AbsoluteUri switch
            {
                "https://2755337087.github.io/ttml-hub/api/v1/manifest.json" =>
                    Json("""{"schemaVersion":2,"songCount":2829,"index":"songs.json"}"""),
                "https://2755337087.github.io/ttml-hub/api/v1/songs.json" =>
                    Json("""
                    {"songs":[
                      {"title":"Night Drive","artist":"Dreamer","path":"lyrics/Night Drive.ttml","sourceIds":{"appleMusicId":[777001,"777002"]}},
                      {"title":"晴天 (Album Version)","artist":"周杰倫","path":"lyrics/晴天.ttml","duration":269}
                    ]}
                    """),
                "https://2755337087.github.io/ttml-hub/lyrics/Night%20Drive.ttml" => Text(ttml),
                "https://2755337087.github.io/ttml-hub/lyrics/%E6%99%B4%E5%A4%A9.ttml" => Text(ttml),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            });
        });

        using var http = new HttpClient(handler);
        var cacheDir = Path.Combine(_tempDir, "lunabeat");
        var client = new CommunityTtmlLyricsClient(http, () => true, cacheDirectory: cacheDir);

        // Match via nested sourceIds.appleMusicId[]
        var byId = await client.FindLunaBeatAsync(CreateTrack("x.flac", title: "Unrelated Title", artist: "Other"), directAppleMusicIds: ["777002"]);
        Assert.NotNull(byId);
        Assert.Equal("LunaBeat", byId.Provider);
        Assert.Contains(requests, u => u.AbsoluteUri == "https://2755337087.github.io/ttml-hub/api/v1/songs.json");
        Assert.Contains(requests, u => u.AbsoluteUri == "https://2755337087.github.io/ttml-hub/lyrics/Night%20Drive.ttml");

        // Match via O(1) NormalizeKey core-title + Trad->Simp bucket (using cached index)
        var byTitle = await client.FindLunaBeatAsync(CreateTrack("y.flac", title: "晴天", artist: "周杰伦", durationSeconds: 269));
        Assert.NotNull(byTitle);
        Assert.True(File.Exists(Path.Combine(cacheDir, "lunabeat-songs.json")));
    }

    [Fact]
    public async Task CommunityTtml_Zennmn_RacesMirrorsParsesEntriesAlternateIdsPluralTitlesAndSkipsDisabled()
    {
        var requests = new ConcurrentQueue<Uri>();
        const string ttml = """<tt xmlns="http://www.w3.org/ns/ttml"><body><p begin="3"><span begin="3" end="4">ZennmnHit</span></p></body></tt>""";
        var handler = new DelegateHandler(async (req, ct) =>
        {
            var uri = req.RequestUri!;
            requests.Enqueue(uri);
            if (uri.Host == "fastly.jsdelivr.net" && uri.AbsolutePath.EndsWith("/index.json", StringComparison.Ordinal))
            {
                await Task.Delay(500, ct);
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            if (uri.Host == "cdn.jsdelivr.net" && uri.AbsolutePath.EndsWith("/index.json", StringComparison.Ordinal))
            {
                return Json("""
                {"version":1,"entries":[
                  {"appleMusicId":11111,"titles":["Disabled Song"],"artists":["Artist"],"path":"am-lyrics/disabled.ttml","enabled":false},
                  {"appleMusicId":1461280616,"alternateIds":[1446021775,"1446021776"],"titles":["Hello World","你好世界"],"artists":["Jane Doe","简"],"path":"am-lyrics/Hello World.ttml","enabled":true}
                ]}
                """);
            }

            if (uri.Host == "raw.githubusercontent.com" && uri.AbsolutePath.EndsWith("/index.json", StringComparison.Ordinal))
            {
                await Task.Delay(500, ct);
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (uri.AbsoluteUri == "https://fastly.jsdelivr.net/gh/Zennmn/am-lyrics@main/am-lyrics/Hello%20World.ttml"
                || uri.AbsoluteUri == "https://cdn.jsdelivr.net/gh/Zennmn/am-lyrics@main/am-lyrics/Hello%20World.ttml")
            {
                return Text(ttml);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var client = new CommunityTtmlLyricsClient(http, () => true, cacheDirectory: Path.Combine(_tempDir, "zennmn"));

        // Disabled entry must be skipped.
        var disabled = await client.FindZennmnAsync(CreateTrack("d.flac", title: "Disabled Song", artist: "Artist"), directAppleMusicIds: ["11111"]);
        Assert.Null(disabled);

        // Alternate ID match (numeric & string) + segment-encoded path.
        var byAltId = await client.FindZennmnAsync(CreateTrack("a.flac", title: "Anything", artist: "Any"), directAppleMusicIds: ["1446021775"]);
        Assert.NotNull(byAltId);
        Assert.Equal("Zennmn", byAltId.Provider);

        // Plural titles[] / artists[] match.
        var byPlural = await client.FindZennmnAsync(CreateTrack("b.flac", title: "你好世界", artist: "简"));
        Assert.NotNull(byPlural);
        Assert.Contains(requests, u => u.Host == "fastly.jsdelivr.net" && u.AbsolutePath.EndsWith("/index.json", StringComparison.Ordinal));
        Assert.Contains(requests, u => u.Host == "cdn.jsdelivr.net" && u.AbsolutePath.EndsWith("/index.json", StringComparison.Ordinal));
        Assert.Contains(requests, u => u.Host == "raw.githubusercontent.com" && u.AbsolutePath.EndsWith("/index.json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CommunityTtml_StaleDiskFallbackDecoupledLoadAndRedirectSecurity()
    {
        var cacheDir = Path.Combine(_tempDir, "stale");
        Directory.CreateDirectory(cacheDir);
        var stalePath = Path.Combine(cacheDir, "lunabeat-songs.json");
        await File.WriteAllTextAsync(stalePath, """
            {"songs":[{"title":"Cached Track","artist":"Cached Artist","path":"lyrics/cached.ttml","sourceIds":{"appleMusicId":["55501"]}}]}
            """);
        File.SetLastWriteTimeUtc(stalePath, DateTime.UtcNow.AddDays(-30));

        const string ttml = """<tt xmlns="http://www.w3.org/ns/ttml"><body><p begin="1"><span begin="1" end="2">FromStale</span></p></body></tt>""";
        var manifestCalls = 0;
        var handler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            if (uri.AbsoluteUri.EndsWith("/manifest.json", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref manifestCalls);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            if (uri.AbsoluteUri == "https://2755337087.github.io/ttml-hub/lyrics/cached.ttml")
            {
                return Task.FromResult(Text(ttml));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        // 1. Stale disk cache is used when manifest fails; after cooldown clears, TTML fetches cleanly.
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var cooldown = new HostCooldownGuard(TimeSpan.FromSeconds(180), time);
        using var http = new HttpClient(handler);
        var client = new CommunityTtmlLyricsClient(http, () => true, cooldown: cooldown, cacheDirectory: cacheDir, timeProvider: time);
        await client.PrewarmIndexesAsync();
        Assert.Equal(1, manifestCalls);
        Assert.True(cooldown.IsDegraded("2755337087.github.io"));
        time.Advance(TimeSpan.FromSeconds(181));

        var hit = await client.FindLunaBeatAsync(CreateTrack("s.flac", title: "Cached Track", artist: "Cached Artist"), directAppleMusicIds: ["55501"]);
        Assert.NotNull(hit);
        Assert.Equal("FromStale", Assert.Single(hit.Lines).Text);

        // 2. Redirect to non-allowlisted host is blocked.
        var evilRequests = 0;
        var redirectHandler = new DelegateHandler((req, _) =>
        {
            if (req.RequestUri!.Host == "evil.example.com")
            {
                Interlocked.Increment(ref evilRequests);
                return Task.FromResult(Text(ttml));
            }

            var redir = new HttpResponseMessage(HttpStatusCode.Found);
            redir.Headers.Location = new Uri("https://evil.example.com/steal.ttml");
            return Task.FromResult(redir);
        });
        using var redirectHttp = new HttpClient(redirectHandler);
        var secureClient = new CommunityTtmlLyricsClient(redirectHttp, () => true, cacheDirectory: Path.Combine(_tempDir, "sec"));
        Assert.Null(await secureClient.FindAmllStaticAsync(CreateTrack("sec.flac"), ncmId: "12345"));
        Assert.Equal(0, evilRequests);

        // 3. Decoupled background index loading survives Track A cancellation.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var indexFetchCount = 0;
        var decoupledHandler = new DelegateHandler(async (req, ct) =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "cdn.jsdelivr.net" && uri.AbsolutePath.EndsWith("/index.json", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref indexFetchCount);
                await gate.Task.WaitAsync(ct);
                return Json("""{"entries":[{"appleMusicId":8888,"titles":["Decoupled"],"artists":["Band"],"path":"am-lyrics/dec.ttml"}]}""");
            }

            if (uri.AbsolutePath.EndsWith("/dec.ttml", StringComparison.Ordinal))
            {
                return Text(ttml);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var decoupledHttp = new HttpClient(decoupledHandler);
        var decoupledClient = new CommunityTtmlLyricsClient(decoupledHttp, () => true, cacheDirectory: Path.Combine(_tempDir, "decoupled"));
        using var trackACts = new CancellationTokenSource();
        var trackA = decoupledClient.FindZennmnAsync(CreateTrack("a.flac", title: "Decoupled", artist: "Band"), directAppleMusicIds: ["8888"], cancellationToken: trackACts.Token);
        trackACts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => trackA);

        var trackB = decoupledClient.FindZennmnAsync(CreateTrack("b.flac", title: "Decoupled", artist: "Band"), directAppleMusicIds: ["8888"]);
        gate.SetResult();
        var docB = await trackB;
        Assert.NotNull(docB);
        Assert.Equal(1, indexFetchCount);
    }

    #endregion

    #region LyricsServiceUpgradesTests

    [Fact]
    public async Task NetEase_HandlesTextPlainEmptyResultCreditsInstrumentalOsPcFallbackAndYrcLrcBridge()
    {
        // 1. text/plain JSON accepted + JSON credits stripped + tlyric bridged via lrc (±12s offset!) onto yrc lines.
        var bridgeHandler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "music.163.com" && uri.AbsolutePath == "/api/song/lyric/v1")
            {
                var payload = """
                    {
                      "code": 200,
                      "yrc": {"lyric": "{\"t\":0,\"c\":[{\"tx\":\"作词: Tester\"}]}\n[10000,2000](10000,1000,0)Hello (11000,1000,0)world\n[20000,2000](20000,2000,0)Goodbye"},
                      "lrc": {"lyric": "{\"t\":0,\"c\":[{\"tx\":\"作曲: Tester\"}]}\n[00:16.00]Hello world\n[00:20.50]Goodbye"},
                      "tlyric": {"lyric": "{\"t\":0,\"c\":[{\"tx\":\"翻译: Tester\"}]}\n[00:16.00]你好世界\n[00:20.50]再见"}
                    }
                    """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "text/plain")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var neteaseTrack = CreateTrack("online://netease/5001", isRemote: true, title: "Hello", artist: "Singer") with
        {
            Provider = "NetEase",
            OnlineProviderTrackId = "5001"
        };
        var bridgeService = CreateService(bridgeHandler, "ne-bridge");
        var bridged = await bridgeService.LoadLyricsDocumentAsync(neteaseTrack, forceOnline: true);

        Assert.Equal("netease-yrc", bridged.Provider);
        Assert.Equal(2, bridged.Lines.Count);
        Assert.Equal("Hello world", bridged.Lines[0].Text);
        // Bridged across a 6-second offset (10s YRC vs 16s LRC/tlyric, within ±12s!)
        Assert.Equal("你好世界", bridged.Lines[0].Translation);
        Assert.Equal("再见", bridged.Lines[1].Translation);

        // 2. Fallback to /api/song/lyric?os=pc when /v1 returns empty.
        var fallbackPaths = new ConcurrentQueue<string>();
        var fallbackHandler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            fallbackPaths.Enqueue(uri.PathAndQuery);
            if (uri.Host == "music.163.com" && uri.AbsolutePath == "/api/song/lyric/v1")
            {
                return Task.FromResult(Json("""{"code":200,"lrc":{"lyric":""}}"""));
            }

            if (uri.Host == "music.163.com" && uri.AbsolutePath == "/api/song/lyric")
            {
                return Task.FromResult(Json("""{"code":200,"lrc":{"lyric":"[00:01.00]Legacy line"},"tlyric":{"lyric":"[00:01.10]经典翻译"}}"""));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        var fallbackDoc = await CreateService(fallbackHandler, "ne-fallback").LoadLyricsDocumentAsync(neteaseTrack, forceOnline: true);
        Assert.Equal("netease", fallbackDoc.Provider);
        Assert.Equal("Legacy line", Assert.Single(fallbackDoc.Lines).Text);
        Assert.Equal("经典翻译", fallbackDoc.Lines[0].Translation);
        Assert.Contains(fallbackPaths, p => p.StartsWith("/api/song/lyric?os=pc&id=5001", StringComparison.Ordinal));

        // 3. Instrumental "纯音乐，请欣赏" returns empty (not fake lyrics) and empty result:{} + text/html rejected.
        var instHandler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "music.163.com" && uri.AbsolutePath == "/api/cloudsearch/pc")
            {
                return Task.FromResult(Json("""{"code":200,"result":{}}"""));
            }

            if (uri.Host == "music.163.com" && uri.AbsolutePath == "/api/song/lyric/v1")
            {
                return Task.FromResult(Json("""{"code":200,"lrc":{"lyric":"[00:00.00]纯音乐，请欣赏"}}"""));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        var instDoc = await CreateService(instHandler, "ne-inst").LoadLyricsDocumentAsync(neteaseTrack, forceOnline: true);
        Assert.True(instDoc.IsEmpty);
        var emptySearch = await CreateService(instHandler, "ne-empty").SearchOnlineLyricsAsync(CreateTrack("x.flac"), "Unknown");
        Assert.Empty(emptySearch);

        var htmlHandler = new DelegateHandler((req, _) =>
        {
            if (req.RequestUri!.Host == "music.163.com")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html>blocked</html>", Encoding.UTF8, "text/html")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        var htmlDoc = await CreateService(htmlHandler, "ne-html").LoadLyricsDocumentAsync(neteaseTrack, forceOnline: true);
        Assert.True(htmlDoc.IsEmpty);
        Assert.True(htmlDoc.LookupIncomplete);
    }

    [Fact]
    public async Task QqMusic_UsesShc6FallbackShcJsonpGb18030AndExtractsTranslationsWithoutCopyrightNoise()
    {
        var shc6Hit = 0;
        var shcFallbackHit = 0;
        var transParamSeen = false;

        // GB18030 + JSONP response from shc.y.qq.com fallback!
        var gb18030Jsonp = """MusicJsonCallback({"code":0,"data":{"song":{"list":[{"songid":9001,"songmid":"001ABC23456789","songname":"晴天","singer":[{"name":"周杰伦"}],"album":{"name":"叶惠美"},"interval":269}]}}});""";
        var gb18030Bytes = Encoding.GetEncoding("GB18030").GetBytes(gb18030Jsonp);

        var handler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "shc6.y.qq.com" && uri.AbsolutePath.Contains("client_search_cp", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref shc6Hit);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            if (uri.Host == "shc.y.qq.com" && uri.AbsolutePath.Contains("client_search_cp", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref shcFallbackHit);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(gb18030Bytes)
                });
            }

            if (uri.Host == "c.y.qq.com" && uri.AbsolutePath.Contains("fcg_query_lyric_new", StringComparison.Ordinal))
            {
                transParamSeen = uri.Query.Contains("trans=1", StringComparison.Ordinal);
                return Task.FromResult(Json("""
                    {"retcode":0,"lyric":"[00:01.00]It&apos;s sunny\n[00:04.00]Blue sky","trans":"[00:00.00]QQ音乐享有本翻译作品的著作权\n[00:01.00]天晴了\n[00:02.00]//\n[00:04.00]蓝天\n[00:05.00]TME享有本翻译作品的著作权"}
                    """));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var settings = AllDisabledSettings() with { QqLyricsEnabled = true };
        var service = CreateService(handler, "qq-shc", settings);
        var doc = await service.LoadLyricsDocumentAsync(CreateTrack("q.flac", title: "晴天", artist: "周杰伦", durationSeconds: 269), forceOnline: true);

        Assert.True(shc6Hit >= 1);
        Assert.True(shcFallbackHit >= 1);
        Assert.True(transParamSeen);
        Assert.Equal("qqmusic", doc.Provider);
        Assert.Equal(2, doc.Lines.Count);
        Assert.Equal("It's sunny", doc.Lines[0].Text);
        Assert.Equal("天晴了", doc.Lines[0].Translation);
        Assert.Equal("Blue sky", doc.Lines[1].Text);
        Assert.Equal("蓝天", doc.Lines[1].Translation);
        Assert.DoesNotContain(doc.Lines, l => (l.Translation ?? "").Contains("著作权", StringComparison.Ordinal));
    }

    [Fact]
    public async Task QqMusic_DecryptsMusicUAndLegacyQrcTranslations()
    {
        var encMain = QqQrcDecoder.EncryptLyricsForTest("[1000,2000]Hello (1000,1000)world(2000,1000)");
        var encTrans = QqQrcDecoder.EncryptLyricsForTest("[00:01.00]你好世界\n[00:02.00]QQ音乐享有本翻译作品的著作权");

        var legacyHandler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "shc6.y.qq.com")
            {
                return Task.FromResult(Json("""{"code":0,"data":{"song":{"list":[{"songid":777,"songmid":"001ABC23456789","songname":"Song","singer":[{"name":"Artist"}],"interval":120}]}}}"""));
            }

            if (uri.Host == "c.y.qq.com" && uri.AbsolutePath.Contains("lyric_download", StringComparison.Ordinal))
            {
                return Task.FromResult(Text($"<lyric><content><![CDATA[{encMain}]]></content><contentts><![CDATA[{encTrans}]]></contentts></lyric>"));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var settings = AllDisabledSettings() with { QqLyricsEnabled = true };
        var doc = await CreateService(legacyHandler, "qq-legacy-trans", settings)
            .LoadLyricsDocumentAsync(CreateTrack("l.flac"), forceOnline: true);

        Assert.True(doc.HasTimedSegments);
        var line = Assert.Single(doc.Lines);
        Assert.Equal("Hello world", line.Text);
        Assert.Equal("你好世界", line.Translation);
    }

    [Fact]
    public async Task Kugou_Tier1PublicLrcDecodesBase64WithoutKrcOrConceptKeys()
    {
        var rawLrc = "[00:02.00]酷狗公开歌词第一行\n[00:05.50]第二行";
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawLrc));
        var requests = new ConcurrentQueue<Uri>();

        var handler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            requests.Enqueue(uri);
            if (uri.Host == "songsearch.kugou.com" && uri.AbsolutePath == "/song_search_v2")
            {
                return Task.FromResult(Json("""{"data":{"lists":[{"FileHash":"0123456789abcdef0123456789abcdef","SongName":"Song","SingerName":"Artist","AlbumName":"Album","Duration":120}]}}"""));
            }

            if (uri.Host == "krcs.kugou.com" && uri.AbsolutePath == "/search")
            {
                return Task.FromResult(Json("""{"candidates":[{"id":"54321","accesskey":"ABCDEF1234567890"}]}"""));
            }

            if (uri.Host == "lyrics.kugou.com" && uri.AbsolutePath == "/download")
            {
                Assert.Contains("fmt=lrc", uri.Query);
                Assert.Contains("charset=utf8", uri.Query);
                return Task.FromResult(Json(JsonSerializer.Serialize(new { content = b64 })));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var settings = AllDisabledSettings() with { KugouLyricsEnabled = true };
        var doc = await CreateService(handler, "kugou", settings)
            .LoadLyricsDocumentAsync(CreateTrack("k.flac"), forceOnline: true);

        Assert.Equal("kugou", doc.Provider);
        Assert.Equal(2, doc.Lines.Count);
        Assert.Equal("酷狗公开歌词第一行", doc.Lines[0].Text);
        Assert.DoesNotContain(requests, u => u.AbsoluteUri.Contains("3116", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Backfill_MonotonicChineseTranslationAlignsWithin1350msWithBoundedGraceWindow()
    {
        // Build a rich foreign (English, >= 24 foreign chars, 0 Han) word-synced TTML (6 lines, 24 words -> IsRichWordHit = true).
        var sb = new StringBuilder();
        sb.Append("""<tt xmlns="http://www.w3.org/ns/ttml"><body><div>""");
        for (var i = 0; i < 6; i++)
        {
            var start = (i + 1) * 5;
            sb.Append($"""<p begin="{start}" end="{start + 4}"><span begin="{start}" end="{start + 1}">Hello </span><span begin="{start + 1}" end="{start + 2}">beautiful </span><span begin="{start + 2}" end="{start + 3}">shining </span><span begin="{start + 3}" end="{start + 4}">world</span></p>""");
        }
        sb.Append("</div></body></tt>");
        var richForeignTtml = sb.ToString();

        var handler = new DelegateHandler(async (req, ct) =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.amll.dev" && uri.AbsolutePath.EndsWith("/search", StringComparison.Ordinal))
            {
                return Json("""{"status":200,"data":{"items":[{"id":7777,"musicNames":["Song"],"artistNames":["Artist"],"albumNames":["Album"]}]}}""");
            }

            if (uri.Host == "api.amll.dev" && uri.Query == "?id=7777")
            {
                return Json(JsonSerializer.Serialize(new { status = 200, data = new { id = 7777L, format = "ttml", lyrics = richForeignTtml } }));
            }

            if (uri.Host == "music.163.com" && uri.AbsolutePath == "/api/cloudsearch/pc")
            {
                // Arrive slightly AFTER AMLL wins, well inside the 1.2s grace window!
                await Task.Delay(80, ct);
                return Json("""{"code":200,"result":{"songs":[{"id":8888,"name":"Song","ar":[{"name":"Artist"}],"al":{"name":"Album"},"dt":120000}]}}""");
            }

            if (uri.Host == "music.163.com" && uri.AbsolutePath == "/api/song/lyric/v1")
            {
                return Json("""
                    {
                      "code": 200,
                      "lrc": {"lyric": "[00:05.00]Hello beautiful shining world\n[00:10.00]Hello beautiful shining world\n[00:15.00]Hello beautiful shining world"},
                      "tlyric": {"lyric": "[00:06.20]第一句翻译\n[00:08.90]第二句翻译\n[00:17.50]超出容差范围"}
                    }
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var settings = AllDisabledSettings() with { AmllLyricsEnabled = true, NetEaseLyricsEnabled = true };
        var service = CreateService(handler, "backfill", settings);
        var doc = await service.LoadLyricsDocumentAsync(CreateTrack("f.flac"), forceOnline: true);

        Assert.Equal("AMLL", doc.Provider);
        Assert.True(LyricsTextMatcher.IsRichWordHit(doc));
        // Line 0 at 5.0s matched 6.20s (+1.20s <= 1.35s)
        Assert.Equal("第一句翻译", doc.Lines[0].Translation);
        // Line 1 at 10.0s matched 8.90s (-1.10s <= 1.35s)
        Assert.Equal("第二句翻译", doc.Lines[1].Translation);
        // Line 2 at 15.0s did NOT match 17.50s (+2.50s > 1.35s)
        Assert.Null(doc.Lines[2].Translation);
    }

    [Fact]
    public async Task QualityGate_Tiny2LineWordPreviewDoesNotBeatCompleteLineSyncedAndWordBoundaryProtectsDemonSlayer()
    {
        // Word-boundary protection: "demo" must NOT reject "Demon Slayer".
        Assert.False(LyricsTextMatcher.ContainsEditionKeyword("Demon Slayer", "demo"));
        Assert.False(LyricsTextMatcher.HasMismatchedEditionTag("Demon Slayer", "", "Demon Slayer"));
        Assert.True(LyricsTextMatcher.HasMismatchedEditionTag("Demon Slayer", "", "Demon Slayer (Demo)"));

        // Exact artist entity matching: rejects partial-word substring false positives while allowing bilingual/collab aliases.
        Assert.False(LyricsService.IsCompatibleArtistEntity("Artist", "Other Artist"));
        Assert.False(LyricsService.IsCompatibleArtistEntity("May", "Mayday"));
        Assert.True(LyricsService.IsCompatibleArtistEntity("周杰倫", "周杰伦 (Jay Chou)"));
        Assert.True(LyricsService.IsCompatibleArtistEntity("Avicii", "Avicii, Audra Mae"));

        // 2-line word-synced preview (arriving first at 5ms) vs complete 8-line LRC (arriving at 40ms): complete 8-line LRC must win!
        const string tinyTtml = """
            <tt xmlns="http://www.w3.org/ns/ttml"><body><div>
              <p begin="1" end="2"><span begin="1" end="2">Preview1</span></p>
              <p begin="3" end="4"><span begin="3" end="4">Preview2</span></p>
            </div></body></tt>
            """;
        var fullLrc = string.Join('\n', Enumerable.Range(1, 8).Select(i => $"[00:{i * 5:00}.00]Complete lyric line {i}"));

        var handler = new DelegateHandler(async (req, ct) =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "api.amll.dev" && uri.AbsolutePath.EndsWith("/search", StringComparison.Ordinal))
            {
                await Task.Delay(5, ct);
                return Json("""{"status":200,"data":{"items":[{"id":301,"musicNames":["Demon Slayer"],"artistNames":["Artist"]}]}}""");
            }

            if (uri.Host == "api.amll.dev" && uri.Query == "?id=301")
            {
                return Json(JsonSerializer.Serialize(new { status = 200, data = new { id = 301L, format = "ttml", lyrics = tinyTtml } }));
            }

            if (uri.Host == "lrclib.net" && uri.AbsolutePath == "/api/get")
            {
                await Task.Delay(40, ct);
                return Json(JsonSerializer.Serialize(new
                {
                    id = 55,
                    trackName = "Demon Slayer",
                    artistName = "Artist",
                    duration = 120,
                    instrumental = false,
                    syncedLyrics = fullLrc
                }));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var settings = AllDisabledSettings() with { AmllLyricsEnabled = true, LrcLibLyricsEnabled = true };
        var doc = await CreateService(handler, "rich-gate", settings)
            .LoadLyricsDocumentAsync(CreateTrack("ds.flac", title: "Demon Slayer", artist: "Artist"), forceOnline: true);

        Assert.Equal("lrclib", doc.Provider);
        Assert.Equal(8, doc.Lines.Count);
    }

    [Fact]
    public async Task PerSourceToggles_DisableAllSourcesMakesZeroHttpCallsInResolveAndSearch()
    {
        var requests = new ConcurrentQueue<Uri>();
        var handler = new DelegateHandler((req, _) =>
        {
            requests.Enqueue(req.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var service = CreateService(handler, "all-off", AllDisabledSettings());
        var doc = await service.LoadLyricsDocumentAsync(CreateTrack("off.flac"), forceOnline: true);
        var search = await service.SearchOnlineLyricsAsync(CreateTrack("off.flac"), "Song Artist");

        Assert.True(doc.IsEmpty);
        Assert.Empty(search);
        Assert.Empty(requests);
    }

    [Fact]
    public void AmllTtmlParser_ExtractsPrefixedItunesMetadataWithUnprefixedChildren()
    {
        const string xml = """
            <tt xmlns="http://www.w3.org/ns/ttml"
                xmlns:itunes="http://music.apple.com/lyric-ttml-internal">
              <head>
                <metadata>
                  <itunes:iTunesMetadata>
                    <translations>
                      <translation type="subtitle" xml:lang="zh-Hans">
                        <text for="L1">中文翻译</text>
                      </translation>
                    </translations>
                  </itunes:iTunesMetadata>
                </metadata>
              </head>
              <body>
                <div>
                  <p begin="00:02.000" end="00:04.000" itunes:key="L1">
                    <span begin="00:02.000" end="00:04.000">Hello</span>
                  </p>
                </div>
              </body>
            </tt>
            """;

        var doc = AmllTtmlParser.Parse(xml);
        var line = Assert.Single(doc.Lines);
        Assert.Equal("Hello", line.Text);
        Assert.Equal("中文翻译", line.Translation);
    }

    [Fact]
    public void AttachTranslationsByTimestamp_PreventsDuplicateAssignmentAndStealingFromNextLine()
    {
        // Case 1: Single translation at 10.2s must NOT be duplicated onto both 10.0s and 10.8s lines.
        var closeLines = new[]
        {
            new LyricLineModel(10.0, "00:10", "First line"),
            new LyricLineModel(10.8, "00:10", "Second line")
        };
        var singleTrans = new[]
        {
            new LyricLineModel(10.2, "00:10", "第一句")
        };
        var nonDup = LyricsService.AttachTranslationsByTimestamp(closeLines, singleTrans);
        Assert.Equal("第一句", nonDup[0].Translation);
        Assert.Null(nonDup[1].Translation);

        // Case 2: Lookahead prevents line[0] at 10.0s from stealing translation at 11.2s belonging to line[1] at 11.2s.
        var lookaheadLines = new[]
        {
            new LyricLineModel(10.0, "00:10", "Intro line"),
            new LyricLineModel(11.2, "00:11", "Main line")
        };
        var nextLineTrans = new[]
        {
            new LyricLineModel(11.2, "00:11", "主句翻译")
        };
        var aligned = LyricsService.AttachTranslationsByTimestamp(lookaheadLines, nextLineTrans);
        Assert.Null(aligned[0].Translation);
        Assert.Equal("主句翻译", aligned[1].Translation);
    }

    [Fact]
    public async Task SameProvider_CompleteLrcBeatsTiny2LineWordPreviewAndQqPreservesShc6MetadataOverSmartbox()
    {
        // 1. Same-provider (NetEase) returns both a 2-line YRC preview and an 8-line complete LRC -> 8-line LRC wins!
        var fullLrc = string.Join('\n', Enumerable.Range(1, 8).Select(i => $"[00:{i * 5:00}.00]Complete NetEase line {i}"));
        var neHandler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "music.163.com" && uri.AbsolutePath == "/api/cloudsearch/pc")
            {
                return Task.FromResult(Json("""
                    {"code":200,"result":{"songs":[
                      {"id":101,"name":"Song","ar":[{"name":"Artist"}],"al":{"name":"Album"},"dt":120000},
                      {"id":102,"name":"Song","ar":[{"name":"Artist"}],"al":{"name":"Album"},"dt":120000}
                    ]}}
                    """));
            }

            if (uri.Host == "music.163.com" && uri.AbsolutePath == "/api/song/lyric/v1")
            {
                if (uri.Query.Contains("id=101", StringComparison.Ordinal))
                {
                    return Task.FromResult(Json("""{"code":200,"yrc":{"lyric":"[1000,1000](1000,1000,0)Tiny1\n[2000,1000](2000,1000,0)Tiny2"}}"""));
                }

                if (uri.Query.Contains("id=102", StringComparison.Ordinal))
                {
                    return Task.FromResult(Json(JsonSerializer.Serialize(new { code = 200, lrc = new { lyric = fullLrc } })));
                }
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var neDoc = await CreateService(neHandler, "same-prov-ne", AllDisabledSettings() with { NetEaseLyricsEnabled = true })
            .LoadLyricsDocumentAsync(CreateTrack("sp.flac"), forceOnline: true);
        Assert.Equal("netease", neDoc.Provider);
        Assert.Equal(8, neDoc.Lines.Count);

        // 2. QQ SearchQqCandidatesAsync preserves rich shc6 duration metadata over stripped smartbox_new for the same MID:
        //    shc6 reports interval=240 (outside ±12s of track 120s), whereas smartbox omits duration (0).
        //    Preserving shc6 ensures the mismatched 240s recording is rejected instead of falsely accepted via smartbox!
        var qqHandler = new DelegateHandler((req, _) =>
        {
            var uri = req.RequestUri!;
            if (uri.Host == "c.y.qq.com" && uri.AbsolutePath.Contains("smartbox", StringComparison.Ordinal))
            {
                return Task.FromResult(Json("""{"code":0,"data":{"song":{"itemlist":[{"id":"500","mid":"001DUP23456789","name":"Song","singer":"Artist"}]}}}"""));
            }

            if (uri.Host == "shc6.y.qq.com" && uri.AbsolutePath.Contains("client_search_cp", StringComparison.Ordinal))
            {
                return Task.FromResult(Json("""{"code":0,"data":{"song":{"list":[{"songid":500,"songmid":"001DUP23456789","songname":"Song","singer":[{"name":"Artist"}],"album":{"name":"Wrong Long Album"},"interval":240}]}}}"""));
            }

            if (uri.Host == "c.y.qq.com" && uri.AbsolutePath.Contains("fcg_query_lyric_new", StringComparison.Ordinal))
            {
                return Task.FromResult(Json("""{"retcode":0,"lyric":"[00:01.00]Should not be fetched for wrong duration"}"""));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var qqDoc = await CreateService(qqHandler, "qq-shc6-prio", AllDisabledSettings() with { QqLyricsEnabled = true })
            .LoadLyricsDocumentAsync(CreateTrack("qqdup.flac", durationSeconds: 120), forceOnline: true);
        Assert.True(qqDoc.IsEmpty);
    }

    #endregion

    #region Helpers

    private LyricsService CreateService(HttpMessageHandler handler, string folder, SettingsSnapshot? snapshot = null)
    {
        var settings = new FakeSettings(snapshot ?? DefaultSettings());
        return new LyricsService(settings, new HttpClient(handler), Path.Combine(_tempDir, folder))
        {
            SourceBudget = TimeSpan.FromSeconds(3),
            TranslationBackfillGrace = TimeSpan.FromMilliseconds(600)
        };
    }

    private static TrackModel CreateTrack(
        string path,
        bool isRemote = false,
        string title = "Song",
        string artist = "Artist",
        string album = "Album",
        double durationSeconds = 120) =>
        new(path, path, title, artist, album, "02:00", null, isRemote, isRemote ? "NetEase" : "Local", DurationSeconds: durationSeconds);

    private static SettingsSnapshot DefaultSettings() => new(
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
        new FlutterPreferencesMigrationResult(string.Empty, false, 0, DateTimeOffset.MinValue, new Dictionary<string, object?>()));

    private static SettingsSnapshot AllDisabledSettings() => DefaultSettings() with
    {
        AmllLyricsEnabled = false,
        LunaBeatLyricsEnabled = false,
        ZennmnLyricsEnabled = false,
        NetEaseLyricsEnabled = false,
        QqLyricsEnabled = false,
        KugouLyricsEnabled = false,
        LrcLibLyricsEnabled = false,
        GdStudioLyricsEnabled = false
    };

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage Text(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "text/plain")
    };

    private sealed class FakeSettings(SettingsSnapshot current) : ISettingsService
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

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    #endregion
}
