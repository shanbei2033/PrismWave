using System.Text;
using System.Text.RegularExpressions;

namespace PrismWave_WinUI.Models;

/// <summary>Split performance credits for the index only. Preserve the displayed and stored credit.</summary>
public static partial class ArtistCredits
{
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\s*(?:[,、;|](?!\s*(?:the (?:creator|producer)|jr\.?|sr\.?)(?:$|[,;]))|\s+[&×x]\s+|\s+(?:feat(?:uring)?|ft|vs)\.?\s+|(?<!\bAC)/|/(?!DC\b))\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    [GeneratedRegex(@"[\[(]\s*(?:feat(?:uring)?|ft)\.?\s+([^\])]+)[\])]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Featured();

    public static string Normalize(string? credit) => Spaces().Replace((credit ?? string.Empty)
        .Normalize(NormalizationForm.FormKC).Trim(), " ");

    public static string[] Names(string? credit)
    {
        var value = Normalize(credit);
        if (value.Length == 0) return ["Unknown Artist"];
        if (value.IndexOfAny([',', '、', ';', '|', '/', ' ', '(', '[']) < 0) return [value];
        var names = Separators().Split(Featured().Replace(value, ", $1"))
            .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return names.Length == 0 ? [value] : names;
    }

    public static string Primary(string? credit) => Names(credit)[0];
}
