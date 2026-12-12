using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.ViewModels.Library;

/// <summary>Read-only metadata for the song chosen in the context menu, independent of playback.</summary>
public sealed class TrackPropertiesViewModel(TrackModel track)
{
    public TrackModel Track { get; } = track;
    public string Title => Value(Track.Title);
    public string Artist => Value(Track.Artist);
    public string Album => Value(Track.Album);
    public string? CoverPath => Track.CoverPath;
    public IReadOnlyList<TrackPropertyValue> Values { get; } = [
        new("标题", Value(track.Title)), new("艺术家", Value(track.Artist)),
        new("专辑", Value(track.Album)), new("时长", Value(track.Duration)),
        new("来源", track.IsRemote ? Value(track.Provider) : "本地音乐"), new("位置", Value(track.Path)),
        new("编码", Value(track.Codec)), new("比特率", Value(track.BitrateLabel)),
        new("采样率", Value(track.SampleRateLabel)), new("声道", Value(track.ChannelLabel)),
        new("文件大小", Value(track.FileSizeLabel))
    ];
    private static string Value(string? text) => string.IsNullOrWhiteSpace(text) || text == "Unknown" ? "未知" : text;
}

public sealed record TrackPropertyValue(string Label, string Value);
