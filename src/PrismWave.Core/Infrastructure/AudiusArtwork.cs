using System.Text.Json;

namespace PrismWave_WinUI.Infrastructure;

/// <summary>Keeps Audius search metadata out of persisted cover URLs.</summary>
public static class AudiusArtwork
{
    private const int MaximumEntries = 1024;
    private const int MaximumMirrors = 6;
    private static readonly string[] Sizes = ["1000x1000", "480x480", "150x150"];
    private static readonly Uri[] FallbackNodes =
    [
        new("https://v.monophonic.digital/"),
        new("https://validator.soundmaxx.xyz/"),
        new("https://cn0.mainnet.audiusindex.org/")
    ];

    private sealed record Artwork(Uri?[] Images, Uri[] Mirrors);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Artwork> Index = new(StringComparer.Ordinal);
    private static readonly Queue<string> InsertionOrder = new();

    internal static string? Parse(JsonElement artwork)
    {
        if (artwork.ValueKind != JsonValueKind.Object) return null;

        var images = new Uri?[Sizes.Length];
        for (var i = 0; i < Sizes.Length; i++)
        {
            if (artwork.TryGetProperty(Sizes[i], out var value)) images[i] = ReadUrl(value);
        }

        var source = images.FirstOrDefault(image => image is not null);
        if (source is null) return null;

        var entry = new Artwork(images, ReadMirrors(artwork, source));
        var key = source.AbsoluteUri;
        lock (Gate)
        {
            if (!Index.ContainsKey(key))
            {
                if (Index.Count == MaximumEntries) Index.Remove(InsertionOrder.Dequeue());
                InsertionOrder.Enqueue(key);
            }
            Index[key] = entry;
        }
        return source.OriginalString;
    }

    /// <summary>Returns the original URL first, then same-size replicas before smaller images.</summary>
    public static IReadOnlyList<Uri> GetCandidates(Uri source)
    {
        if (!source.IsAbsoluteUri || source.Scheme is not ("https" or "http") || source.UserInfo.Length != 0)
            return [source];

        Artwork? entry;
        lock (Gate) Index.TryGetValue(source.AbsoluteUri, out entry);
        if (entry is null && !IsKnownNode(source.Host)) return [source];

        var size = ContentSize(source);
        if (size < 0 || (entry is not null && entry.Images[size] != source))
        {
            // Non-standard artwork URLs are opaque. Only use explicit search results.
            return entry is null ? [source] : entry.Images.OfType<Uri>().Prepend(source).Distinct().ToArray();
        }

        var nodes = entry?.Mirrors is { Length: > 0 } mirrors ? mirrors : FallbackNodes;
        var candidates = new List<Uri> { source };
        for (var i = size; i < Sizes.Length; i++)
        {
            var image = entry?.Images[i] ?? (i == size ? source : new Uri(source, Sizes[i] + ".jpg"));
            if (!candidates.Contains(image)) candidates.Add(image);
            if (ContentSize(image) < 0) continue;

            foreach (var node in nodes)
            {
                // Only the content path is portable. Never forward a node's query to another origin.
                if (node.Host == image.Host) continue;
                var replica = new Uri(node, image.AbsolutePath);
                if (!candidates.Contains(replica)) candidates.Add(replica);
            }
        }
        return candidates;
    }

    private static Uri? ReadUrl(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        return Uri.TryCreate(value.GetString()?.Trim(), UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0 && uri.IsWellFormedOriginalString()
            ? uri : null;
    }

    private static Uri[] ReadMirrors(JsonElement artwork, Uri source)
    {
        if (!artwork.TryGetProperty("mirrors", out var mirrors) || mirrors.ValueKind != JsonValueKind.Array)
            return [];

        var preferred = new HashSet<Uri>();
        var others = new List<Uri>();
        foreach (var value in mirrors.EnumerateArray())
        {
            var node = ReadUrl(value);
            if (node is not { Scheme: "https", AbsolutePath: "/", Query: "", Fragment: "", IsLoopback: false }
                || node.Host == source.Host) continue;

            if (FallbackNodes.Contains(node)) preferred.Add(node);
            else if (others.Count < MaximumMirrors && !others.Contains(node)) others.Add(node);
        }

        // Keep the verified nodes first even when the API lists them last.
        return FallbackNodes.Where(preferred.Contains).Concat(others).Take(MaximumMirrors).ToArray();
    }

    private static int ContentSize(Uri image)
    {
        if (image.AbsolutePath.Split('/') is not ["", "content", { Length: > 0 } id, var file]
            || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return -1;
        return Array.FindIndex(Sizes, size => file == size + ".jpg");
    }

    private static bool IsKnownNode(string host) =>
        host is "audius-nodes.com" or "creatornode.audius.co" or "audius.zeogrid.com"
            or "audius.rickyrombo.com" or "cn1.shakespearetech.com"
        || host.EndsWith(".audius-nodes.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".open-audio-validator.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".mainnet.audiusindex.org", StringComparison.OrdinalIgnoreCase)
        || (host.StartsWith("audius-content-", StringComparison.OrdinalIgnoreCase)
            && host.EndsWith(".figment.io", StringComparison.OrdinalIgnoreCase))
        || (host.StartsWith("audius-creator-", StringComparison.OrdinalIgnoreCase)
            && host.EndsWith(".theblueprint.xyz", StringComparison.OrdinalIgnoreCase))
        || FallbackNodes.Any(node => node.Host == host);
}
