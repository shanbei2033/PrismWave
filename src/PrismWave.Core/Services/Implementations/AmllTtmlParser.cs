using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

internal static class AmllTtmlParser
{
    private static readonly XNamespace Tt = "http://www.w3.org/ns/ttml";
    private static readonly XNamespace Itunes = "http://music.apple.com/lyric-ttml-internal";
    private static readonly XNamespace XmlNs = XNamespace.Xml;

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 1_048_576,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true
    };

    private static readonly Regex TranslationWhitespaceRegex = new(
        @"[ \r\n\t]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static LyricsDocumentModel Parse(string xml) => Parse(xml, "AMLL");

    public static LyricsDocumentModel Parse(string xml, string provider)
    {
        // Bound nesting and node/attribute allocation before materialising the tree.
        using (var scan = XmlReader.Create(new StringReader(xml), Settings))
        {
            var budget = 100_000;
            while (scan.Read())
                if (scan.Depth > 32 || (budget -= 1 + scan.AttributeCount) < 0)
                    throw new XmlException("TTML complexity limit exceeded.");
        }

        using var reader = XmlReader.Create(new StringReader(xml), Settings);
        var root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
        if (root.Name != Tt + "tt" || root.Element(Tt + "body") is not { } body)
            throw new XmlException("Missing TTML body.");

        var headTranslations = ExtractHeadTranslations(root.Element(Tt + "head"));

        var lines = new List<LyricLineModel>();
        foreach (var p in body.Descendants(Tt + "p"))
        {
            if (p.AncestorsAndSelf().Any(IsSecondary) || Time(p, "begin") is not double start) continue;
            var end = Time(p, "end");
            if (p.Attribute("end") != null && (end is null || end <= start)) continue;

            var text = new StringBuilder();
            var segments = new List<LyricSegmentModel>();
            var untimed = new StringBuilder();
            var invalid = false;
            string? inlineTranslation = null;
            var inlineTranslationPriority = -1;

            void Visit(XElement container)
            {
                foreach (var node in container.Nodes())
                {
                    if (node is XText value)
                    {
                        if (string.IsNullOrWhiteSpace(value.Value) && value.Value.Contains('\n')) continue;
                        text.Append(value.Value);
                        untimed.Append(value.Value);
                    }
                    else if (node is XElement span && span.Name == Tt + "span")
                    {
                        if (IsTranslationSpan(span))
                        {
                            var candidate = NormalizeTranslationText(span.Value);
                            if (candidate.Length > 0)
                            {
                                var priority = GetLanguagePriority(ReadLangAttribute(span));
                                if (inlineTranslation is null || priority > inlineTranslationPriority)
                                {
                                    inlineTranslation = candidate;
                                    inlineTranslationPriority = priority;
                                }
                            }

                            continue;
                        }

                        if (IsSecondary(span)) continue;

                        if (span.Elements(Tt + "span").Any(child => !IsSecondary(child)))
                        {
                            Visit(span);
                            continue;
                        }

                        var word = string.Concat(span.Nodes().OfType<XText>().Select(t => t.Value));
                        text.Append(word);
                        if (string.IsNullOrWhiteSpace(word) || Time(span, "begin") is not double from
                            || Time(span, "end") is not double to || from < start || to <= from || to > end
                            || (segments.Count > 0 && (from < segments[^1].StartSeconds || to < segments[^1].EndSeconds)))
                        {
                            untimed.Append(word);
                            continue;
                        }

                        // A partly untimed lyric must not shift the reveal onto a different word.
                        invalid |= untimed.ToString().Any(char.IsLetterOrDigit);
                        segments.Add(new(from, to, untimed + word));
                        untimed.Clear();
                    }
                }
            }

            Visit(p);
            if (string.IsNullOrWhiteSpace(text.ToString())) continue;
            if (invalid || untimed.ToString().Any(char.IsLetterOrDigit)) segments.Clear();
            if (segments.Count > 0 && untimed.Length > 0)
                segments[^1] = segments[^1] with { Text = segments[^1].Text + untimed };

            var itunesKey = p.Attribute(Itunes + "key")?.Value?.Trim();
            string? resolvedTranslation = inlineTranslation;
            if (resolvedTranslation is null
                && !string.IsNullOrEmpty(itunesKey)
                && headTranslations.TryGetValue(itunesKey, out var headEntry))
            {
                resolvedTranslation = headEntry.Text;
            }

            var label = FormattableString.Invariant($"{(int)start / 60:00}:{(int)start % 60:00}");
            lines.Add(new(start, label, text.ToString(), segments, resolvedTranslation) { HighlightWholeLine = segments.Count == 0 });
        }

        return new(lines.OrderBy(line => line.TimeSeconds).ToArray(), "online", provider, true);
    }

    private static bool IsItunesMetadataElement(XElement element, string localName) =>
        element.Name.LocalName == localName
        && (element.Name.Namespace == Itunes
            || element.Name.Namespace == Tt
            || element.Name.Namespace == XNamespace.None);

    private static Dictionary<string, (int Priority, string Text)> ExtractHeadTranslations(XElement? head)
    {
        var map = new Dictionary<string, (int Priority, string Text)>(StringComparer.Ordinal);
        if (head is null)
        {
            return map;
        }

        foreach (var translation in head.Descendants().Where(e => IsItunesMetadataElement(e, "translation")))
        {
            var type = translation.Attribute("type")?.Value?.Trim();
            if (!string.IsNullOrEmpty(type)
                && !string.Equals(type, "subtitle", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(type, "translation", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var priority = GetLanguagePriority(ReadLangAttribute(translation));
            foreach (var textElement in translation.Elements().Where(e => IsItunesMetadataElement(e, "text")))
            {
                var forKey = textElement.Attribute("for")?.Value?.Trim();
                if (string.IsNullOrEmpty(forKey))
                {
                    continue;
                }

                var translated = NormalizeTranslationText(textElement.Value);
                if (translated.Length == 0)
                {
                    continue;
                }

                if (!map.TryGetValue(forKey, out var existing) || priority > existing.Priority)
                {
                    map[forKey] = (priority, translated);
                }
            }
        }

        return map;
    }

    private static string? ReadLangAttribute(XElement element) =>
        element.Attribute(XmlNs + "lang")?.Value ?? element.Attribute("lang")?.Value;

    private static int GetLanguagePriority(string? lang)
    {
        var normalized = lang?.Trim().ToLowerInvariant().Replace('_', '-') ?? string.Empty;
        if (normalized.StartsWith("zh-hans", StringComparison.Ordinal)
            || normalized is "zh-cn" or "zh-sg")
        {
            return 4;
        }

        if (normalized.StartsWith("zh", StringComparison.Ordinal))
        {
            return 3;
        }

        if (normalized.Length == 0)
        {
            return 2;
        }

        return 1;
    }

    private static string NormalizeTranslationText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        return TranslationWhitespaceRegex.Replace(raw, " ").Trim();
    }

    private static bool IsTranslationSpan(XElement element) => element.Attributes().Any(a =>
        a.Name.LocalName == "role" && a.Value is "x-translation" or "translation");

    private static bool IsSecondary(XElement element) => element.Attributes().Any(a =>
        a.Name.LocalName == "role" && a.Value is not ("main" or "x-main" or "lead"));

    private static double? Time(XElement node, string attribute)
    {
        var value = (string?)node.Attribute(attribute);
        if (value is null or { Length: > 32 }) return null;
        // AMLL also emits bare seconds and m:ss.fff, all on the song clock.
        var match = Regex.Match(value, @"\A(?:(?:(?:(\d+):)?(\d+):([0-5]\d(?:\.\d+)?))|(\d+(?:\.\d+)?)(ms|s|m|h)?)\z",
            RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        double Part(int index) => match.Groups[index].Success
            ? double.Parse(match.Groups[index].Value, CultureInfo.InvariantCulture) : 0;
        if (match.Groups[1].Success && Part(2) >= 60) return null;
        var seconds = Part(1) * 3600 + Part(2) * 60 + Part(3) + Part(4) * (match.Groups[5].Value switch
        {
            "ms" => .001, "m" => 60, "h" => 3600, _ => 1
        });
        return seconds <= 86400 ? seconds : null;
    }
}
