using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

public sealed record ArtistPhoto(string Name, string Source, string Url);

/// <summary>Only exact, normalized names are eligible for automatic portrait selection.</summary>
public sealed class ArtistPhotoService
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 2_000_000 };
    private readonly SemaphoreSlim _requests = new(3);
    private readonly Func<bool> _online;
    private readonly string _root;
    private readonly HttpClient _http;
    private readonly Dictionary<string, DateTime> _retryAfter = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    public bool Online => _online();
    public event Action<string>? Changed;

    public ArtistPhotoService(Func<bool> online, string? root = null, HttpClient? http = null)
    {
        _online = online;
        _http = http ?? Client;
        _root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismWave", "artist-photos");
    }

    private string Folder(string name) => Path.Combine(_root, Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(ArtistCredits.Normalize(name).ToUpperInvariant()))));

    public string? Find(string name)
    {
        if (IsNonArtistPlaceholder(name))
        {
            return null;
        }

        var folder = Folder(name);
        lock (_gate)
        {
            if (!Directory.Exists(folder)) return null;
            return Directory.EnumerateFiles(folder, "*.jpg").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).FirstOrDefault();
        }
    }

    public string Store(string name, byte[] jpeg, bool manual)
    {
        var folder = Folder(name);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{(manual ? "manual" : "auto")}-{DateTime.UtcNow.Ticks}-{Guid.NewGuid():N}.jpg");
        var temp = path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, jpeg);
            lock (_gate)
            {
                if (!manual && Find(name) is { } existing) return existing;
                File.Move(temp, path);
                foreach (var old in Directory.EnumerateFiles(folder, "*.jpg").Where(f => f != path))
                {
                    try { File.Delete(old); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        if (manual) Changed?.Invoke(name);
        return path;
    }

    public async Task<string?> ResolveAsync(string name, Func<string, CancellationToken, Task<byte[]>> download, CancellationToken token)
    {
        if (IsNonArtistPlaceholder(name)) return null;
        if (Find(name) is { } saved) return saved;
        if (!Online) return null;
        await _requests.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Find(name) is { } cached) return cached;
            lock (_gate) if (_retryAfter.GetValueOrDefault(name) > DateTime.UtcNow) return null;
            foreach (var source in new[] { "网易云音乐", "Deezer" })
            {
                var photos = await QueryAsync(name, source, token).ConfigureAwait(false);
                foreach (var photo in photos.Where(p => ArtistCredits.Normalize(p.Name).Equals(ArtistCredits.Normalize(name), StringComparison.OrdinalIgnoreCase)).DistinctBy(p => p.Url).Take(2))
                {
                    try
                    {
                        var jpeg = await download(photo.Url, token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        return Store(name, jpeg, manual: false);
                    }
                    catch (Exception) when (!token.IsCancellationRequested) { }
                }
            }
            lock (_gate) _retryAfter[name] = DateTime.UtcNow.AddMinutes(15);
            return null;
        }
        finally { _requests.Release(); }
    }

    public async Task<ArtistPhoto[]> SearchAsync(string query, CancellationToken token)
    {
        if (!Online || IsNonArtistPlaceholder(query)) return [];
        var results = await Task.WhenAll(QueryAsync(query, "网易云音乐", token), QueryAsync(query, "Deezer", token)).ConfigureAwait(false);
        var candidates = results.SelectMany(p => p).DistinctBy(p => p.Url).ToArray();
        var exact = candidates.Where(p => ArtistCredits.Normalize(p.Name).Equals(ArtistCredits.Normalize(query), StringComparison.OrdinalIgnoreCase)).ToArray();
        return exact.Length > 0 ? exact : candidates.Take(12).ToArray();
    }

    private static bool IsNonArtistPlaceholder(string? name) =>
        ItunesCatalogService.IsPlaceholderMetadata(name)
        || string.Equals(name?.Trim(), "Various Artists", StringComparison.OrdinalIgnoreCase);

    private async Task<List<ArtistPhoto>> QueryAsync(string query, string source, CancellationToken token)
    {
        var found = new List<ArtistPhoto>();
        var keyword = Uri.EscapeDataString(query.Trim());
        var netease = source == "网易云音乐";
        var url = netease ? $"https://music.163.com/api/cloudsearch/pc?s={keyword}&type=100&limit=10&offset=0"
            : $"https://api.deezer.com/search/artist?q={keyword}&limit=10";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (netease) request.Headers.Referrer = new Uri("https://music.163.com/");
            using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            var root = doc.RootElement;
            if (netease) root = root.GetProperty("result");
            foreach (var artist in root.GetProperty(netease ? "artists" : "data").EnumerateArray())
            {
                string? Read(string key) => artist.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                var name = Read("name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var pictures = netease ? new[] { Read("picUrl"), Read("img1v1Url") } : new[] { Read("picture_big") ?? Read("picture_medium") };
                foreach (var picture in pictures)
                {
                    if (!Uri.TryCreate(picture, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) continue;
                    if (uri.AbsolutePath.EndsWith("/18686200114669622.jpg") || uri.AbsolutePath.EndsWith("/5639395138885805.jpg")
                        || uri.AbsolutePath.Contains("/artist//")) continue;
                    var https = new UriBuilder(uri) { Scheme = "https", Port = -1 };
                    if (netease && string.IsNullOrEmpty(https.Query)) https.Query = "param=640y640";
                    found.Add(new ArtistPhoto(name, source, https.Uri.AbsoluteUri));
                }
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return found;
    }
}
