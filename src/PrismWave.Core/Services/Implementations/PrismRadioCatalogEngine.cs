using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

public sealed record PrismRadioCatalogTrackModel(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("album")] string Album,
    [property: JsonPropertyName("duration_ms")] long DurationMs,
    [property: JsonPropertyName("channels")] IReadOnlyList<string> Channels,
    [property: JsonPropertyName("dayparts")] IReadOnlyList<string> Dayparts);

public sealed record PrismRadioCatalogModel(
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("schedule_algorithm")] string ScheduleAlgorithm,
    [property: JsonPropertyName("timezone")] string Timezone,
    [property: JsonPropertyName("channels")] IReadOnlyList<PrismRadioChannelModel> Channels,
    [property: JsonPropertyName("tracks")] IReadOnlyList<PrismRadioCatalogTrackModel> Tracks);

/// <summary>
/// Bit-exact cross-platform "prism-radio-v1" deterministic 24-hour FM schedule engine.
/// Produces identical schedules across iOS (Swift), Android (Kotlin), and Desktop PrismWave (C#).
/// </summary>
public sealed class PrismRadioCatalogEngine
{
    public const string EmbeddedCatalogResourceName = "PrismWave.Core.Resources.radio-catalog-v1.json";
    public const string DefaultChannelId = "curated-fm";
    public const string ProviderId = "PRISM-FM";
    public const string ScheduleAlgorithmId = "prism-radio-v1";
    public const string TimezoneId = "Asia/Shanghai";
    public const long DayMs = 86_400_000L;
    public const long MinSlotDurationMs = 180_000L;
    public const int ArtistSpacingWindow = 3;
    public static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

