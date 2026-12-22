namespace PrismWave_WinUI.Models;

public sealed record OnlineProviderTrackModel(
    string Provider,
    string ProviderTrackId,
    string Title,
    string Artist,
    string Album,
    double DurationSeconds,
    string? CoverUrl = null,
    string? DirectAudioUrl = null,
    string? Genre = null,
    IReadOnlyList<string>? TitleAliases = null,
    IReadOnlyList<string>? ArtistAliases = null,
    IReadOnlyList<string>? AlbumAliases = null)
{
    public string Descriptor =>
        $"online://{Provider.ToLowerInvariant()}/{Uri.EscapeDataString(ProviderTrackId)}";

    public string ProviderLabel => Provider.ToLowerInvariant() switch
    {
        "audius" => "Audius",
        "netease" => "NetEase",
        "kuwo" => "Kuwo",
        "migu" => "Migu",
        "qq" => "QQ Music",
        "kugou" => "Kugou",
        "taihe" => "Taihe",
        _ => Provider
    };
}
