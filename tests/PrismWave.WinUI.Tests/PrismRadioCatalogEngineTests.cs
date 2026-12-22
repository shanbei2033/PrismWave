using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Hits;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class PrismRadioCatalogEngineTests
{
    private const string ExpectedCatalogSha256 =
        "1f7bd581c499c67cbb17b70887fadffcdf73cfb200da8a7f6a87ec3ad8de7b0d";
    private const string GoldenDate = "2026-12-21";
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

    // -------------------------------------------------------------------------
    // 1. Embedded Catalog Integrity & Mandatory Invariants (SPEC §2 & §5)
    // -------------------------------------------------------------------------

    [Fact]
    public void EmbeddedCatalog_MatchesCanonicalSha256AndEnforcesAllSchemaInvariants()
    {
        using var resourceStream = typeof(PrismRadioCatalogEngine).Assembly
            .GetManifestResourceStream(PrismRadioCatalogEngine.EmbeddedCatalogResourceName);
        Assert.NotNull(resourceStream);

        var bytes = PrismRadioCatalogEngine.LoadEmbeddedCatalogBytes();
        Assert.Equal(65_683, bytes.Length);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "Canonical radio-catalog-v1.json must be UTF-8 without BOM.");
        Assert.DoesNotContain((byte)'\r', bytes);

        var actualSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Assert.Equal(ExpectedCatalogSha256, actualSha256);

        var rawJson = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("audius", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", rawJson, StringComparison.OrdinalIgnoreCase);

        var engine = PrismRadioCatalogEngine.Parse(bytes);
        var catalog = engine.Catalog;

        Assert.Equal(1, catalog.SchemaVersion);
        Assert.Equal("prism-radio-v1", catalog.ScheduleAlgorithm);
        Assert.Equal("Asia/Shanghai", catalog.Timezone);
        Assert.Equal(206, catalog.Tracks.Count);

        Assert.Equal(
            ["curated-fm", "cpop-fm", "western-fm", "night-citypop-fm"],
            catalog.Channels.Select(c => c.Id).ToArray());
        Assert.True(catalog.Channels[0].UsesDayparts);
        Assert.All(catalog.Channels.Skip(1), c => Assert.False(c.UsesDayparts));

        // Unique lowercase ASCII slug IDs & real studio duration bounds.
        var slugPattern = new Regex("^[a-z0-9-]+$", RegexOptions.CultureInvariant);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var track in catalog.Tracks)
        {
            Assert.True(seenIds.Add(track.Id), $"Duplicate track ID '{track.Id}'.");
            Assert.Matches(slugPattern, track.Id);
            Assert.False(string.IsNullOrWhiteSpace(track.Title));
            Assert.False(string.IsNullOrWhiteSpace(track.Artist));
            Assert.InRange(track.DurationMs, 170_000L, 420_000L);
        }

        // Channel pool minimums (>= 50 per channel).
        foreach (var channel in catalog.Channels)
        {
            var poolCount = catalog.Tracks.Count(t => t.Channels.Contains(channel.Id, StringComparer.Ordinal));
            Assert.True(poolCount >= 50, $"Channel '{channel.Id}' has only {poolCount} tracks (minimum 50).");
        }

        // curated-fm daypart minimums (>= 30 per daypart).
        var curatedPool = catalog.Tracks
            .Where(t => t.Channels.Contains("curated-fm", StringComparer.Ordinal))
            .ToArray();
        foreach (var daypart in new[] { "morning", "afternoon", "evening", "latenight" })
        {
            var daypartCount = curatedPool.Count(t => t.Dayparts.Contains(daypart, StringComparer.Ordinal));
            Assert.True(daypartCount >= 30, $"curated-fm daypart '{daypart}' has only {daypartCount} tracks (minimum 30).");
        }
    }

    // -------------------------------------------------------------------------
    // 2. Golden Cross-Platform Vectors for 2026-12-21 (SPEC §5.1 & §5.2)
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("curated-fm", 0x3CDBB6DF07048C0DUL, 0xCA2795A48E2CBA56UL, 0xA41627672F43843BUL, 0xA4D6E250EFB51151UL, 339)]
    [InlineData("cpop-fm", 0x5086F05D7C359365UL, 0x96428A1394C55A2BUL, 0x586D7FA05161512EUL, 0x1F55E63B8A604A69UL, 329)]
    [InlineData("western-fm", 0xD544439962B28449UL, 0xCAE6EA898C1FA627UL, 0x6475DE094367DBC6UL, 0x51526E448EEAAE12UL, 351)]
    [InlineData("night-citypop-fm", 0x03B2486AD2E5742EUL, 0x2091E134EBCE752CUL, 0x62A5E1EEBD9FF255UL, 0xAFA89448D2C6A0F9UL, 337)]
    public void GoldenVectors_20261221_SeedsSplitMixSlotCountsAndZeroArtistViolations(
        string channelId,
        ulong expectedSeed,
        ulong expectedRng0,
        ulong expectedRng1,
        ulong expectedRng2,
        int expectedSlotCount)
    {
        var seedString = $"{channelId}:{GoldenDate}";
        var actualSeed = PrismRadioCatalogEngine.ComputeFnv1a64(seedString);
        Assert.Equal(expectedSeed, actualSeed);
        Assert.Equal(expectedSeed, PrismRadioCatalogEngine.Fnv1a64(seedString));

        var rng = new PrismRadioCatalogEngine.SplitMix64(actualSeed);
        Assert.Equal(expectedRng0, rng.NextUInt64());
        Assert.Equal(expectedRng1, rng.NextUInt64());
        Assert.Equal(expectedRng2, rng.NextUInt64());

        var engine = PrismRadioCatalogEngine.Default;
        var schedule = engine.GenerateSchedule(channelId, GoldenDate);
        Assert.Equal(expectedSlotCount, schedule.Count);

        var expectedDayStart = PrismRadioCatalogEngine.BeijingDayStartUtc(GoldenDate);
        var expectedDayEnd = expectedDayStart.AddHours(24);
        Assert.Equal(expectedDayStart, schedule[0].StartAt);
        Assert.Equal(expectedDayEnd, schedule[^1].EndAt);

        var recentArtists = new Queue<string>(4);
        string? lastCatalogTrackId = null;
        var artistViolations = 0;

        for (var i = 0; i < schedule.Count; i++)
        {
            var item = schedule[i];
            Assert.Equal(i + 1, item.Slot);
            if (i > 0)
            {
                Assert.Equal(schedule[i - 1].EndAt, item.StartAt);
            }

            Assert.True(item.EndAt > item.StartAt);
            Assert.Equal(PrismRadioCatalogEngine.ProviderId, item.Track.Provider);
            Assert.StartsWith($"online://radio/{channelId}/", item.Track.Path, StringComparison.Ordinal);
            Assert.Equal(item.Track.Path, item.Track.PlaybackUrl);
            Assert.Null(item.Track.OnlineProviderTrackId);
            Assert.True(item.Track.DurationSeconds >= 180d);

            var catalogTrackId = ExtractCatalogTrackId(item.StationTrackId, channelId, GoldenDate, item.Slot);
            Assert.Equal($"online://radio/{channelId}/{catalogTrackId}", item.Track.Path);
            Assert.NotEqual(lastCatalogTrackId, catalogTrackId);

            var normalizedArtist = item.Track.Artist.Trim().ToLowerInvariant();
            if (recentArtists.Contains(normalizedArtist, StringComparer.Ordinal))
            {
                artistViolations++;
            }

            recentArtists.Enqueue(normalizedArtist);
            if (recentArtists.Count > PrismRadioCatalogEngine.ArtistSpacingWindow)
            {
                recentArtists.Dequeue();
            }

            lastCatalogTrackId = catalogTrackId;
        }

        Assert.Equal(0, artistViolations);
    }

    [Fact]
    public void GoldenVectors_20261221_FirstFiveSlotsAndCuratedDaypartBoundariesMatchBitExact()
    {
        var engine = PrismRadioCatalogEngine.Default;

        AssertFirstFiveSlots(engine, "curated-fm",
        [
            new(1, "00:00:00", "latenight", "cpop-eason-tuofeilun", "陀飞轮", "陈奕迅", 276),
            new(2, "00:04:36", "latenight", "cpop-jjlin-tashuo", "她说", "林俊杰", 320),
            new(3, "00:09:56", "latenight", "cpop-davidtao-liusha", "流沙", "陶喆", 242),
            new(4, "00:13:58", "latenight", "west-cas-apocalypse", "Apocalypse", "Cigarettes After Sex", 290),
            new(5, "00:18:48", "latenight", "night-utada-first-love", "First Love", "宇多田ヒカル", 257)
        ]);

        // Verify curated-fm daypart first slots from SPEC §5.2.
        var curated = engine.GenerateSchedule("curated-fm", GoldenDate);
        AssertSlot(curated[81], "curated-fm", 82, "06:01:44", "morning", "west-bruno-locked-out-of-heaven");
        AssertSlot(curated[162], "curated-fm", 163, "11:30:28", "afternoon", "cpop-jay-feng");
        AssertSlot(curated[257], "curated-fm", 258, "18:02:29", "evening", "night-anri-remember-summer-days");
        AssertSlot(curated[318], "curated-fm", 319, "22:33:09", "latenight", "west-bruno-leave-the-door-open");

        AssertFirstFiveSlots(engine, "cpop-fm",
        [
            new(1, "00:00:00", "all-day", "cpop-stefanie-yujian", "遇见", "孙燕姿", 211),
            new(2, "00:03:31", "all-day", "cpop-faye-congcongnanian", "匆匆那年", "王菲", 241),
            new(3, "00:07:32", "all-day", "cpop-jjlin-jiangnan", "江南", "林俊杰", 268),
            new(4, "00:12:00", "all-day", "cpop-jacky-wenbie", "吻别", "张学友", 306),
            new(5, "00:17:06", "all-day", "cpop-khalil-sanrenyou", "三人游", "方大同", 251)
        ]);

        AssertFirstFiveSlots(engine, "western-fm",
        [
            new(1, "00:00:00", "all-day", "west-daftpunk-instant-crush", "Instant Crush", "Daft Punk", 337),
            new(2, "00:05:37", "all-day", "west-wham-last-christmas", "Last Christmas", "Wham!", 262),
            new(3, "00:09:59", "all-day", "west-harrystyles-watermelon-sugar", "Watermelon Sugar", "Harry Styles", 180),
            new(4, "00:12:59", "all-day", "west-billie-bad-guy", "bad guy", "Billie Eilish", 194),
            new(5, "00:16:13", "all-day", "west-adele-easy-on-me", "Easy On Me", "Adele", 224)
        ]);

        AssertFirstFiveSlots(engine, "night-citypop-fm",
        [
            new(1, "00:00:00", "all-day", "night-sza-good-days", "Good Days", "SZA", 279),
            new(2, "00:04:39", "all-day", "night-nujabes-aruarian-dance", "Aruarian Dance", "Nujabes", 250),
            new(3, "00:08:49", "all-day", "night-yoasobi-idol", "アイドル", "YOASOBI", 213),
            new(4, "00:12:22", "all-day", "night-lamp-yume-utsutsu", "ゆめうつつ", "Lamp", 340),
            new(5, "00:18:02", "all-day", "night-anri-shyness-boy", "Shyness Boy", "杏里", 196)
        ]);
    }

    [Theory]
    [InlineData(0, "latenight")]
    [InlineData(359, "latenight")]
    [InlineData(360, "morning")]
    [InlineData(689, "morning")]
    [InlineData(690, "afternoon")]
    [InlineData(1079, "afternoon")]
    [InlineData(1080, "evening")]
    [InlineData(1349, "evening")]
    [InlineData(1350, "latenight")]
    [InlineData(1439, "latenight")]
    public void ResolveDaypartKey_MatchesExactBeijingMinuteBoundaries(int minuteOfDay, string expectedDaypart)
    {
        Assert.Equal(expectedDaypart, PrismRadioCatalogEngine.ResolveDaypartKey(minuteOfDay));
        Assert.Equal(expectedDaypart, PrismRadioCatalogEngine.DaypartForBeijingMinute(minuteOfDay));
    }

    [Fact]
    public void CreateSnapshot_PopulatesNextDayFirstSlotAtMidnightBoundary()
    {
        var engine = PrismRadioCatalogEngine.Default;
        var lastSlotMomentUtc = new DateTimeOffset(2026, 12, 21, 23, 59, 30, BeijingOffset).ToUniversalTime();

        var snapshot = engine.CreateSnapshot("curated-fm", lastSlotMomentUtc, "zh-CN");
        var tomorrowFirst = engine.GenerateSchedule("curated-fm", "2026-12-22")[0];

        Assert.Equal(HitsStatusKind.Ready, snapshot.Status);
        Assert.Equal(GoldenDate, snapshot.EditionDate);
        Assert.Equal("curated-fm", snapshot.ChannelId);
        Assert.Equal("latenight", snapshot.DaypartKey);
        Assert.Equal(339, snapshot.CurrentTrack!.Slot);
        Assert.NotNull(snapshot.NextTrack);
        Assert.Equal(tomorrowFirst.StationTrackId, snapshot.NextTrack!.StationTrackId);
    }

    // -------------------------------------------------------------------------
    // 3. HitsService 4-Channel Switching & RadioChannelId Persistence
    // -------------------------------------------------------------------------

    [Fact]
    public async Task HitsService_SwitchesAllFourChannelsAndPersistsRadioChannelId()
    {
        var settings = new InMemorySettingsService("zh-CN", radioChannelId: "night-citypop-fm");
        var service = new HitsService(settings, PrismRadioCatalogEngine.Default);
        var stateEvents = 0;
        service.StateChanged += (_, _) => stateEvents++;

        Assert.Equal(4, service.Channels.Count);
        Assert.Equal("night-citypop-fm", service.CurrentChannelId);

        var fixedMomentUtc = new DateTimeOffset(2026, 12, 21, 14, 0, 0, BeijingOffset).ToUniversalTime();
        await service.RefreshAsync(fixedMomentUtc);

        Assert.Equal(HitsStatusKind.Ready, service.Current.Status);
        Assert.Equal("night-citypop-fm", service.Current.ChannelId);
        Assert.Equal("深夜微醺 FM", service.Current.ChannelName);
        Assert.Null(service.Current.DaypartKey);
        Assert.Equal(337, service.Current.Tracks.Count);
        Assert.Equal(0, settings.SaveCount);

        foreach (var (channelId, expectedName, expectedSlots, expectedDaypart) in new (string, string, int, string?)[]
        {
            ("curated-fm", "精选综合 FM", 339, "afternoon"),
            ("cpop-fm", "华语金曲 FM", 329, null),
            ("western-fm", "欧美流行 FM", 351, null),
            ("night-citypop-fm", "深夜微醺 FM", 337, null)
        })
        {
            var previousEvents = stateEvents;
            var snapshot = await service.SelectChannelAsync(channelId, fixedMomentUtc);

            Assert.Equal(channelId, service.CurrentChannelId);
            Assert.Equal(channelId, snapshot.ChannelId);
            Assert.Equal(expectedName, snapshot.ChannelName);
            Assert.Equal(expectedSlots, snapshot.Tracks.Count);
            Assert.Equal(expectedDaypart, snapshot.DaypartKey);
            Assert.Equal(channelId, settings.Current.RadioChannelId);
            Assert.True(stateEvents > previousEvents);
        }

        Assert.Equal(4, settings.SaveCount);

        // Selecting an unknown channel falls back gracefully to curated-fm.
        var fallbackSnapshot = await service.SelectChannelAsync("non-existent-channel", fixedMomentUtc);
        Assert.Equal("curated-fm", service.CurrentChannelId);
        Assert.Equal("curated-fm", fallbackSnapshot.ChannelId);
        Assert.Equal("curated-fm", settings.Current.RadioChannelId);
    }

    [Fact]
    public async Task SettingsService_LegacyJsonWithoutRadioChannelIdDefaultsCleanlyAndPersistsSelection()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"PrismWave.RadioSettings.{Guid.NewGuid():N}");
        var settingsPath = Path.Combine(tempDir, "settings.json");
        Directory.CreateDirectory(tempDir);
        try
        {
            const string legacyJson = """
                {
                  "language": "zh-CN",
                  "experimentalFeaturesEnabled": false,
                  "onlineModeEnabled": true,
                  "audioOutputMode": "wasapi_shared",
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
                    "migratedAt": "2026-01-01T00:00:00Z",
                    "values": {}
                  }
                }
                """;
            await File.WriteAllTextAsync(settingsPath, legacyJson);

            var service = new SettingsService(new FlutterPreferencesMigrationService(), settingsPath);
            Assert.Empty(Directory.GetFiles(tempDir, "settings.json.corrupt.*"));
            Assert.Equal("curated-fm", service.Current.RadioChannelId);

            await service.SaveAsync(service.Current with { RadioChannelId = "western-fm" });

            var reloaded = new SettingsService(new FlutterPreferencesMigrationService(), settingsPath);
            Assert.Equal("western-fm", reloaded.Current.RadioChannelId);
            Assert.Empty(Directory.GetFiles(tempDir, "settings.json.corrupt.*"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    // -------------------------------------------------------------------------
    // 4. HitsStatusViewModel: PRISM-FM China-First, Auto-Skip (<=6), Channel Switch,
    //    Next 1-2 Pre-Resolve into OnlineAudioCache & HD Cover Backfill
    // -------------------------------------------------------------------------

    [Fact]
    public async Task HitsStatusViewModel_PrismFm_ResolvesViaChinaSuiteAndNeverQueriesAudius()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 21, 14, 1, 30, BeijingOffset).ToUniversalTime());
        var settings = new InMemorySettingsService("zh-CN", radioChannelId: "curated-fm");
        var hits = new ClockBoundHitsService(PrismRadioCatalogEngine.Default, settings, clock);
        await hits.RefreshAsync();

        var session = new RecordingHitsPlaybackSession();
        var providers = new RecordingChinaRadioProviders(includeAudiusInSearchProviders: true);
        var vm = new HitsStatusViewModel(
            hits,
            session,
            providers,
            audioCache: null,
            audiusCooldown: null,
            timeProvider: clock,
            coverService: null,
            libraryService: null,
            settingsService: settings);

        await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
        await session.WaitForPlayCountAsync(1, TimeSpan.FromSeconds(3));

        var played = Assert.Single(session.PlayedTracks);
        Assert.Equal(hits.Current.CurrentTrack!.Track.Id, played.Id);
        Assert.Equal("qq", played.Provider);
        Assert.StartsWith("https://cn-stream.test/qq/", played.PlaybackUrl, StringComparison.Ordinal);
        Assert.DoesNotContain("audius", providers.QueriedProviders, StringComparer.OrdinalIgnoreCase);
        Assert.All(providers.QueriedProviders, p =>
            Assert.Contains(p, new[] { "netease", "qq", "kuwo", "kugou", "migu" }, StringComparer.OrdinalIgnoreCase));
        Assert.False(vm.HasSessionError);
        Assert.True(vm.IsLivePlaying);
        Assert.True(vm.HasDaypart);
        Assert.Equal("午后时光", vm.DaypartLabel);
        Assert.Equal(20, vm.UpcomingTracks.Count);
        Assert.DoesNotContain(vm.UpcomingTracks, u => u.TrackId == vm.CurrentTrack!.Track.Id);

        vm.EndHitsSessionCommand.Execute(null);
    }

    [Fact]
    public async Task HitsStatusViewModel_PrismFm_LocksToStrictLiveSlotOnFailureAndSupportsRetryAndNaturalRollover()
    {
        var startUtc = new DateTimeOffset(2026, 12, 21, 6, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock(startUtc.AddSeconds(30));

        var schedule = CreateSyntheticPrismSchedule(startUtc, count: 4, slotDurationSeconds: 200);
        var hits = new MutableHitsService(CreateSnapshot(schedule, currentIndex: 0, clock.GetUtcNow()));
        var session = new RecordingHitsPlaybackSession();
        var providers = new ToggleableSelectiveRadioProviders();
        var settings = new InMemorySettingsService("zh-CN");
        var vm = new HitsStatusViewModel(
            hits,
            session,
            providers,
            timeProvider: clock,
            settingsService: settings);

        var errorTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(HitsStatusViewModel.HasSessionError) && vm.HasSessionError)
            {
                errorTcs.TrySetResult();
            }
        };

        // 1. Unplayable live slot stays strictly locked to slot 1 (ZERO auto-skip) and exposes localized SessionError + Retry.
        await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
        await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(40);

        Assert.Equal(schedule[0].Track.Id, vm.CurrentTrack!.Track.Id);
        Assert.Equal(0, vm.ConsecutiveAutoSkipCount);
        Assert.Equal(0, HitsStatusViewModel.MaxConsecutiveAutoSkips);
        Assert.True(vm.HasSessionError);
        Assert.Equal("当前曲目暂无可用音源", vm.SessionError);
        Assert.True(vm.CanRetryCurrentTrack);
        Assert.False(vm.IsLivePlaying);
        Assert.False(vm.ShowLiveDot);
        Assert.Empty(session.PlayedTracks);
        Assert.Equal([schedule[0].Track.Id], providers.RequestedTrackIds.Distinct().ToArray());

        // Switching language updates localized no-source message immediately.
        await settings.SaveAsync(settings.Current with { Language = "en-US" });
        Assert.Equal("No playable source available for this track", vm.SessionError);
        await settings.SaveAsync(settings.Current with { Language = "zh-CN" });
        Assert.Equal("当前曲目暂无可用音源", vm.SessionError);

        // 2. RetryCurrentTrackCommand retries the locked current slot and resumes playback once source is available.
        providers.AllowTrack(schedule[0].Track.Id);
        vm.RetryCurrentTrackCommand.Execute(null);
        await session.WaitForPlayCountAsync(1, TimeSpan.FromSeconds(3));

        Assert.Equal(schedule[0].Track.Id, vm.CurrentTrack!.Track.Id);
        Assert.Equal(schedule[0].Track.Id, session.PlayedTracks[0].Id);
        Assert.False(vm.HasSessionError);
        Assert.True(vm.IsLivePlaying);

        // 3. Natural slot rollover clears error on a failed slot and advances cleanly to the next live slot.
        providers.DisallowAll();
        providers.AllowTrack(schedule[2].Track.Id);
        clock.Set(schedule[1].StartAt.AddSeconds(5));
        var slot2ErrorTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(HitsStatusViewModel.HasSessionError) && vm.HasSessionError)
            {
                slot2ErrorTcs.TrySetResult();
            }
        };
        hits.Publish(CreateSnapshot(schedule, currentIndex: 1, clock.GetUtcNow()));
        await slot2ErrorTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(schedule[1].Track.Id, vm.CurrentTrack!.Track.Id);
        Assert.True(vm.HasSessionError);

        clock.Set(schedule[2].StartAt.AddSeconds(2));
        hits.Publish(CreateSnapshot(schedule, currentIndex: 2, clock.GetUtcNow()));
        await session.WaitForPlayCountAsync(2, TimeSpan.FromSeconds(3));

        Assert.Equal(schedule[2].Track.Id, vm.CurrentTrack!.Track.Id);
        Assert.Equal(schedule[2].Track.Id, session.PlayedTracks[1].Id);
        Assert.False(vm.HasSessionError);
        Assert.True(vm.IsLivePlaying);

        vm.EndHitsSessionCommand.Execute(null);
    }

    [Theory]
    [InlineData("Bohemian Rhapsody", "Queen", "Bohemian Rhapsody (Remastered 2011)", "Queen", true)]
    [InlineData("Bohemian Rhapsody", "Queen", "Bohemian Rhapsody - 2026 Remaster", "Queen", true)]
    [InlineData("Blinding Lights", "The Weeknd", "Blinding Lights (Deluxe Edition)", "The Weeknd", true)]
    [InlineData("Blinding Lights", "The Weeknd", "Blinding Lights (Explicit)", "The Weeknd", true)]
    [InlineData("Blinding Lights", "The Weeknd", "Blinding Lights (Radio Edit)", "The Weeknd", true)]
    [InlineData("K歌之王", "陈奕迅", "K歌之王 (重制版)", "陈奕迅", true)]
    [InlineData("Clean", "Taylor Swift", "Clean (Taylor's Version)", "Taylor Swift", true)]
    [InlineData("Clean", "Taylor Swift", "Clean (Deluxe)", "Taylor Swift", true)]
    [InlineData("Clean", "Taylor Swift", "Clean (Acoustic)", "Taylor Swift", false)]
    [InlineData("Clean", "Taylor Swift", "Clean (Cover)", "Taylor Swift", false)]
    [InlineData("Blinding Lights", "The Weeknd", "Blinding Lights (Live)", "The Weeknd", false)]
    [InlineData("Blinding Lights", "The Weeknd", "Blinding Lights (Remix)", "The Weeknd", false)]
    [InlineData("Blinding Lights", "The Weeknd", "Blinding Lights (Instrumental)", "The Weeknd", false)]
    [InlineData("K歌之王", "陈奕迅", "K歌之王 (DJ版)", "陈奕迅", false)]
    [InlineData("K歌之王", "陈奕迅", "K歌之王 (伴奏)", "陈奕迅", false)]
    [InlineData("K歌之王", "陈奕迅", "K歌之王 (现场版)", "陈奕迅", false)]
    public void HitsStatusViewModel_ChinaCandidateMatching_AllowsHarmlessEditionSuffixesAndRejectsAlternateMixes(
        string reqTitle,
        string reqArtist,
        string candTitle,
        string candArtist,
        bool expectedCompatible)
    {
        // Harmless suffix stripping must never erase a real song title like "Clean".
        Assert.Equal("Clean", HitsStatusViewModel.StripHarmlessEditionSuffixes("Clean"));

        var requested = new TrackModel(
            "req-1",
            "online://radio/curated-fm/test",
            reqTitle,
            reqArtist,
            "Studio Album",
            "03:30",
            null,
            IsRemote: true,
            Provider: PrismRadioCatalogEngine.ProviderId,
            DurationSeconds: 210);
        var candidate = new OnlineProviderTrackModel(
            "qq",
            "qq-1",
            candTitle,
            candArtist,
            "Studio Album (Deluxe Edition)",
            212);

        Assert.Equal(expectedCompatible, HitsStatusViewModel.IsCompatibleChinaCandidate(requested, candidate));
    }

    [Fact]
    public void HitsStatusViewModel_Placeholder210sLiveTrackDurationRelaxationPreservesClassicStrictWindow()
    {
        var livePlaceholder = new TrackModel(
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

        Assert.True(HitsStatusViewModel.IsCompatibleChinaCandidate(
            livePlaceholder,
            new OnlineProviderTrackModel("netease", "ok-172", "I'm gonna TOESA", "SOYEON", "What a Wonderful Life", 172)));
        Assert.True(HitsStatusViewModel.IsCompatibleChinaCandidate(
            livePlaceholder,
            new OnlineProviderTrackModel("netease", "ok-75", "I'm gonna TOESA", "SOYEON", "What a Wonderful Life", 75)));
        Assert.True(HitsStatusViewModel.IsCompatibleChinaCandidate(
            livePlaceholder,
            new OnlineProviderTrackModel("netease", "ok-600", "I'm gonna TOESA", "SOYEON", "What a Wonderful Life", 600)));

        // Short 30s/60s trial previews and >600s mixes must still be strictly rejected.
        Assert.False(HitsStatusViewModel.IsCompatibleChinaCandidate(
            livePlaceholder,
            new OnlineProviderTrackModel("netease", "trial-30", "I'm gonna TOESA", "SOYEON", "What a Wonderful Life", 30)));
        Assert.False(HitsStatusViewModel.IsCompatibleChinaCandidate(
            livePlaceholder,
            new OnlineProviderTrackModel("netease", "trial-60", "I'm gonna TOESA", "SOYEON", "What a Wonderful Life", 60)));
        Assert.False(HitsStatusViewModel.IsCompatibleChinaCandidate(
            livePlaceholder,
            new OnlineProviderTrackModel("netease", "too-long", "I'm gonna TOESA", "SOYEON", "What a Wonderful Life", 601)));

        // Classic curated non-live track with genuine 210s duration strictly retains ±12s tolerance.
        var classicCurated = new TrackModel(
            "cpop-fish-ningxia",
            "online://radio/cpop-fm/cpop-fish-ningxia",
            "宁夏",
            "梁静茹",
            "燕尾蝶",
            "03:30",
            null,
            IsRemote: true,
            Provider: PrismRadioCatalogEngine.ProviderId,
            DurationSeconds: 210);

        Assert.True(HitsStatusViewModel.IsCompatibleChinaCandidate(
            classicCurated,
            new OnlineProviderTrackModel("qq", "ok-198", "宁夏", "梁静茹", "燕尾蝶", 198)));
        Assert.True(HitsStatusViewModel.IsCompatibleChinaCandidate(
            classicCurated,
            new OnlineProviderTrackModel("qq", "ok-222", "宁夏", "梁静茹", "燕尾蝶", 222)));
        Assert.False(HitsStatusViewModel.IsCompatibleChinaCandidate(
            classicCurated,
            new OnlineProviderTrackModel("qq", "reject-172", "宁夏", "梁静茹", "燕尾蝶", 172)));
        Assert.False(HitsStatusViewModel.IsCompatibleChinaCandidate(
            classicCurated,
            new OnlineProviderTrackModel("qq", "reject-223", "宁夏", "梁静茹", "燕尾蝶", 223)));
    }

    [Fact]
    public async Task HitsStatusViewModel_Stage3AlbumAliasSearchAndCurlyQuoteFeatResolution_ResolvesOfficialAndRejectsPianoCover()
    {
        var liveTrack = new TrackModel(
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

        // Cross-language ArtistAliases + curly quote + (feat. ...) match cleanly while piano covers are rejected.
        Assert.True(HitsStatusViewModel.IsCompatibleChinaCandidate(
            liveTrack,
            new OnlineProviderTrackModel(
                "netease",
                "direct-alias",
                "I'm gonna TOESA",
                "田小娟",
                "끝내주는 인생",
                172,
                ArtistAliases: ["전소연(SOYEON)"],
                AlbumAliases: ["What a Wonderful Life"])));
        Assert.False(HitsStatusViewModel.IsCompatibleChinaCandidate(
            liveTrack,
            new OnlineProviderTrackModel(
                "netease",
                "piano-cover-1",
                "I'm gonna TOESA (Piano Version)",
                "SOYEON",
                "What a Wonderful Life",
                180)));
        Assert.False(HitsStatusViewModel.IsCompatibleChinaCandidate(
            liveTrack,
            new OnlineProviderTrackModel(
                "netease",
                "piano-cover-2",
                "I'm gonna TOESA",
                "Shin Giwon Piano",
                "What a Wonderful Life",
                180)));

        // End-to-end Stage 3 album+artist fallback when Stage 1 & 2 return only a piano cover trap.
        var startUtc = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock(startUtc.AddSeconds(15));
        var item = new HitsScheduleItemModel(0, liveTrack.Id, "18:00", startUtc, startUtc.AddSeconds(210), liveTrack);
        var snapshot = CreateSnapshot([item], currentIndex: 0, clock.GetUtcNow());
        var hits = new MutableHitsService(snapshot);
        var session = new RecordingHitsPlaybackSession();
        var provider = new Stage3SoyeonAliasProvider();
        var vm = new HitsStatusViewModel(
            hits,
            session,
            providers: provider,
            timeProvider: clock,
            uiDispatcher: new CountingInlineUiDispatcher());

        await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
        await session.WaitForPlayCountAsync(1, TimeSpan.FromSeconds(4));

        Assert.Single(session.PlayedTracks);
        Assert.Equal("https://cn-stream.test/netease/official-soyeon.mp3", session.PlayedTracks[0].PlaybackUrl);
        Assert.DoesNotContain("piano-trap", provider.ResolvedIds);
        Assert.Contains("official-soyeon", provider.ResolvedIds);
        Assert.All(provider.Queries, q => Assert.DoesNotContain("\u2019", q, StringComparison.Ordinal));
        Assert.Contains(provider.Queries, q => q.Equals("What a Wonderful Life SOYEON", StringComparison.OrdinalIgnoreCase));

        vm.EndHitsSessionCommand.Execute(null);
    }

    [Fact]
    public async Task HitsStatusViewModel_AudioQualityBadge_UpdatesLiveAndHidesOnErrorOrSessionEnd()
    {
        var startUtc = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock(startUtc.AddSeconds(20));
        var schedule = CreateSyntheticPrismSchedule(startUtc, count: 3, slotDurationSeconds: 200);
        var hits = new MutableHitsService(CreateSnapshot(schedule, currentIndex: 0, clock.GetUtcNow()));
        var playback = new QualityAwareHitsPlaybackSession();
        var settings = new InMemorySettingsService("zh-CN");
        var vm = new HitsStatusViewModel(
            hits,
            playback,
            providers: null,
            timeProvider: clock,
            settingsService: settings);

        Assert.False(vm.HasAudioQualityBadge);

        await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
        playback.SetAudioQuality(new AudioStreamQualityInfo(
            CodecName: "flac",
            CodecDescription: "FLAC",
            BitrateKbps: 2845,
            SampleRateHz: 96000,
            BitDepth: 24,
            Channels: 2,
            ChannelLayout: "stereo",
            IsDolbyAtmos: false,
            IsLossless: true,
            IsDsd: false));

        Assert.True(vm.HasAudioQualityBadge);
        Assert.Equal("Hi-Res 无损", vm.AudioQualityBadgeLabel);
        Assert.Contains("24-bit / 96 kHz", vm.AudioQualityDetailText, StringComparison.Ordinal);
        Assert.Contains("2845 kbps", vm.AudioQualityDetailText, StringComparison.Ordinal);
        Assert.Equal("lossless", vm.AudioQualityIconKind);

        playback.SetAudioQuality(new AudioStreamQualityInfo(
            CodecName: "flac",
            CodecDescription: "FLAC",
            BitrateKbps: 938,
            SampleRateHz: 44100,
            BitDepth: 16,
            Channels: 2,
            ChannelLayout: "stereo",
            IsDolbyAtmos: false,
            IsLossless: true,
            IsDsd: false));

        Assert.True(vm.HasAudioQualityBadge);
        Assert.Equal("无损", vm.AudioQualityBadgeLabel);
        Assert.Contains("16-bit / 44.1 kHz", vm.AudioQualityDetailText, StringComparison.Ordinal);

        // Ending the session hides the badge cleanly.
        vm.EndHitsSessionCommand.Execute(null);
        Assert.False(vm.HasAudioQualityBadge);
        Assert.Equal(string.Empty, vm.AudioQualityBadgeLabel);
    }

    [Fact]
    public async Task HitsStatusViewModel_CoverBatching_RunsConcurrentlyAndRetriesAfterCooldownOrManualRetry()
    {
        var startUtc = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock(startUtc.AddSeconds(15));
        var schedule = CreateSyntheticPrismSchedule(startUtc, count: 6, slotDurationSeconds: 200);
        var hits = new MutableHitsService(CreateSnapshot(schedule, currentIndex: 0, clock.GetUtcNow()));
        var session = new RecordingHitsPlaybackSession();
        var coverService = new FlakyParallelCoverService();
        var settings = new InMemorySettingsService("zh-CN");

        // Initial construction runs cover wave: slot 1 misses (null), slots 2..6 run in parallel and succeed.
        var vm = new HitsStatusViewModel(
            hits,
            session,
            providers: null,
            timeProvider: clock,
            coverService: coverService,
            settingsService: settings);

        await WaitUntilAsync(
            () => coverService.GetCallCount(schedule[0].Track.Id) >= 1
                && !string.IsNullOrWhiteSpace(vm.UpcomingTracks[0].CoverPath)
                && !string.IsNullOrWhiteSpace(vm.UpcomingTracks[1].CoverPath)
                && !string.IsNullOrWhiteSpace(vm.UpcomingTracks[2].CoverPath),
            TimeSpan.FromSeconds(3));

        // Parallel wave must execute multiple cover lookups concurrently (> 1 in flight at peak).
        Assert.True(coverService.MaxObservedConcurrency >= 2,
            $"Expected parallel cover wave concurrency >= 2, observed {coverService.MaxObservedConcurrency}");
        Assert.Null(vm.CurrentCoverPath);
        Assert.Equal(1, coverService.GetCallCount(schedule[0].Track.Id));

        // During 20s miss cooldown, ticking does NOT hammer cover service for the failed slot.
        clock.Advance(TimeSpan.FromSeconds(5));
        vm.Tick();
        await Task.Delay(30);
        Assert.Equal(1, coverService.GetCallCount(schedule[0].Track.Id));

        // Once cover service recovers and either cooldown expires (>20s) or RetryCurrentTrack runs, cover resolves & upgrades to 1200x1200bb.
        coverService.FailFirstSlot = false;
        await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
        vm.RetryCurrentTrackCommand.Execute(null);

        await WaitUntilAsync(
            () => !string.IsNullOrWhiteSpace(vm.CurrentCoverPath),
            TimeSpan.FromSeconds(3));

        Assert.Contains("1200x1200bb.jpg", vm.CurrentCoverPath!, StringComparison.Ordinal);
        Assert.True(coverService.GetCallCount(schedule[0].Track.Id) >= 2);

        vm.EndHitsSessionCommand.Execute(null);
    }

    [Fact]
    public async Task HitsStatusViewModel_SelectChannel_RecalculatesScheduleAndSwitchesPlaybackImmediately()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 21, 14, 1, 0, BeijingOffset).ToUniversalTime());
        var settings = new InMemorySettingsService("zh-CN", radioChannelId: "curated-fm");
        var hits = new ClockBoundHitsService(PrismRadioCatalogEngine.Default, settings, clock);
        await hits.RefreshAsync();

        var session = new RecordingHitsPlaybackSession();
        var providers = new RecordingChinaRadioProviders();
        var library = new InMemoryFavoriteLibraryService();
        var vm = new HitsStatusViewModel(
            hits,
            session,
            providers,
            timeProvider: clock,
            libraryService: library,
            settingsService: settings);

        await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
        await session.WaitForPlayCountAsync(1, TimeSpan.FromSeconds(3));

        var initialTrackId = vm.CurrentTrack!.Track.Id;
        Assert.Equal("curated-fm", vm.SelectedChannelId);
        Assert.Equal(4, vm.Channels.Count);
        Assert.Equal("curated-fm", vm.Channels.Single(c => c.IsSelected).Id);
        Assert.True(vm.HasDaypart);

        // Toggle favorite on current radio track.
        Assert.False(vm.IsCurrentTrackFavorite);
        await vm.ToggleCurrentFavoriteCommand.ExecuteAsync(null);
        Assert.True(vm.IsCurrentTrackFavorite);
        Assert.Single(library.Favorites);

        // Switch channel to cpop-fm: schedule recalculates and playback switches immediately.
        await vm.SelectChannelCommand.ExecuteAsync("cpop-fm");
        await session.WaitForPlayCountAsync(2, TimeSpan.FromSeconds(3));

        Assert.Equal("cpop-fm", vm.SelectedChannelId);
        Assert.Equal("华语金曲 FM", vm.ChannelName);
        Assert.False(vm.HasDaypart);
        Assert.Equal(string.Empty, vm.DaypartLabel);
        Assert.Equal("cpop-fm", vm.Channels.Single(c => c.IsSelected).Id);
        Assert.Equal("cpop-fm", settings.Current.RadioChannelId);
        Assert.NotEqual(initialTrackId, vm.CurrentTrack!.Track.Id);
        Assert.StartsWith("cpop-fm:2026-12-21:", vm.CurrentTrack.StationTrackId, StringComparison.Ordinal);
        Assert.Equal(vm.CurrentTrack.Track.Id, session.PlayedTracks[^1].Id);
        Assert.All(vm.UpcomingTracks, upcoming =>
            Assert.StartsWith("cpop-fm:2026-12-21:", upcoming.TrackId, StringComparison.Ordinal));

        // Verify Volume & VolumeGlyph updates cleanly on the radio ViewModel.
        vm.SetVolume(0);
        Assert.Equal("\uE74F", vm.VolumeGlyph);
        vm.SetVolume(0.25);
        Assert.Equal("\uE993", vm.VolumeGlyph);
        vm.SetVolume(0.55);
        Assert.Equal("\uE994", vm.VolumeGlyph);
        vm.SetVolume(0.90);
        Assert.Equal("\uE995", vm.VolumeGlyph);

        vm.EndHitsSessionCommand.Execute(null);
    }

    [Fact]
    public async Task HitsStatusViewModel_InitializeAsync_UpdatesImmediatelyAcrossDifferentUiSynchronizationContextsAndDispatcher()
    {
        var startUtc = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock(startUtc.AddSeconds(25));
        var schedule = CreateSyntheticPrismSchedule(startUtc, count: 3, slotDurationSeconds: 200);
        var readySnapshot = CreateSnapshot(schedule, currentIndex: 0, clock.GetUtcNow());

        var previousContext = SynchronizationContext.Current;
        try
        {
            // Sub-case A: Reproduces Avalonia 11 using distinct AvaloniaSynchronizationContext instances across frames.
            // Neither deferred Post queue is ever pumped; InitializeAsync must still leave IsAvailable & CurrentTrack ready immediately.
            var ctorAvaloniaCtx = new FakeAvaloniaSynchronizationContext();
            var initAvaloniaCtx = new FakeAvaloniaSynchronizationContext();
            var hitsWithoutDispatcher = new RefreshPublishesSnapshotHitsService(readySnapshot);
            var sessionA = new RecordingHitsPlaybackSession();

            SynchronizationContext.SetSynchronizationContext(ctorAvaloniaCtx);
            var vmA = new HitsStatusViewModel(hitsWithoutDispatcher, sessionA, timeProvider: clock);
            Assert.False(vmA.IsAvailable);
            Assert.Null(vmA.CurrentTrack);

            SynchronizationContext.SetSynchronizationContext(initAvaloniaCtx);
            await vmA.InitializeAsync();

            Assert.True(vmA.IsAvailable);
            Assert.NotNull(vmA.CurrentTrack);
            Assert.Equal(schedule[0].Track.Id, vmA.CurrentTrack!.Track.Id);
            Assert.Equal(0, ctorAvaloniaCtx.PostedCount);
            Assert.Equal(0, initAvaloniaCtx.PostedCount);

            // Sub-case B: Explicit IUiDispatcher with HasThreadAccess == true runs synchronously inline even across differing SyncContexts.
            var dispatcher = new CountingInlineUiDispatcher();
            var hitsWithDispatcher = new RefreshPublishesSnapshotHitsService(readySnapshot);
            var sessionB = new RecordingHitsPlaybackSession();

            SynchronizationContext.SetSynchronizationContext(ctorAvaloniaCtx);
            var vmB = new HitsStatusViewModel(hitsWithDispatcher, sessionB, timeProvider: clock, uiDispatcher: dispatcher);
            Assert.False(vmB.IsAvailable);

            SynchronizationContext.SetSynchronizationContext(initAvaloniaCtx);
            await vmB.InitializeAsync();

            Assert.True(vmB.IsAvailable);
            Assert.NotNull(vmB.CurrentTrack);
            Assert.Equal(schedule[0].Track.Id, vmB.CurrentTrack!.Track.Id);
            Assert.Equal(0, dispatcher.EnqueuedCount);
            Assert.True(dispatcher.ThreadAccessChecks > 0);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [Fact]
    public async Task HitsStatusViewModel_CanToggleLivePlaybackBeforeSessionStartsAndCommandBeginsLiveSession()
    {
        var startUtc = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var clock = new ManualClock(startUtc.AddSeconds(20));
        var schedule = CreateSyntheticPrismSchedule(startUtc, count: 3, slotDurationSeconds: 200);
        var readySnapshot = CreateSnapshot(schedule, currentIndex: 0, clock.GetUtcNow());
        var hits = new RefreshPublishesSnapshotHitsService(readySnapshot);
        var session = new RecordingHitsPlaybackSession();
        var providers = new RecordingChinaRadioProviders();
        var dispatcher = new CountingInlineUiDispatcher();

        var vm = new HitsStatusViewModel(
            hits,
            session,
            providers: providers,
            timeProvider: clock,
            uiDispatcher: dispatcher);

        await vm.InitializeAsync();

        // Even before PrepareHitsSessionCommand runs, Play/Cover must be enabled (never permanently greyed out).
        Assert.True(vm.IsAvailable);
        Assert.NotNull(vm.CurrentTrack);
        Assert.False(vm.IsSessionActive);
        Assert.True(vm.CanToggleLivePlayback);
        Assert.True(vm.ToggleLivePlaybackCommand.CanExecute(null));

        vm.ToggleLivePlaybackCommand.Execute(null);
        await session.WaitForPlayCountAsync(1, TimeSpan.FromSeconds(3));

        Assert.True(vm.IsSessionActive);
        Assert.True(vm.IsLivePlaying);
        Assert.Equal(schedule[0].Track.Id, session.PlayedTracks[0].Id);

        vm.EndHitsSessionCommand.Execute(null);
    }

    [Fact]
    public async Task HitsStatusViewModel_PreResolvesNextTwoTracksIntoOnlineAudioCacheAndBackfillsHdCovers()
    {
        var tempCacheDir = Path.Combine(Path.GetTempPath(), $"PrismWave.RadioCache.{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempCacheDir);
        try
        {
            var startUtc = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
            var clock = new ManualClock(startUtc.AddSeconds(15));
            // 60s synthetic PRISM-FM slots keep the real OnlineAudioCache download tiny (< 90s skips 2MB trial floor).
            var schedule = CreateSyntheticPrismSchedule(startUtc, count: 5, slotDurationSeconds: 60);

            var settings = new InMemorySettingsService("zh-CN", onlineCacheDir: tempCacheDir);
            using var audioClient = new HttpClient(new ByteContentHandler(CreateValidMp3Payload(4096), "audio/mpeg"));
            using var audioCache = new OnlineAudioCache(settings, audioClient);

            var hits = new MutableHitsService(CreateSnapshot(schedule, currentIndex: 0, clock.GetUtcNow()));
            var session = new RecordingHitsPlaybackSession();
            var providers = new RecordingChinaRadioProviders();
            var coverService = new RecordingAutomaticCoverService();

            var next1Canonical = HitsStatusViewModel.CreateCanonicalCacheTrack(schedule[1]);
            var next2Canonical = HitsStatusViewModel.CreateCanonicalCacheTrack(schedule[2]);
            var bothCachedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            audioCache.CacheChanged += (_, _) =>
            {
                if (audioCache.TryGetCachedTrack(next1Canonical) is not null
                    && audioCache.TryGetCachedTrack(next2Canonical) is not null)
                {
                    bothCachedTcs.TrySetResult();
                }
            };

            var vm = new HitsStatusViewModel(
                hits,
                session,
                providers,
                audioCache,
                timeProvider: clock,
                coverService: coverService,
                settingsService: settings);

            await vm.PrepareHitsSessionCommand.ExecuteAsync(null);
            await session.WaitForPlayCountAsync(1, TimeSpan.FromSeconds(3));
            await bothCachedTcs.Task.WaitAsync(TimeSpan.FromSeconds(4));

            // Next 2 slots are pre-cached on disk inside OnlineAudioCache.
            Assert.NotNull(audioCache.TryGetCachedTrack(next1Canonical));
            Assert.NotNull(audioCache.TryGetCachedTrack(next2Canonical));

            // HD covers (upgraded from 100x100bb -> 1200x1200bb) populated for current & upcoming tracks without duplicates.
            await WaitUntilAsync(
                () => !string.IsNullOrWhiteSpace(vm.CurrentCoverPath)
                    && !string.IsNullOrWhiteSpace(vm.UpcomingTracks[0].CoverPath)
                    && !string.IsNullOrWhiteSpace(vm.UpcomingTracks[1].CoverPath),
                TimeSpan.FromSeconds(3));

            Assert.Contains("1200x1200bb.jpg", vm.CurrentCoverPath!, StringComparison.Ordinal);
            Assert.Contains("1200x1200bb.jpg", vm.UpcomingTracks[0].CoverPath!, StringComparison.Ordinal);
            Assert.Contains("1200x1200bb.jpg", vm.UpcomingTracks[1].CoverPath!, StringComparison.Ordinal);
            Assert.Equal(1, coverService.GetCallCount(schedule[0].Track.Id));

            // Rollover to slot 2 hits local disk cache immediately (<50ms) with zero new provider search for slot 2.
            var searchCountForSlot2BeforeRollover = providers.GetSearchCountForTitle(schedule[1].Track.Title);
            clock.Set(schedule[1].StartAt.AddSeconds(1));
            var sw = Stopwatch.StartNew();
            hits.Publish(CreateSnapshot(schedule, currentIndex: 1, clock.GetUtcNow()));
            sw.Stop();

            Assert.Equal(2, session.PlayedTracks.Count);
            Assert.Equal(schedule[1].Track.Id, session.PlayedTracks[1].Id);
            Assert.StartsWith("file://", session.PlayedTracks[1].PlaybackUrl, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(searchCountForSlot2BeforeRollover, providers.GetSearchCountForTitle(schedule[1].Track.Title));
            Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(50), $"Cached rollover took {sw.Elapsed.TotalMilliseconds:0.##}ms");

            vm.EndHitsSessionCommand.Execute(null);
        }
        finally
        {
            if (Directory.Exists(tempCacheDir))
            {
                Directory.Delete(tempCacheDir, recursive: true);
            }
        }
    }

    // -------------------------------------------------------------------------
    // Helpers & Fakes
    // -------------------------------------------------------------------------

    private sealed record GoldenSlot(
        int Slot,
        string BeijingStartHms,
        string Window,
        string CatalogTrackId,
        string Title,
        string Artist,
        double DurationSeconds);

    private static void AssertFirstFiveSlots(
        PrismRadioCatalogEngine engine,
        string channelId,
        GoldenSlot[] expected)
    {
        var schedule = engine.GenerateSchedule(channelId, GoldenDate);
        Assert.True(schedule.Count >= expected.Length);

        for (var i = 0; i < expected.Length; i++)
        {
            var actual = schedule[i];
            var exp = expected[i];
            AssertSlot(actual, channelId, exp.Slot, exp.BeijingStartHms, exp.Window, exp.CatalogTrackId);
            Assert.Equal(exp.Title, actual.Track.Title);
            Assert.Equal(exp.Artist, actual.Track.Artist);
            Assert.Equal(exp.DurationSeconds, actual.Track.DurationSeconds, precision: 3);
        }
    }

    private static void AssertSlot(
        HitsScheduleItemModel actual,
        string channelId,
        int expectedSlot,
        string expectedBeijingHms,
        string expectedWindow,
        string expectedCatalogTrackId)
    {
        Assert.Equal(expectedSlot, actual.Slot);
        Assert.Equal(expectedWindow, actual.Window);
        Assert.Equal($"{channelId}:{GoldenDate}:{expectedSlot:000}:{expectedCatalogTrackId}", actual.StationTrackId);
        Assert.Equal($"online://radio/{channelId}/{expectedCatalogTrackId}", actual.Track.Path);
        Assert.Equal(expectedBeijingHms, actual.StartAt.ToOffset(BeijingOffset).ToString("HH:mm:ss", CultureInfo.InvariantCulture));
    }

    private static string ExtractCatalogTrackId(string stationTrackId, string channelId, string beijingDate, int slot)
    {
        var prefix = $"{channelId}:{beijingDate}:{slot:000}:";
        Assert.StartsWith(prefix, stationTrackId, StringComparison.Ordinal);
        return stationTrackId[prefix.Length..];
    }

    private static IReadOnlyList<HitsScheduleItemModel> CreateSyntheticPrismSchedule(
        DateTimeOffset startUtc,
        int count,
        int slotDurationSeconds = 200)
    {
        var items = new List<HitsScheduleItemModel>(count);
        var cursor = startUtc;
        for (var i = 1; i <= count; i++)
        {
            var slug = $"test-slot-{i:00}";
            var stationId = $"curated-fm:{GoldenDate}:{i:000}:{slug}";
            var virtualUrl = $"online://radio/curated-fm/{slug}";
            var end = cursor.AddSeconds(slotDurationSeconds);
            var track = new TrackModel(
                Id: stationId,
                Path: virtualUrl,
                Title: $"Radio Song {i}",
                Artist: $"Radio Artist {i}",
                Album: $"Radio Album {i}",
                Duration: $"{slotDurationSeconds / 60:00}:{slotDurationSeconds % 60:00}",
                CoverPath: null,
                IsRemote: true,
                Provider: PrismRadioCatalogEngine.ProviderId,
                PlaybackUrl: virtualUrl,
                DurationSeconds: slotDurationSeconds,
                OnlineProviderTrackId: null);
            items.Add(new HitsScheduleItemModel(i, stationId, "afternoon", cursor, end, track));
            cursor = end;
        }

        return items;
    }

    private static HitsStateSnapshot CreateSnapshot(
        IReadOnlyList<HitsScheduleItemModel> items,
        int currentIndex,
        DateTimeOffset nowUtc)
    {
        var current = items[currentIndex];
        var next = currentIndex + 1 < items.Count ? items[currentIndex + 1] : null;
        var offset = Math.Max(0, (nowUtc - current.StartAt).TotalSeconds);
        return new HitsStateSnapshot(
            HitsStatusKind.Ready,
            $"精选综合 FM · {current.Track.Title}",
            GoldenDate,
            nowUtc,
            items,
            current,
            next,
            offset,
            UsingCache: true,
            IsRefreshing: false,
            Error: null,
            ChannelId: "curated-fm",
            ChannelName: "精选综合 FM",
            ChannelTagline: "随北京时间变换早午晚与深夜氛围",
            DaypartKey: "afternoon");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            if (deadline.Elapsed >= timeout)
            {
                throw new TimeoutException($"Condition was not met within {timeout.TotalSeconds:0.##}s.");
            }

            await Task.Delay(10);
        }
    }

    private static byte[] CreateValidMp3Payload(int length)
    {
        var bytes = new byte[length];
        bytes[0] = (byte)'I';
        bytes[1] = (byte)'D';
        bytes[2] = (byte)'3';
        bytes[3] = 0x04;
        return bytes;
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Set(DateTimeOffset value) => _now = value;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class InMemorySettingsService : ISettingsService
    {
        public InMemorySettingsService(
            string language = "zh-CN",
            string radioChannelId = "curated-fm",
            string onlineCacheDir = "")
        {
            Current = new SettingsSnapshot(
                Language: language,
                ExperimentalFeaturesEnabled: false,
                OnlineModeEnabled: true,
                AudioOutputMode: AudioOutputPolicy.WasapiSharedId,
                AudioOutputDevice: "auto",
                FadeEnabled: true,
                FadeDurationMs: 220,
                LibraryFolders: Array.Empty<string>(),
                FavoritePaths: Array.Empty<string>(),
                FavoriteOrderPaths: Array.Empty<string>(),
                TrackOrderPaths: Array.Empty<string>(),
                HiddenTrackPaths: Array.Empty<string>(),
                SearchHistory: Array.Empty<string>(),
                Migration: new FlutterPreferencesMigrationResult(
                    string.Empty,
                    false,
                    0,
                    DateTimeOffset.UtcNow,
                    new Dictionary<string, object?>()),
                OnlineCacheMaximumBytes: 50_000_000,
                OnlineCacheDirectory: onlineCacheDir,
                RadioChannelId: radioChannelId);
        }

        public SettingsSnapshot Current { get; private set; }
        public int SaveCount { get; private set; }
        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            SaveCount++;
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class ClockBoundHitsService : IHitsService
    {
        private readonly PrismRadioCatalogEngine _engine;
        private readonly ISettingsService _settings;
        private readonly ManualClock _clock;
        private string _channelId;

        public ClockBoundHitsService(
            PrismRadioCatalogEngine engine,
            ISettingsService settings,
            ManualClock clock)
        {
            _engine = engine;
            _settings = settings;
            _clock = clock;
            _channelId = _engine.ResolveChannel(settings.Current.RadioChannelId).Id;
        }

        public HitsStateSnapshot Current { get; private set; } = HitsStateSnapshot.Idle;
        public IReadOnlyList<PrismRadioChannelModel> Channels => _engine.Channels;
        public string CurrentChannelId => _channelId;
        public event EventHandler? StateChanged;

        public Task RefreshAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default)
        {
            Publish(_engine.CreateSnapshot(_channelId, nowUtc ?? _clock.GetUtcNow(), _settings.Current.Language));
            return Task.CompletedTask;
        }

        public void UpdatePosition(DateTimeOffset nowUtc)
        {
            Publish(_engine.CreateSnapshot(_channelId, nowUtc, _settings.Current.Language));
        }

        public async Task<HitsStateSnapshot> SelectChannelAsync(
            string channelId,
            CancellationToken cancellationToken = default)
        {
            _channelId = _engine.ResolveChannel(channelId).Id;
            var snapshot = _engine.CreateSnapshot(_channelId, _clock.GetUtcNow(), _settings.Current.Language);
            Publish(snapshot);
            if (!string.Equals(_settings.Current.RadioChannelId, _channelId, StringComparison.Ordinal))
            {
                await _settings.SaveAsync(_settings.Current with { RadioChannelId = _channelId });
            }

            return snapshot;
        }

        private void Publish(HitsStateSnapshot snapshot)
        {
            Current = snapshot;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class MutableHitsService(HitsStateSnapshot initial) : IHitsService
    {
        public HitsStateSnapshot Current { get; private set; } = initial;
        public IReadOnlyList<PrismRadioChannelModel> Channels => PrismRadioCatalogEngine.Default.Channels;
        public string CurrentChannelId => Current.ChannelId ?? PrismRadioCatalogEngine.DefaultChannelId;
        public event EventHandler? StateChanged;

        public Task RefreshAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public void UpdatePosition(DateTimeOffset nowUtc)
            => StateChanged?.Invoke(this, EventArgs.Empty);

        public void Publish(HitsStateSnapshot snapshot)
        {
            Current = snapshot;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class RecordingHitsPlaybackSession : IHitsPlaybackSession
    {
        private readonly object _gate = new();
        private readonly List<TrackModel> _played = new();
        private readonly List<TaskCompletionSource> _waiters = new();
        private int _waitTarget;

        public bool IsActive { get; private set; }
        public TrackModel? CurrentTrack { get; private set; }
        public double PositionSeconds { get; private set; }
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying { get; private set; }
        public string? Error => null;
        public int StopCount { get; private set; }
        public event EventHandler? StateChanged;

        public IReadOnlyList<TrackModel> PlayedTracks
        {
            get
            {
                lock (_gate)
                {
                    return _played.ToArray();
                }
            }
        }

        public long Begin()
        {
            IsActive = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return 1;
        }

        public void Play(TrackModel track) => PlayLive(track, 0);

        public void PlayLive(TrackModel track, double offset)
        {
            CurrentTrack = track;
            PositionSeconds = offset;
            IsPlaying = true;
            lock (_gate)
            {
                _played.Add(track);
            }

            StateChanged?.Invoke(this, EventArgs.Empty);

            lock (_gate)
            {
                if (_played.Count >= _waitTarget)
                {
                    foreach (var waiter in _waiters)
                    {
                        waiter.TrySetResult();
                    }

                    _waiters.Clear();
                }
            }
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

        public void Stop()
        {
            StopCount++;
            IsPlaying = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void End()
        {
            IsActive = false;
            IsPlaying = false;
            CurrentTrack = null;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task WaitForPlayCountAsync(int expectedCount, TimeSpan timeout)
        {
            TaskCompletionSource tcs;
            lock (_gate)
            {
                if (_played.Count >= expectedCount)
                {
                    return Task.CompletedTask;
                }

                _waitTarget = expectedCount;
                tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add(tcs);
            }

            return tcs.Task.WaitAsync(timeout);
        }
    }

    private sealed class RecordingChinaRadioProviders(bool includeAudiusInSearchProviders = false) : IOnlineProviderService
    {
        private readonly ConcurrentBag<string> _queriedProviders = new();
        private readonly ConcurrentBag<string> _queries = new();

        public IReadOnlyList<string> SearchProviders => includeAudiusInSearchProviders
            ? ["audius", "netease", "qq", "kuwo", "kugou", "migu"]
            : ["netease", "qq", "kuwo", "kugou", "migu"];

        public IReadOnlyCollection<string> QueriedProviders => _queriedProviders.ToArray();

        public int GetSearchCountForTitle(string title) =>
            _queries.Count(q => q.StartsWith(title, StringComparison.Ordinal));

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(Array.Empty<OnlineProviderTrackModel>());

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderAsync(
            string query,
            string provider,
            CancellationToken cancellationToken = default)
        {
            _queriedProviders.Add(provider);
            _queries.Add(query);

            if (!string.Equals(provider, "qq", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(Array.Empty<OnlineProviderTrackModel>());
            }

            var track = FindCatalogOrSyntheticMeta(query);
            return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(
            [
                new OnlineProviderTrackModel(
                    "qq",
                    $"qq-{Math.Abs(query.GetHashCode(StringComparison.Ordinal))}",
                    track.Title,
                    track.Artist,
                    track.Album,
                    track.DurationSeconds,
                    CoverUrl: null)
            ]);
        }

        public Task<OnlinePlaybackResolution?> ResolveAsync(
            string provider,
            string providerTrackId,
            string? coverUrl = null,
            double durationSeconds = 0,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<OnlinePlaybackResolution?>(new OnlinePlaybackResolution(
                PlaybackUrl: $"https://cn-stream.test/{provider}/{providerTrackId}.mp3",
                Provider: provider,
                ProviderTrackId: providerTrackId,
                CoverUrl: coverUrl,
                DurationSeconds: durationSeconds));
        }

        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(
            TrackModel track,
            string? preferredProvider = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult<OnlinePlaybackResolution?>(new OnlinePlaybackResolution(
                PlaybackUrl: $"https://cn-stream.test/qq/{Uri.EscapeDataString(track.Id)}.mp3",
                Provider: "qq",
                ProviderTrackId: $"qq-{track.Id}",
                DurationSeconds: track.DurationSeconds));

        public void InvalidatePlaybackUrl(string playbackUrl) { }

        private static (string Title, string Artist, string Album, double DurationSeconds) FindCatalogOrSyntheticMeta(string query)
        {
            foreach (var t in PrismRadioCatalogEngine.Default.Catalog.Tracks)
            {
                if (string.Equals($"{t.Title} {t.Artist}", query, StringComparison.Ordinal))
                {
                    return (t.Title, t.Artist, t.Album, Math.Max(t.DurationMs, PrismRadioCatalogEngine.MinSlotDurationMs) / 1000d);
                }
            }

            // Synthetic pattern: "Radio Song {i} Radio Artist {i}"
            var marker = " Radio Artist ";
            var split = query.IndexOf(marker, StringComparison.Ordinal);
            if (split > 0)
            {
                var title = query[..split];
                var artist = query[(split + 1)..];
                return (title, artist, "Radio Album", 60);
            }

            return (query, "Artist", "Album", 200);
        }
    }

    private sealed class ToggleableSelectiveRadioProviders : IOnlineProviderService
    {
        private readonly object _gate = new();
        private readonly HashSet<string> _playable = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<string> _requestedTracks = new();

        public IReadOnlyList<string> SearchProviders => ["netease", "qq"];
        public IReadOnlyCollection<string> RequestedTrackIds => _requestedTracks.ToArray();

        public void AllowTrack(string trackId)
        {
            lock (_gate)
            {
                _playable.Add(trackId);
            }
        }

        public void DisallowAll()
        {
            lock (_gate)
            {
                _playable.Clear();
            }
        }

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(Array.Empty<OnlineProviderTrackModel>());

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderAsync(
            string query,
            string provider,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(Array.Empty<OnlineProviderTrackModel>());

        public Task<OnlinePlaybackResolution?> ResolveAsync(
            string provider,
            string providerTrackId,
            string? coverUrl = null,
            double durationSeconds = 0,
            CancellationToken cancellationToken = default)
            => Task.FromResult<OnlinePlaybackResolution?>(null);

        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(
            TrackModel track,
            string? preferredProvider = null,
            CancellationToken cancellationToken = default)
        {
            _requestedTracks.Enqueue(track.Id);
            bool allowed;
            lock (_gate)
            {
                allowed = _playable.Contains(track.Id);
            }

            if (!allowed)
            {
                return Task.FromResult<OnlinePlaybackResolution?>(null);
            }

            return Task.FromResult<OnlinePlaybackResolution?>(new OnlinePlaybackResolution(
                PlaybackUrl: $"https://cn-stream.test/netease/{Uri.EscapeDataString(track.Id)}.mp3",
                Provider: "netease",
                ProviderTrackId: $"ne-{track.Id}",
                DurationSeconds: track.DurationSeconds));
        }

        public void InvalidatePlaybackUrl(string playbackUrl) { }
    }

    private sealed class QualityAwareHitsPlaybackSession : IPlaybackService, IHitsPlaybackSession
    {
        private AudioStreamQualityInfo? _quality;
        private TrackModel? _hitsTrack;
        private bool _hitsActive;
        private bool _hitsPlaying;
        private double _hitsPosition;
        private EventHandler? _hitsStateChanged;

        public TrackModel? CurrentTrack => null;
        public IReadOnlyList<TrackModel> Queue => Array.Empty<TrackModel>();
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => _hitsPlaying ? PlaybackStatus.Playing : PlaybackStatus.Paused;
        public double Volume => 0.8;
        public double PositionSeconds => _hitsPosition;
        public double DurationSeconds => _hitsTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying => _hitsPlaying;
        public string? Error => null;
        public AudioStreamQualityInfo? CurrentAudioQuality => _quality;
        public event EventHandler? StateChanged;

        bool IHitsPlaybackSession.IsActive => _hitsActive;
        TrackModel? IHitsPlaybackSession.CurrentTrack => _hitsTrack;
        double IHitsPlaybackSession.PositionSeconds => _hitsPosition;
        double IHitsPlaybackSession.DurationSeconds => _hitsTrack?.DurationSeconds ?? 0;
        bool IHitsPlaybackSession.IsLoading => false;
        bool IHitsPlaybackSession.IsPlaying => _hitsPlaying;
        string? IHitsPlaybackSession.Error => null;

        event EventHandler? IHitsPlaybackSession.StateChanged
        {
            add => _hitsStateChanged += value;
            remove => _hitsStateChanged -= value;
        }

        public void SetAudioQuality(AudioStreamQualityInfo? quality)
        {
            _quality = quality;
            _hitsStateChanged?.Invoke(this, EventArgs.Empty);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        long IHitsPlaybackSession.Begin()
        {
            _hitsActive = true;
            RaiseBoth();
            return 1;
        }

        void IHitsPlaybackSession.Play(TrackModel track) => PlayLive(track, 0);
        void IHitsPlaybackSession.PlayLive(TrackModel track, double offset) => PlayLive(track, offset);
        void IHitsPlaybackSession.Pause() { _hitsPlaying = false; RaiseBoth(); }
        void IHitsPlaybackSession.Resume() { _hitsPlaying = true; RaiseBoth(); }
        void IHitsPlaybackSession.Seek(double seconds) { _hitsPosition = seconds; RaiseBoth(); }
        void IHitsPlaybackSession.Stop() { _hitsPlaying = false; _quality = null; RaiseBoth(); }
        void IHitsPlaybackSession.End() { _hitsActive = false; _hitsPlaying = false; _hitsTrack = null; _quality = null; RaiseBoth(); }

        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { }
        public void PlayFromQueue(TrackModel track) { }
        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void SetVolume(double volume) { }
        public void Seek(double seconds) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }

        private void PlayLive(TrackModel track, double offset)
        {
            _hitsTrack = track;
            _hitsPosition = offset;
            _hitsPlaying = true;
            RaiseBoth();
        }

        private void RaiseBoth()
        {
            _hitsStateChanged?.Invoke(this, EventArgs.Empty);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FlakyParallelCoverService : ICoverService
    {
        private readonly ConcurrentDictionary<string, int> _calls = new(StringComparer.Ordinal);
        private int _active;
        private int _maxObserved;

        public bool FailFirstSlot { get; set; } = true;
        public int MaxObservedConcurrency => Volatile.Read(ref _maxObserved);

        public event EventHandler<CoverChangedEventArgs>? CoverChanged
        {
            add { }
            remove { }
        }

        public string? ResolveCoverPath(TrackModel track) => track.CoverPath;

        public Task<IReadOnlyList<CoverSearchResultModel>> SearchOnlineCoversAsync(
            TrackModel track,
            string query,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CoverSearchResultModel>>(Array.Empty<CoverSearchResultModel>());

        public Task<string> ApplyOnlineCoverAsync(
            TrackModel track,
            CoverSearchResultModel result,
            CancellationToken cancellationToken = default)
            => Task.FromResult(string.Empty);

        public async Task<string?> TryResolveAutomaticCoverUrlAsync(
            TrackModel track,
            CancellationToken cancellationToken = default)
        {
            _calls.AddOrUpdate(track.Id, 1, (_, existing) => existing + 1);
            var current = Interlocked.Increment(ref _active);
            int prevMax;
            while (current > (prevMax = Volatile.Read(ref _maxObserved)))
            {
                if (Interlocked.CompareExchange(ref _maxObserved, current, prevMax) == prevMax)
                {
                    break;
                }
            }

            try
            {
                await Task.Delay(35, cancellationToken);
                if (FailFirstSlot && track.Id.Contains(":001:", StringComparison.Ordinal))
                {
                    return null;
                }

                return $"https://is1-ssl.mzstatic.com/image/thumb/Music/{Uri.EscapeDataString(track.Id)}/100x100bb.jpg";
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        public int GetCallCount(string trackId) => _calls.GetValueOrDefault(trackId);
    }

    private sealed class RecordingAutomaticCoverService : ICoverService
    {
        private readonly ConcurrentDictionary<string, int> _calls = new(StringComparer.Ordinal);

        public event EventHandler<CoverChangedEventArgs>? CoverChanged
        {
            add { }
            remove { }
        }

        public string? ResolveCoverPath(TrackModel track) => track.CoverPath;

        public Task<IReadOnlyList<CoverSearchResultModel>> SearchOnlineCoversAsync(
            TrackModel track,
            string query,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CoverSearchResultModel>>(Array.Empty<CoverSearchResultModel>());

        public Task<string> ApplyOnlineCoverAsync(
            TrackModel track,
            CoverSearchResultModel result,
            CancellationToken cancellationToken = default)
            => Task.FromResult(string.Empty);

        public Task<string?> TryResolveAutomaticCoverUrlAsync(
            TrackModel track,
            CancellationToken cancellationToken = default)
        {
            _calls.AddOrUpdate(track.Id, 1, (_, existing) => existing + 1);
            var url = $"https://is1-ssl.mzstatic.com/image/thumb/Music/{Uri.EscapeDataString(track.Id)}/100x100bb.jpg";
            return Task.FromResult<string?>(url);
        }

        public int GetCallCount(string trackId) => _calls.GetValueOrDefault(trackId);
    }

    private sealed class InMemoryFavoriteLibraryService : ILibraryService
    {
        private readonly List<TrackModel> _favorites = new();

        public IReadOnlyList<TrackModel> Tracks => Array.Empty<TrackModel>();
        public IReadOnlyList<string> Folders => Array.Empty<string>();
        public IReadOnlyList<AlbumModel> Albums => Array.Empty<AlbumModel>();
        public IReadOnlyList<ArtistModel> Artists => Array.Empty<ArtistModel>();
        public IReadOnlyList<TrackModel> Favorites => _favorites;
        public bool IsScanning => false;
        public string? Error => null;
        public event EventHandler? LibraryChanged;

        public Task AddFolderAsync(string folder) => Task.CompletedTask;
        public Task RemoveFolderAsync(string folder) => Task.CompletedTask;
        public Task RescanAsync() => Task.CompletedTask;

        public Task ToggleFavoriteAsync(TrackModel track)
        {
            var existing = _favorites.FindIndex(t => string.Equals(t.Path, track.Path, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                _favorites.RemoveAt(existing);
            }
            else
            {
                _favorites.Add(track);
            }

            LibraryChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task PersistTrackOrderAsync(IReadOnlyList<TrackModel> visibleTracks) => Task.CompletedTask;
        public Task PersistFavoriteOrderAsync(IReadOnlyList<TrackModel> visibleTracks) => Task.CompletedTask;
        public Task RemoveTrackAsync(TrackModel track, bool deleteSourceFile) => Task.CompletedTask;
        public IReadOnlyList<TrackModel> GetAlbumTracks(string albumId) => Array.Empty<TrackModel>();
        public IReadOnlyList<TrackModel> GetArtistTracks(string artistName) => Array.Empty<TrackModel>();
    }

    private sealed class RefreshPublishesSnapshotHitsService(HitsStateSnapshot snapshotToPublish) : IHitsService
    {
        public HitsStateSnapshot Current { get; private set; } = HitsStateSnapshot.Idle;
        public IReadOnlyList<PrismRadioChannelModel> Channels => PrismRadioCatalogEngine.Default.Channels;
        public string CurrentChannelId => Current.ChannelId ?? PrismRadioCatalogEngine.DefaultChannelId;
        public event EventHandler? StateChanged;

        public Task RefreshAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default)
        {
            Current = snapshotToPublish;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public void UpdatePosition(DateTimeOffset nowUtc) => StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeAvaloniaSynchronizationContext : SynchronizationContext
    {
        private int _postedCount;
        public int PostedCount => Volatile.Read(ref _postedCount);

        public override void Post(SendOrPostCallback d, object? state)
        {
            // Intentionally defer without running: any unexpected Post would stall synchronous availability.
            Interlocked.Increment(ref _postedCount);
        }
    }

    private sealed class CountingInlineUiDispatcher : IUiDispatcher
    {
        private int _threadAccessChecks;
        private int _enqueuedCount;

        public int ThreadAccessChecks => Volatile.Read(ref _threadAccessChecks);
        public int EnqueuedCount => Volatile.Read(ref _enqueuedCount);

        public bool HasThreadAccess
        {
            get
            {
                Interlocked.Increment(ref _threadAccessChecks);
                return true;
            }
        }

        public void Enqueue(Action action)
        {
            Interlocked.Increment(ref _enqueuedCount);
            action();
        }

        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => throw new NotSupportedException();
    }

    private sealed class Stage3SoyeonAliasProvider : IOnlineProviderService
    {
        private readonly ConcurrentQueue<string> _queries = new();
        private readonly ConcurrentQueue<string> _resolvedIds = new();

        public IReadOnlyList<string> SearchProviders => ["netease"];
        public IReadOnlyCollection<string> Queries => _queries.ToArray();
        public IReadOnlyCollection<string> ResolvedIds => _resolvedIds.ToArray();

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(Array.Empty<OnlineProviderTrackModel>());

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderAsync(
            string query,
            string provider,
            CancellationToken cancellationToken = default)
        {
            _queries.Enqueue(query);
            if (!string.Equals(provider, "netease", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(Array.Empty<OnlineProviderTrackModel>());
            }

            if (query.Contains("What a Wonderful Life", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(
                [
                    new OnlineProviderTrackModel(
                        "netease",
                        "piano-trap",
                        "I'm gonna TOESA (Piano Version)",
                        "Shin Giwon Piano",
                        "What a Wonderful Life",
                        180),
                    new OnlineProviderTrackModel(
                        "netease",
                        "official-soyeon",
                        "끝내주는 인생",
                        "田小娟",
                        "끝내주는 인생",
                        172,
                        ArtistAliases: ["전소연(SOYEON)"],
                        AlbumAliases: ["What a Wonderful Life"])
                ]);
            }

            // Stage 1 & Stage 2 return only a piano cover that must be rejected.
            return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(
            [
                new OnlineProviderTrackModel(
                    "netease",
                    "piano-trap",
                    "I'm gonna TOESA (Piano Ver.)",
                    "Shin Giwon Piano",
                    "What a Wonderful Life",
                    180)
            ]);
        }

        public Task<OnlinePlaybackResolution?> ResolveAsync(
            string provider,
            string providerTrackId,
            string? coverUrl = null,
            double durationSeconds = 0,
            CancellationToken cancellationToken = default)
        {
            _resolvedIds.Enqueue(providerTrackId);
            return Task.FromResult<OnlinePlaybackResolution?>(new OnlinePlaybackResolution(
                PlaybackUrl: $"https://cn-stream.test/{provider}/{providerTrackId}.mp3",
                Provider: provider,
                ProviderTrackId: providerTrackId,
                CoverUrl: coverUrl,
                DurationSeconds: durationSeconds));
        }

        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(
            TrackModel track,
            string? preferredProvider = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult<OnlinePlaybackResolution?>(null);

        public void InvalidatePlaybackUrl(string playbackUrl) { }
    }

    private sealed class ByteContentHandler(byte[] payload, string contentType) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new ByteArrayContent(payload);
            content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            content.Headers.ContentLength = payload.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
