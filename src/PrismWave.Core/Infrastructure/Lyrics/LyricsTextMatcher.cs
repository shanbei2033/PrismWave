using System.Text;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Infrastructure.Lyrics;

/// <summary>
/// Cross-platform lyrics and catalog text matching utilities ported from GlowMusic/PrismFlow:
/// NFKC + Traditional-to-Simplified folding, 37 timing-shift edition tags with ASCII word boundaries,
/// cover/tribute noise detection, artist compatibility, fuzzy similarity, and the rich word-sync quality gate.
/// </summary>
public static partial class LyricsTextMatcher
{
    /// <summary>
    /// GlowMusic's 37 timing-shift edition tags that change song pacing or lyric alignment.
    /// </summary>
    public static IReadOnlyList<string> TimingShiftEditionTags { get; } =
    [
        "live", "现场", "演唱会", "音乐节", "concert", "remix", "伴奏",
        "instrumental", "karaoke", "off vocal", "less vocal", "backing track",
        "cover", "翻唱", "acoustic", "unplugged", "demo", "radio edit",
        "extended", "tv size", "tv-size", "tv ver", "short ver", "movie ver",
        "sped up", "slowed", "加快", "慢速", "dj版", "dj", "nightcore",
        "1.2x", "0.8x", "片段", "串烧", "铃声", "纯享"
    ];

