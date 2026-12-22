using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.ViewModels.Library;

/// <summary>Read-only metadata for the song chosen in the context menu, independent of playback.</summary>
public sealed class TrackPropertiesViewModel
{
    public TrackPropertiesViewModel(TrackModel track)
        : this(track, null)
    {
    }

    public TrackPropertiesViewModel(TrackModel track, INavidromeService? navidromeService)
    {
        Track = track;
        Values =
        [
            new("标题", Value(track.Title)),
            new("艺术家", Value(track.Artist)),
            new("专辑", Value(track.Album)),
            new("时长", Value(track.Duration)),
            new("来源", ResolveSource(track, navidromeService)),
            new("位置", Value(track.IsRemote ? NavidromeTrackIdentity.SanitizeUrlForLog(track.Path) : track.Path)),
            new("编码", Value(track.Codec)),
            new("比特率", Value(track.BitrateLabel)),
            new("采样率", Value(track.SampleRateLabel)),
            new("声道", Value(track.ChannelLabel)),
            new("文件大小", Value(track.FileSizeLabel))
        ];
    }

    public TrackModel Track { get; }
    public string Title => Value(Track.Title);
    public string Artist => Value(Track.Artist);
    public string Album => Value(Track.Album);
    public string? CoverPath => Track.CoverPath;
    public IReadOnlyList<TrackPropertyValue> Values { get; }

    private static string ResolveSource(TrackModel track, INavidromeService? navidromeService)
    {
        if (NavidromeTrackIdentity.IsNavidromeTrack(track))
        {
            if (navidromeService is not null
                && NavidromeTrackIdentity.TryParseTrackPath(track.Path, out var serverId, out _))
            {
                var serverName = navidromeService.GetServerDisplayName(serverId);
                if (!string.IsNullOrWhiteSpace(serverName))
                {
                    return $"Navidrome · {serverName}";
                }
            }

            return "Navidrome";
        }

        return track.IsRemote ? Value(track.Provider) : "本地音乐";
    }

    private static string Value(string? text) => string.IsNullOrWhiteSpace(text) || text == "Unknown" ? "未知" : text;
}

public sealed record TrackPropertyValue(string Label, string Value);
