using System.Text.Json.Serialization;

namespace PrismWave_WinUI.Models;

public enum HitsStatusKind
{
    Idle,
    Loading,
    Ready,
    OffAir,
    Standby,
    NoNetwork,
    CloudTimeout,
    Unavailable
}

public sealed record HitsTimeWindowModel(
    string Label,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt)
{
    public bool Contains(DateTimeOffset value) => value >= StartAt && value < EndAt;
}

public sealed record HitsScheduleItemModel(
    int Slot,
    string StationTrackId,
    string Window,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    TrackModel Track)
{
    public bool Contains(DateTimeOffset value) => value >= StartAt && value < EndAt;
    public string AirTimeLabel => $"{StartAt:HH:mm} - {EndAt:HH:mm} UTC";
}

public sealed record PrismRadioChannelModel(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name_zh_hans")] string NameZhHans,
    [property: JsonPropertyName("name_zh_hant")] string NameZhHant,
    [property: JsonPropertyName("name_en")] string NameEn,
    [property: JsonPropertyName("tagline_zh_hans")] string TaglineZhHans,
    [property: JsonPropertyName("tagline_zh_hant")] string TaglineZhHant,
    [property: JsonPropertyName("tagline_en")] string TaglineEn,
    [property: JsonPropertyName("uses_dayparts")] bool UsesDayparts)
{
    public string GetLocalizedName(string? lang)
    {
        if (IsEnglish(lang))
        {
            return NameEn;
        }

        return IsTraditionalChinese(lang) ? NameZhHant : NameZhHans;
    }

    public string GetLocalizedTagline(string? lang)
    {
        if (IsEnglish(lang))
        {
            return TaglineEn;
        }

        return IsTraditionalChinese(lang) ? TaglineZhHant : TaglineZhHans;
    }

    private static bool IsEnglish(string? lang) =>
        !string.IsNullOrWhiteSpace(lang)
        && lang.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);

    private static bool IsTraditionalChinese(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang))
        {
            return false;
        }

        var normalized = lang.Trim();
        return normalized.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record HitsStateSnapshot(
    HitsStatusKind Status,
    string Description,
    string EditionDate,
    DateTimeOffset CurrentUtcTime,
    IReadOnlyList<HitsScheduleItemModel> Tracks,
    HitsScheduleItemModel? CurrentTrack,
    HitsScheduleItemModel? NextTrack,
    double PlaybackOffsetSeconds,
    bool UsingCache,
    bool IsRefreshing,
    string? Error = null,
    string? ChannelId = null,
    string? ChannelName = null,
    string? ChannelTagline = null,
    string? DaypartKey = null)
{
    public bool IsAvailable => Status == HitsStatusKind.Ready && CurrentTrack is not null;
    public string StatusLabel => Status switch
    {
        HitsStatusKind.Loading => "Loading",
        HitsStatusKind.Ready => "On air",
        HitsStatusKind.OffAir => "Off air",
        HitsStatusKind.Standby => "Standby",
        HitsStatusKind.NoNetwork => "No network",
        HitsStatusKind.CloudTimeout => "Cloud timeout",
        HitsStatusKind.Unavailable => "Unavailable",
        _ => "Idle"
    };

    public static HitsStateSnapshot Idle { get; } = new(
        HitsStatusKind.Idle,
        "HITS has not been loaded.",
        string.Empty,
        DateTimeOffset.UtcNow,
        Array.Empty<HitsScheduleItemModel>(),
        null,
        null,
        0,
        false,
        false);
}
