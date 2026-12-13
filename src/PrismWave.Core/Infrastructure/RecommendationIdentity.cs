using System.Text;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;

namespace PrismWave_WinUI.Infrastructure;

internal static class RecommendationIdentity
{
    private static readonly Regex Separators = new(@"\s*(?:[,，、;/]|\s+&\s+|\s+×\s+|\s+x\s+|\bfeat\.?\s+|\bft\.?\s+|\bwith\s+)\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Featuring = new(@"\s*[\[(]?\b(?:feat|ft)\.?\s+[^\])]*[\])]?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Punctuation = new(@"[^\p{L}\p{Nd}]+");

    private static string Normalize(string value) => Punctuation.Replace(value.Normalize(NormalizationForm.FormKC), "").ToLowerInvariant();
    public static string Primary(string artist) => Separators.Split(artist.Trim(), 2)[0].Trim();
    public static string Artist(string artist) => Normalize(Primary(artist));
    public static string Key(HomeTrackModel song) => Key(song.Title, song.Artist);
    public static string Key(MusicSeed song) => Key(song.Title, song.Artist);
    // Keep version labels (Live, Remix, 伴奏…) in the key. Provider and album names may differ.
    public static string Key(string title, string artist) => Normalize(Featuring.Replace(title, "")) + "|" + Artist(artist);

    // Metadata matches across platforms. A provider ID also catches aliases and renamed tracks on one platform.
    public static string? ProviderKey(string? provider, string? id) => string.IsNullOrWhiteSpace(id)
        ? null : $"id:{OnlineProviderService.NormalizeProvider(provider)}:{id.Trim()}";

    public static IEnumerable<string> Keys(HomeTrackModel song)
    {
        yield return Key(song);
        if (ProviderKey(song.Provider, song.ProviderTrackId) is { } id) yield return id;
    }

    public static bool CanQuery(MusicSeed seed) => Artist(seed.Artist) is not ("" or "unknown" or "unknownartist" or "未知艺术家" or "未知歌手")
        && !string.IsNullOrWhiteSpace(seed.Title) && !seed.Title.Contains("://") && !seed.Artist.Contains("://")
        && !seed.Title.Contains('\\') && !seed.Artist.Contains('\\');

    public static IEnumerable<string> Genres(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) yield break;
        foreach (var item in value.Split([';', ',', '、', '，'], StringSplitOptions.RemoveEmptyEntries))
        {
            var id = Normalize(item) switch
            {
                "pop" or "popmusic" or "mandopop" or "cantopop" or "cpop" or "jpop" or "kpop" or "流行" or "华语流行" or "流行音乐" => "pop",
                "rock" or "摇滚" or "搖滾" or "alternativerock" or "hardrock" => "rock",
                "electronic" or "edm" or "electronica" or "dance" or "电子" or "電音" or "电音" => "electronic",
                "indie" or "indiepop" or "indierock" or "独立" or "獨立" => "indie",
                "hiphop" or "rap" or "嘻哈" or "说唱" or "說唱" => "hiphop",
                "rnb" or "rb" or "rhythmandblues" or "节奏布鲁斯" => "rnb",
                "jazz" or "爵士" or "爵士乐" => "jazz",
                "ambient" or "氛围" or "环境音乐" or "氛圍" => "ambient",
                _ => null
            };
            if (id is not null) yield return id;
        }
    }
}