    private const int MaxCachedSchedules = 16;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = false,
        ReadCommentHandling = JsonCommentHandling.Disallow
    };

    private static readonly Lazy<PrismRadioCatalogEngine> DefaultInstance = new(
        LoadEmbeddedDefault,
        LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly object _scheduleCacheSync = new();
    private readonly Dictionary<(string ChannelId, string BeijingDate), IReadOnlyList<HitsScheduleItemModel>> _scheduleCache = new();

    public static PrismRadioCatalogEngine Default => DefaultInstance.Value;

    public PrismRadioCatalogModel Catalog { get; }

    public IReadOnlyList<PrismRadioChannelModel> Channels => Catalog.Channels;

    public PrismRadioCatalogEngine(PrismRadioCatalogModel catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (catalog.SchemaVersion != 1
            || !string.Equals(catalog.ScheduleAlgorithm, ScheduleAlgorithmId, StringComparison.Ordinal))
        {
            throw new FormatException(
                $"Unsupported radio catalog version/algorithm: v{catalog.SchemaVersion} / {catalog.ScheduleAlgorithm}");
        }

        if (catalog.Channels is null || catalog.Channels.Count == 0)
        {
            throw new FormatException("Radio catalog must define at least one channel.");
        }

        if (catalog.Tracks is null)
        {
            throw new FormatException("Radio catalog tracks collection cannot be null.");
        }

        Catalog = catalog;
    }

    public static byte[] LoadEmbeddedCatalogBytes()
    {
        using var stream = typeof(PrismRadioCatalogEngine).Assembly
            .GetManifestResourceStream(EmbeddedCatalogResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded radio catalog resource '{EmbeddedCatalogResourceName}' was not found.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public static PrismRadioCatalogEngine LoadEmbeddedDefault()
        => Parse(LoadEmbeddedCatalogBytes());

    public static PrismRadioCatalogEngine Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return Parse(Encoding.UTF8.GetBytes(json));
    }

    public static PrismRadioCatalogEngine Parse(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length >= 3 && utf8Json[0] == 0xEF && utf8Json[1] == 0xBB && utf8Json[2] == 0xBF)
        {
            utf8Json = utf8Json[3..];
        }

        var catalog = JsonSerializer.Deserialize<PrismRadioCatalogModel>(utf8Json, JsonOptions)
            ?? throw new FormatException("Failed to deserialize radio-catalog-v1.json.");
        return new PrismRadioCatalogEngine(catalog);
    }

    public static PrismRadioCatalogEngine LoadFromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Parse(buffer.ToArray());
    }

    public static string BeijingDateString(DateTimeOffset utcNow)
    {
        var beijing = utcNow.ToOffset(BeijingOffset);
        return beijing.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static DateTimeOffset BeijingDayStartUtc(string beijingDate)
    {
        var date = DateOnly.ParseExact(beijingDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var startBeijing = new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, BeijingOffset);
        return startBeijing.ToUniversalTime();
    }

    public static int BeijingMinuteOfDay(DateTimeOffset utcNow)
    {
        var beijing = utcNow.ToOffset(BeijingOffset);
        return beijing.Hour * 60 + beijing.Minute;
    }

    public static string ResolveDaypartKey(int minuteOfDay) => DaypartForBeijingMinute(minuteOfDay);

    public static string DaypartForBeijingMinute(long minuteOfDay) => minuteOfDay switch
    {
        < 360 => "latenight",
        < 690 => "morning",
        < 1080 => "afternoon",
        < 1350 => "evening",
        _ => "latenight"
    };

    public static ulong ComputeFnv1a64(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        const ulong offsetBasis = 0xCBF29CE484222325UL;
        const ulong prime = 0x00000100000001B3UL;
        var bytes = Encoding.UTF8.GetBytes(text);
        ulong hash = offsetBasis;
        unchecked
        {
            foreach (var b in bytes)
            {
                hash ^= b;
                hash *= prime;
            }
        }

        return hash;
    }

    public static ulong Fnv1a64(string text) => ComputeFnv1a64(text);

    public PrismRadioChannelModel ResolveChannel(string? channelId)
    {
        var normalized = channelId?.Trim();
        if (!string.IsNullOrEmpty(normalized))
        {
            var exact = Catalog.Channels.FirstOrDefault(
                c => string.Equals(c.Id, normalized, StringComparison.Ordinal));
            if (exact is not null)
            {
                return exact;
            }
        }

        return Catalog.Channels.FirstOrDefault(
            c => string.Equals(c.Id, DefaultChannelId, StringComparison.Ordinal))
            ?? Catalog.Channels[0];
    }

    public IReadOnlyList<HitsScheduleItemModel> GenerateSchedule(string? channelId, DateTimeOffset utcNow)
        => GenerateSchedule(channelId, BeijingDateString(utcNow));

    public IReadOnlyList<HitsScheduleItemModel> GenerateSchedule(string? channelId, string beijingDate)
    {
        var channel = ResolveChannel(channelId);
        var resolvedChannelId = channel.Id;
        var cacheKey = (resolvedChannelId, beijingDate);

        lock (_scheduleCacheSync)
        {
            if (_scheduleCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }
        }

        var generated = BuildSchedule(channel, beijingDate);

        lock (_scheduleCacheSync)
        {
            if (_scheduleCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            if (_scheduleCache.Count >= MaxCachedSchedules)
            {
                _scheduleCache.Clear();
            }

            _scheduleCache[cacheKey] = generated;
            return generated;
        }
    }

    public HitsStateSnapshot CreateSnapshot(
        string? channelId,
        DateTimeOffset nowUtc,
        string? language = null)
    {
        var now = nowUtc.ToUniversalTime();
        var beijingDate = BeijingDateString(now);
        var channel = ResolveChannel(channelId);
        var resolvedChannelId = channel.Id;
        var programs = GenerateSchedule(resolvedChannelId, beijingDate);

        HitsScheduleItemModel? current = null;
        HitsScheduleItemModel? next = null;
        for (int i = 0; i < programs.Count; i++)
        {
            var item = programs[i];
            if (current is null && item.Contains(now))
            {
                current = item;
                if (i + 1 < programs.Count)
                {
                    next = programs[i + 1];
                }

                break;
            }

            if (item.StartAt > now)
            {
                next = item;
                break;
            }
        }

        if (next is null && current is not null)
        {
            var nextDayUtc = BeijingDayStartUtc(beijingDate).AddMilliseconds(DayMs);
            var tomorrowPrograms = GenerateSchedule(resolvedChannelId, BeijingDateString(nextDayUtc));
            if (tomorrowPrograms.Count > 0 && tomorrowPrograms[0].StartAt > now)
            {
                next = tomorrowPrograms[0];
            }
        }

        var offsetSeconds = current is null
            ? 0d
            : Math.Max(0d, (now - current.StartAt).TotalSeconds);

        var channelName = channel.GetLocalizedName(language);
        var channelTagline = channel.GetLocalizedTagline(language);
        var daypartKey = channel.UsesDayparts
            ? ResolveDaypartKey(BeijingMinuteOfDay(now))
            : null;
        var description = current is not null
            ? $"{channelName} · {current.Track.Title}"
            : $"{channelName} · Standby";

        return new HitsStateSnapshot(
            Status: current is not null ? HitsStatusKind.Ready : HitsStatusKind.Standby,
            Description: description,
            EditionDate: beijingDate,
            CurrentUtcTime: now,
            Tracks: programs,
            CurrentTrack: current,
            NextTrack: next,
            PlaybackOffsetSeconds: offsetSeconds,
            UsingCache: true,
            IsRefreshing: false,
            Error: null,
            ChannelId: resolvedChannelId,
            ChannelName: channelName,
            ChannelTagline: channelTagline,
            DaypartKey: daypartKey);
    }

    private IReadOnlyList<HitsScheduleItemModel> BuildSchedule(
        PrismRadioChannelModel channel,
        string beijingDate)
    {
        var resolvedChannelId = channel.Id;
        var channelPool = Catalog.Tracks
            .Where(t => t.Channels.Contains(resolvedChannelId, StringComparer.Ordinal))
            .ToList();
        if (channelPool.Count == 0)
        {
            return Array.Empty<HitsScheduleItemModel>();
        }

        var daypartPools = new Dictionary<string, List<PrismRadioCatalogTrackModel>>(4, StringComparer.Ordinal);
        foreach (var dp in new[] { "morning", "afternoon", "evening", "latenight" })
        {
            var filtered = channelPool
                .Where(t => t.Dayparts.Contains(dp, StringComparer.Ordinal))
                .ToList();
            daypartPools[dp] = filtered.Count > 0 ? filtered : channelPool;
        }

        var rng = new SplitMix64(ComputeFnv1a64($"{resolvedChannelId}:{beijingDate}"));
        var queues = new Dictionary<string, List<PrismRadioCatalogTrackModel>>(StringComparer.Ordinal);
        var recentArtists = new List<string>(ArtistSpacingWindow + 1);
        string? lastTrackId = null;

        var dayStartUtc = BeijingDayStartUtc(beijingDate);
        var programs = new List<HitsScheduleItemModel>(360);
        long cursorMs = 0;
        int slot = 0;

        while (cursorMs < DayMs)
        {
            slot++;
            var dp = DaypartForBeijingMinute(cursorMs / 60_000L);
            var poolKey = channel.UsesDayparts ? dp : "all";
            var pool = channel.UsesDayparts ? daypartPools[dp] : channelPool;

            if (!queues.TryGetValue(poolKey, out var queue))
            {
                queue = FisherYates(pool, ref rng);
                queues[poolKey] = queue;
            }

            var track = PickNextTrack(queue, pool, ref rng, recentArtists, lastTrackId);
            var durationMs = Math.Max(track.DurationMs, MinSlotDurationMs);
            var endMs = Math.Min(cursorMs + durationMs, DayMs);
            var startAt = dayStartUtc.AddMilliseconds(cursorMs);
            var endAt = dayStartUtc.AddMilliseconds(endMs);
            var stationTrackId = $"{resolvedChannelId}:{beijingDate}:{slot:000}:{track.Id}";
            var virtualUrl = $"online://radio/{resolvedChannelId}/{track.Id}";

            var trackModel = new TrackModel(
                Id: stationTrackId,
                Path: virtualUrl,
                Title: track.Title,
                Artist: track.Artist,
                Album: track.Album,
                Duration: FormatDuration(durationMs),
                CoverPath: null,
                IsRemote: true,
                Provider: ProviderId,
                PlaybackUrl: virtualUrl,
                DurationSeconds: durationMs / 1000d,
                OnlineProviderTrackId: null);

            programs.Add(new HitsScheduleItemModel(
                Slot: slot,
                StationTrackId: stationTrackId,
                Window: channel.UsesDayparts ? dp : "all-day",
                StartAt: startAt,
                EndAt: endAt,
                Track: trackModel));

            recentArtists.Add(NormalizeArtist(track.Artist));
            if (recentArtists.Count > ArtistSpacingWindow)
            {
                recentArtists.RemoveAt(0);
            }

            lastTrackId = track.Id;
            cursorMs = endMs;
        }

        return Array.AsReadOnly(programs.ToArray());
    }

    private static PrismRadioCatalogTrackModel PickNextTrack(
        List<PrismRadioCatalogTrackModel> queue,
        List<PrismRadioCatalogTrackModel> pool,
        ref SplitMix64 rng,
        List<string> recentArtists,
        string? lastTrackId)
    {
        if (queue.Count == 0)
        {
            queue.AddRange(FisherYates(pool, ref rng));
        }

        int FindMatch(int windowLen)
        {
            int start = windowLen > 0 ? Math.Max(0, recentArtists.Count - windowLen) : recentArtists.Count;
            for (int idx = 0; idx < queue.Count; idx++)
            {
                var candidate = queue[idx];
                if (string.Equals(candidate.Id, lastTrackId, StringComparison.Ordinal))
                {
                    continue;
                }

                var artistKey = NormalizeArtist(candidate.Artist);
                bool collision = false;
                for (int r = start; r < recentArtists.Count; r++)
                {
                    if (string.Equals(recentArtists[r], artistKey, StringComparison.Ordinal))
                    {
                        collision = true;
                        break;
                    }
                }

                if (!collision)
                {
                    return idx;
                }
            }

            return -1;
        }

        int match = FindMatch(ArtistSpacingWindow);
        if (match < 0 && queue.Count < pool.Count)
        {
            queue.AddRange(FisherYates(pool, ref rng));
            match = FindMatch(ArtistSpacingWindow);
        }

        if (match >= 0)
        {
            var picked = queue[match];
            queue.RemoveAt(match);
            return picked;
        }

        for (int w = ArtistSpacingWindow - 1; w >= 0; w--)
        {
            match = FindMatch(w);
            if (match >= 0)
            {
                var picked = queue[match];
                queue.RemoveAt(match);
                return picked;
            }
        }

        var fallback = queue[0];
        queue.RemoveAt(0);
        return fallback;
    }

    private static List<PrismRadioCatalogTrackModel> FisherYates(
        List<PrismRadioCatalogTrackModel> source,
        ref SplitMix64 rng)
    {
        var list = new List<PrismRadioCatalogTrackModel>(source);
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = (int)(rng.NextUInt64() % (ulong)(i + 1));
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }

    private static string NormalizeArtist(string artist)
        => artist.Trim().ToLowerInvariant();

    private static string FormatDuration(long durationMs)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, durationMs));
        return $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";
    }

    public struct SplitMix64
    {
        private ulong _state;

        public SplitMix64(ulong seed) => _state = seed;

        public ulong NextUInt64()
        {
            unchecked
            {
                _state += 0x9E3779B97F4A7C15UL;
                ulong z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }
    }
}
