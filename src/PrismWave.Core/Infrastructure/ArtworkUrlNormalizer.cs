using System.Globalization;
using System.Text.RegularExpressions;

namespace PrismWave_WinUI.Infrastructure;

/// <summary>
/// Single-source-of-truth HD artwork URL normalizer shared by Core, WinUI, and Avalonia.
/// Upgrades known low-resolution public cover CDN URLs without downgrading already-HD URLs
/// and without mutating signed or authenticated query URLs.
/// </summary>
public static partial class ArtworkUrlNormalizer
{
    private const int AppleTargetPixels = 1200;
    private const int NetEaseMinFullResPixels = 1000;

    private static readonly string[] ForbiddenSigningParams =
    [
        "auth_key",
        "token",
        "sign",
        "t",
        "e",
        "wsSecret"
    ];

    /// <summary>
    /// Upgrades known music cover CDN URLs to high-resolution equivalents while preserving
    /// already-HD URLs, signed URLs, and unknown/local URLs verbatim.
    /// </summary>
    public static string UpgradeToHd(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return url ?? string.Empty;
        }

        var trimmed = url.Trim();
        var candidate = trimmed.StartsWith("//", StringComparison.Ordinal)
            ? $"https:{trimmed}"
            : trimmed;

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed))
        {
            return url;
        }

        if (!IsSupportedScheme(parsed.Scheme)
            || !string.IsNullOrEmpty(parsed.UserInfo)
            || !string.IsNullOrEmpty(parsed.Fragment)
            || !IsDefaultPort(parsed))
        {
            return url;
        }

        var host = parsed.Host;
        if (string.IsNullOrEmpty(host) || !IsKnownArtworkCdn(host))
        {
            return url;
        }

        var query = parsed.Query;
        var path = parsed.AbsolutePath;

        // NetEase: strictly strip small ?param=WxH(&quality=...) only when no signing or extra params exist.
        if (IsNetEaseHost(host))
        {
            if (!string.IsNullOrEmpty(query))
            {
                if (ContainsSigningParameter(query))
                {
                    return url;
                }

                var paramMatch = NetEaseResizeQueryRegex().Match(query);
                if (!paramMatch.Success)
                {
                    return url;
                }

                if (!int.TryParse(paramMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var width)
                    || !int.TryParse(paramMatch.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var height))
                {
                    return url;
                }

                if (Math.Min(width, height) < NetEaseMinFullResPixels)
                {
                    return BuildHttpsUrl(host, path, string.Empty);
                }

                return BuildHttpsUrl(host, path, query);
            }

            return BuildHttpsUrl(host, path, string.Empty);
        }

        // QQ artwork: allow HD upgrade when query is empty or strictly ?max_age=<digits>.
        if (IsQqArtworkHost(host))
        {
            if (!string.IsNullOrEmpty(query) && !QqMaxAgeQueryRegex().IsMatch(query))
            {
                return url;
            }

            var upgradedPath = QqThumbRegex().Replace(path, "T00$1R800x800");
            return BuildHttpsUrl(host, upgradedPath, query);
        }

        // Never rewrite other non-NetEase URLs carrying query strings (protects signed URLs and prevents duplicate params).
        if (!string.IsNullOrEmpty(query))
        {
            return url;
        }

        if (IsAppleArtworkHost(host) && path.StartsWith("/image/thumb/", StringComparison.OrdinalIgnoreCase))
        {
            var match = AppleThumbRegex().Match(path);
            if (match.Success
                && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var width)
                && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var height)
                && Math.Max(width, height) < AppleTargetPixels)
            {
                var upgradedPath = string.Concat(path.AsSpan(0, match.Index), "/1200x1200bb.jpg");
                return BuildHttpsUrl(host, upgradedPath, string.Empty);
            }

            return BuildHttpsUrl(host, path, string.Empty);
        }

        if (IsDeezerApiHost(host) && DeezerAlbumImagePathRegex().IsMatch(path))
        {
            return BuildHttpsUrl(host, path, "?size=xl");
        }

        if (IsDzcdnHost(host))
        {
            var upgradedPath = DzcdnThumbRegex().Replace(path, "/1000x1000-");
            return BuildHttpsUrl(host, upgradedPath, string.Empty);
        }

        if (IsKugouHost(host))
        {
            var upgradedPath = KugouStdMusicThumbRegex().Replace(path, "/stdmusic/480/");
            upgradedPath = KugouSizePlaceholderRegex().Replace(upgradedPath, "/480/");
            return BuildHttpsUrl(host, upgradedPath, string.Empty);
        }

        if (IsKuwoHost(host))
        {
            var upgradedPath = KuwoThumbRegex().Replace(path, "/star/albumcover/500/");
            return BuildHttpsUrl(host, upgradedPath, string.Empty);
        }

        return url;
    }

    /// <summary>
    /// Upgrades a <see cref="Uri"/> to its HD cover equivalent when applicable.
    /// </summary>
    public static Uri UpgradeToHd(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri)
        {
            return uri;
        }

        var upgraded = UpgradeToHd(uri.OriginalString);
        if (string.Equals(upgraded, uri.OriginalString, StringComparison.Ordinal))
        {
            return uri;
        }

        return Uri.TryCreate(upgraded, UriKind.Absolute, out var next) ? next : uri;
    }

    private static bool IsSupportedScheme(string scheme) =>
        scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
        || scheme.Equals("http", StringComparison.OrdinalIgnoreCase);

    private static bool IsDefaultPort(Uri uri) =>
        uri.IsDefaultPort
        || uri.Port == -1
        || (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) && uri.Port == 443)
        || (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && uri.Port == 80);

    private static bool IsKnownArtworkCdn(string host) =>
        IsAppleArtworkHost(host)
        || IsNetEaseHost(host)
        || IsQqArtworkHost(host)
        || IsDeezerApiHost(host)
        || IsDzcdnHost(host)
        || IsKugouHost(host)
        || IsKuwoHost(host);

    private static bool IsAppleArtworkHost(string host) =>
        host.EndsWith(".mzstatic.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsNetEaseHost(string host) =>
        host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase);

    private static bool IsQqArtworkHost(string host) =>
        host.Equals("y.gtimg.cn", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".gtimg.cn", StringComparison.OrdinalIgnoreCase)
        || host.Equals("y.qq.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsDeezerApiHost(string host) =>
        host.Equals("api.deezer.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsDzcdnHost(string host) =>
        host.EndsWith(".dzcdn.net", StringComparison.OrdinalIgnoreCase);

    private static bool IsKugouHost(string host) =>
        host.EndsWith(".kugou.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsKuwoHost(string host) =>
        host.EndsWith(".kuwo.cn", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsSigningParameter(string query)
    {
        var span = query.AsSpan();
        if (span.Length > 0 && span[0] == '?')
        {
            span = span[1..];
        }

        while (!span.IsEmpty)
        {
            var amp = span.IndexOf('&');
            var segment = amp < 0 ? span : span[..amp];
            var eq = segment.IndexOf('=');
            var key = eq < 0 ? segment : segment[..eq];

            foreach (var forbidden in ForbiddenSigningParams)
            {
                if (key.Equals(forbidden.AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (amp < 0)
            {
                break;
            }

            span = span[(amp + 1)..];
        }

        return false;
    }

    private static string BuildHttpsUrl(string host, string path, string query) =>
        $"https://{host}{path}{query}";

    [GeneratedRegex(@"/(\d{2,4})x(\d{2,4})bb(?:-\d+)?\.(?:jpe?g|png|webp)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AppleThumbRegex();

    [GeneratedRegex(@"^\?param=(\d{1,5})y(\d{1,5})(?:&quality=\d{1,3})?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NetEaseResizeQueryRegex();

    [GeneratedRegex(@"T00([12])R(?:68|90|120|150|180|300|500)x\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QqThumbRegex();

    [GeneratedRegex(@"^\?max_age=\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QqMaxAgeQueryRegex();

    [GeneratedRegex(@"^/album/\d+/image$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeezerAlbumImagePathRegex();

    [GeneratedRegex(@"/(?:56|120|250|500)x\d+-", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DzcdnThumbRegex();

    [GeneratedRegex(@"/stdmusic/(?:100|150|200|240|400|\{size\}|%7Bsize%7D)/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KugouStdMusicThumbRegex();

    [GeneratedRegex(@"/(?:\{size\}|%7Bsize%7D)/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KugouSizePlaceholderRegex();

    [GeneratedRegex(@"/star/albumcover/(?:70|100|120|150|240|300)/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KuwoThumbRegex();
}