    /// <summary>
    /// Strips parenthetical/bracketed decorations and trailing featuring clauses to extract the core title.
    /// </summary>
    public static string CoreTitle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var output = ParenBracketRegex().Replace(value, " ");
        output = SquareBracketRegex().Replace(output, " ");
        output = FeatTailRegex().Replace(output, " ");
        return WhitespaceRegex().Replace(output, " ").Trim();
    }

    /// <summary>
    /// Applies NFKC + Traditional-to-Simplified folding, strips bracketed edition clauses,
    /// and retains only Unicode letters and digits.
    /// </summary>
    public static string NormalizeFull(string? value)
    {
        var canonical = Canonical(value);
        if (canonical.Length == 0)
        {
            return string.Empty;
        }

        var stripped = EditionBracketStripRegex().Replace(canonical, string.Empty);
        var builder = new StringBuilder(stripped.Length);
        foreach (var ch in stripped)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Computes the normalized lookup key from the stripped core title (falling back to the full title if blank).
    /// </summary>
    public static string NormalizeKey(string? value)
    {
        var core = CoreTitle(value);
        return NormalizeFull(string.IsNullOrWhiteSpace(core) ? value : core);
    }

    /// <summary>
    /// Checks whether <paramref name="haystack"/> contains <paramref name="keyword"/> using strict ASCII
    /// alphanumeric word-boundary checks so e.g. "demo" never matches "Demon Slayer" and "dj" never matches "adjacent".
    /// </summary>
    public static bool ContainsEditionKeyword(string? haystack, string? keyword)
    {
        if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(keyword))
        {
            return false;
        }

        var hay = Canonical(haystack);
        var needle = Canonical(keyword);
        return ContainsEditionKeywordNormalized(hay, needle);
    }

    /// <summary>
    /// Extracts canonical version/edition tag buckets (live, instrumental, remix, acoustic, karaoke, cover, cut, alt).
    /// </summary>
    public static IReadOnlySet<string> ExtractVersionTags(string? value)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        var norm = Canonical(value);
        if (norm.Length == 0)
        {
            return tags;
        }

        if (ContainsEditionKeywordNormalized(norm, "live")
            || ContainsEditionKeywordNormalized(norm, "concert")
            || LiveJaZhRegex().IsMatch(norm))
        {
            tags.Add("live");
        }

        if (ContainsEditionKeywordNormalized(norm, "instrumental")
            || ContainsEditionKeywordNormalized(norm, "off vocal")
            || ContainsEditionKeywordNormalized(norm, "less vocal")
            || ContainsEditionKeywordNormalized(norm, "backing track")
            || InstJaZhRegex().IsMatch(norm))
        {
            tags.Add("instrumental");
        }

        if (ContainsEditionKeywordNormalized(norm, "remix")
            || RemixJaZhRegex().IsMatch(norm))
        {
            tags.Add("remix");
        }

        if (ContainsEditionKeywordNormalized(norm, "acoustic")
            || ContainsEditionKeywordNormalized(norm, "unplugged")
            || AcousticJaZhRegex().IsMatch(norm))
        {
            tags.Add("acoustic");
        }

        if (ContainsEditionKeywordNormalized(norm, "karaoke")
            || norm.Contains("カラオケ", StringComparison.Ordinal))
        {
            tags.Add("karaoke");
        }

        if (ContainsEditionKeywordNormalized(norm, "cover")
            || CoverZhRegex().IsMatch(norm))
        {
            tags.Add("cover");
        }

        if (ContainsEditionKeywordNormalized(norm, "tv size")
            || ContainsEditionKeywordNormalized(norm, "tv-size")
            || ContainsEditionKeywordNormalized(norm, "tv ver")
            || ContainsEditionKeywordNormalized(norm, "short ver")
            || ContainsEditionKeywordNormalized(norm, "movie ver")
            || ContainsEditionKeywordNormalized(norm, "radio edit")
            || ContainsEditionKeywordNormalized(norm, "extended")
            || ContainsEditionKeywordNormalized(norm, "demo"))
        {
            tags.Add("cut");
        }

        if (ContainsEditionKeywordNormalized(norm, "dj")
            || ContainsEditionKeywordNormalized(norm, "dj版")
            || ContainsEditionKeywordNormalized(norm, "sped up")
            || ContainsEditionKeywordNormalized(norm, "slowed")
            || ContainsEditionKeywordNormalized(norm, "nightcore")
            || ContainsEditionKeywordNormalized(norm, "1.2x")
            || ContainsEditionKeywordNormalized(norm, "0.8x")
            || AltZhRegex().IsMatch(norm))
        {
            tags.Add("alt");
        }

        return tags;
    }

    /// <summary>
    /// Returns true if <paramref name="candidateMeta"/> contains a timing-shift edition tag
    /// that is NOT present in the reference track title/album.
    /// </summary>
    public static bool HasMismatchedEditionTag(string? trackTitle, string? trackAlbum, string? candidateMeta)
    {
        var refLow = Canonical($"{trackTitle} {trackAlbum}");
        var candLow = Canonical(candidateMeta);
        if (candLow.Length == 0)
        {
            return false;
        }

        foreach (var tag in TimingShiftEditionTags)
        {
            if (ContainsEditionKeywordNormalized(candLow, tag) && !ContainsEditionKeywordNormalized(refLow, tag))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns true if any of the supplied title, album, or artist strings denote cover, tribute,
    /// karaoke, instrumental, remix, nightcore, or music-box noise.
    /// </summary>
    public static bool IsCoverOrTributeNoise(string? title, string? album = null, string? artist = null)
    {
        return MatchesNoise(title) || MatchesNoise(album) || MatchesNoise(artist);

        static bool MatchesNoise(string? text)
        {
            var norm = Canonical(text);
            return norm.Length > 0 && CoverNoiseRegex().IsMatch(norm);
        }
    }

    /// <summary>
    /// Computes normalized similarity in [0.0, 1.0] using exact/containment ratio or Levenshtein distance.
    /// </summary>
    public static double TextSimilarity(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
        {
            return 0.0;
        }

        var left = NormalizeFull(first);
        var right = NormalizeFull(second);
        if (left.Length == 0 || right.Length == 0)
        {
            return 0.0;
        }

        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return 1.0;
        }

        double maxLen = Math.Max(left.Length, right.Length);
        if (left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal))
        {
            return Math.Min(left.Length, right.Length) / maxLen;
        }

        var distance = LevenshteinDistance(left, right);
        return Math.Max(0.0, 1.0 - distance / maxLen);
    }

    /// <summary>
    /// Returns true when two artist strings represent compatible or overlapping artist entities
    /// across Traditional/Simplified Chinese, parenthetical aliases, mixed CJK/Latin names, and collaboration lists.
    /// </summary>
    public static bool AreArtistsCompatible(string? rawWanted, string? rawFound)
    {
        var wanted = NormalizeFull(rawWanted);
        var found = NormalizeFull(rawFound);
        if (wanted.Length == 0 || found.Length == 0)
        {
            return true;
        }

        if (string.Equals(wanted, found, StringComparison.Ordinal))
        {
            return true;
        }

        if (Math.Min(wanted.Length, found.Length) >= 2
            && (found.Contains(wanted, StringComparison.Ordinal)
                || wanted.Contains(found, StringComparison.Ordinal)))
        {
            return true;
        }

        var wantedAliases = ExpandArtistAliases(rawWanted!);
        var foundAliases = ExpandArtistAliases(rawFound!);
        foreach (var wa in wantedAliases)
        {
            if (foundAliases.Contains(wa))
            {
                return true;
            }
        }

        var wTokens = SplitNormalizedArtistTokens(rawWanted!);
        var fTokens = SplitNormalizedArtistTokens(rawFound!);
        foreach (var wt in wTokens)
        {
            foreach (var ft in fTokens)
            {
                if (string.Equals(ft, wt, StringComparison.Ordinal))
                {
                    return true;
                }

                if (wt.Length >= 2
                    && ft.Length >= 2
                    && (ft.Contains(wt, StringComparison.Ordinal)
                        || wt.Contains(ft, StringComparison.Ordinal)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Rich word-synced lyrics quality gate preventing sparse 2-line credit/preview word hits
    /// from outranking complete full-song lyrics.
    /// Requires <c>HasTimedSegments &amp;&amp; Lines.Count &gt;= 6 &amp;&amp; wordCoverage &gt;= 0.55 &amp;&amp; totalWords &gt;= 20</c>.
    /// </summary>
    public static bool IsRichWordHit(LyricsDocumentModel? doc)
    {
        if (doc is null || !doc.HasTimedSegments || doc.Lines.Count < 6)
        {
            return false;
        }

        var wordLines = 0;
        var totalWords = 0;
        foreach (var line in doc.Lines)
        {
            if (!line.HasTimedSegments || line.HighlightWholeLine)
            {
                continue;
            }

            var lineWords = 0;
            foreach (var segment in line.TimedSegments)
            {
                if (!string.IsNullOrWhiteSpace(segment.Text))
                {
                    lineWords++;
                }
            }

            if (lineWords > 0)
            {
                wordLines++;
                totalWords += lineWords;
            }
        }

        var wordCoverage = (double)wordLines / doc.Lines.Count;
        return wordCoverage >= 0.55 && totalWords >= 20;
    }

    private static string Canonical(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var folded = ChineseScriptNormalizer.NormalizeNfkcSimplified(value)
            .Replace('\u2018', '\'')
            .Replace('\u2019', '\'')
            .ToLowerInvariant()
            .Trim();
        return WhitespaceRegex().Replace(folded, " ");
    }

    private static bool IsAsciiAlnum(char ch) =>
        ch is (>= '0' and <= '9') or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');

    private static bool ContainsEditionKeywordNormalized(string haystackLower, string keywordLower)
    {
        if (haystackLower.Length == 0 || keywordLower.Length == 0 || haystackLower.Length < keywordLower.Length)
        {
            return false;
        }

        var checkLeft = IsAsciiAlnum(keywordLower[0]);
        var checkRight = IsAsciiAlnum(keywordLower[^1]);
        var maxStart = haystackLower.Length - keywordLower.Length;

        for (var start = 0; start <= maxStart; start++)
        {
            if (!haystackLower.AsSpan(start, keywordLower.Length).SequenceEqual(keywordLower.AsSpan()))
            {
                continue;
            }

            var end = start + keywordLower.Length;
            var leftOk = !checkLeft || start == 0 || !IsAsciiAlnum(haystackLower[start - 1]);
            if (!leftOk)
            {
                continue;
            }

            bool rightOk;
            if (!checkRight || end == haystackLower.Length || !IsAsciiAlnum(haystackLower[end]))
            {
                rightOk = true;
            }
            else if (string.Equals(keywordLower, "remaster", StringComparison.Ordinal)
                && end + 2 <= haystackLower.Length
                && haystackLower[end] == 'e'
                && haystackLower[end + 1] == 'd')
            {
                rightOk = end + 2 == haystackLower.Length || !IsAsciiAlnum(haystackLower[end + 2]);
            }
            else if (keywordLower.EndsWith(" ver", StringComparison.Ordinal)
                && end + 4 <= haystackLower.Length
                && haystackLower.AsSpan(end, 4).SequenceEqual("sion".AsSpan()))
            {
                rightOk = end + 4 == haystackLower.Length || !IsAsciiAlnum(haystackLower[end + 4]);
            }
            else
            {
                rightOk = false;
            }

            if (rightOk)
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<string> ExpandArtistAliases(string rawArtist)
    {
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in ArtistSeparatorRegex().Split(rawArtist))
        {
            var trimmed = part.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var full = NormalizeFull(trimmed);
            if (full.Length > 0)
            {
                aliases.Add(full);
            }

            var stripped = BracketedSegmentRegex().Replace(trimmed, " ").Trim();
            if (stripped.Length > 0 && !string.Equals(stripped, trimmed, StringComparison.Ordinal))
            {
                var normStripped = NormalizeFull(stripped);
                if (normStripped.Length > 0)
                {
                    aliases.Add(normStripped);
                }

                foreach (Match match in BracketedSegmentRegex().Matches(trimmed))
                {
                    if (match.Value.Length > 2)
                    {
                        var inner = NormalizeFull(match.Value[1..^1]);
                        if (inner.Length > 0)
                        {
                            aliases.Add(inner);
                        }
                    }
                }
            }

            var canonicalPart = Canonical(trimmed);
            if (ChineseScriptNormalizer.ContainsCjk(canonicalPart) && ContainsAsciiLetter(canonicalPart))
            {
                var cjkOnly = new StringBuilder();
                var latinOnly = new StringBuilder();
                foreach (var ch in canonicalPart)
                {
                    if (ch is (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF') or (>= '\uAC00' and <= '\uD7AF'))
                    {
                        cjkOnly.Append(ch);
                    }
                    else if (IsAsciiAlnum(ch))
                    {
                        latinOnly.Append(ch);
                    }
                }

                if (cjkOnly.Length >= 2)
                {
                    aliases.Add(cjkOnly.ToString());
                }

                if (latinOnly.Length >= 2)
                {
                    aliases.Add(latinOnly.ToString());
                }
            }
        }

        return aliases;
    }

    private static List<string> SplitNormalizedArtistTokens(string rawArtist)
    {
        var tokens = new List<string>();
        foreach (var segment in ArtistSeparatorRegex().Split(rawArtist))
        {
            var normalized = NormalizeFull(segment);
            if (normalized.Length > 0)
            {
                tokens.Add(normalized);
            }
        }

        return tokens;
    }

    private static bool ContainsAsciiLetter(string value)
    {
        foreach (var ch in value)
        {
            if (ch is >= 'a' and <= 'z')
            {
                return true;
            }
        }

        return false;
    }

    private static int LevenshteinDistance(string a, string b)
    {
        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        if (a.Length > 160 || b.Length > 160)
        {
            return Math.Abs(a.Length - b.Length) + Math.Max(a.Length, b.Length) / 2;
        }

        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            prev[j] = j;
        }

        for (var i = 0; i < a.Length; i++)
        {
            cur[0] = i + 1;
            for (var j = 0; j < b.Length; j++)
            {
                var cost = a[i] == b[j] ? 0 : 1;
                cur[j + 1] = Math.Min(Math.Min(cur[j] + 1, prev[j + 1] + 1), prev[j] + cost);
            }

            (prev, cur) = (cur, prev);
        }

        return prev[b.Length];
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\s*[（(][^）)]*[）)]\s*")]
    private static partial Regex ParenBracketRegex();

    [GeneratedRegex(@"\s*[【\[][^】\]]*[】\]]\s*")]
    private static partial Regex SquareBracketRegex();

    [GeneratedRegex(@"\s*(?:-|/)?\s*(?:feat\.?|ft\.?|with)\s+.+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeatTailRegex();

    [GeneratedRegex(@"[（(\[][^）)\]]*?(?:live|remaster|版|伴奏|纯音乐|翻唱)[^）)\]]*?[）)\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditionBracketStripRegex();

    [GeneratedRegex(@"\([^()]*\)|\[[^\[\]]*\]|（[^（）]*）|【[^【】]*】|「[^「」]*」|『[^『』]*』")]
    private static partial Regex BracketedSegmentRegex();

    [GeneratedRegex(@"\s+(?:feat\.?|ft\.?|featuring|with|x|and)\s+|[、,，;；/\\&＆~～×]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArtistSeparatorRegex();

    [GeneratedRegex(@"现场|演唱会|音乐节|ライヴ|ライブ")]
    private static partial Regex LiveJaZhRegex();

    [GeneratedRegex(@"伴奏|纯音乐|純音楽|纯伴奏")]
    private static partial Regex InstJaZhRegex();

    [GeneratedRegex(@"混音|リミックス")]
    private static partial Regex RemixJaZhRegex();

    [GeneratedRegex(@"不插电|アコースティック")]
    private static partial Regex AcousticJaZhRegex();

    [GeneratedRegex(@"翻唱|翻奏")]
    private static partial Regex CoverZhRegex();

    [GeneratedRegex(@"加速|加快|降调|慢速|片段|串烧|铃声|纯享")]
    private static partial Regex AltZhRegex();

    [GeneratedRegex(@"(?:\b(?:cover|covers|tribute|karaoke|instrumental|remix(?:ed|es)?|remixes|sped\s*up|slowed|nightcore|8-?bit|lullaby|piano\s+version|backing\s+track)\b|翻唱|伴奏|纯音乐|消音|原声伴奏|致敬|八音盒)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CoverNoiseRegex();
}
