using System.Diagnostics;
using PrismWave_WinUI.Infrastructure;
using System.Text;
using System.Text.Json;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

public sealed record MusicSource(string Name, string Provider, string Url, string UrlPath = "url",
    string? TitlePath = null, string? IdPath = null);
public sealed record SourceGroup(string Name, MusicSource[] Sources, bool Enabled = false,
    string? Subscription = null, bool BuiltIn = false, string? Script = null);

public sealed record SourceCheck(string Title, string Provider, string Outcome, int? HttpStatus, long Milliseconds);

public sealed class MusicSources
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient Client = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        { MaxResponseContentBufferSize = 1048576, Timeout = TimeSpan.FromSeconds(10) };
    private static readonly SourceGroup[] Defaults = [
        new("轻量 · QQ Music", [new("QQ", "qq", "https://api.xunhuisi.store/API/QQMusic/Song.php?mid={id}&type=json", "music_url", "title")], BuiltIn: true),
        new("溯音 · NetEase", [new("OIAPI", "netease", "https://oiapi.net/api/Music_163?id={id}", "data.items.0.url", "data.items.0.name", "data.items.0.id")], BuiltIn: true)
    ];
    public Func<OnlineQualityPreference> Quality { get; init; } = () => OnlineQualityPreference.High;
    private readonly SourcePriority _priority;
    private readonly string _path;
    private readonly HttpClient _http;
    private readonly HttpClient _scripts;
    private volatile SourceGroup[] _groups = Defaults;
    public IReadOnlyList<SourceGroup> Groups => _groups;

    public MusicSources(string path, HttpClient? client = null, TimeProvider? clock = null)
    {
        _priority = new SourcePriority(clock ?? TimeProvider.System);
        _path = path;
        _http = client ?? Client;
        _scripts = client ?? LxSource.Network;
        if (!File.Exists(path)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<SourceGroup[]>(File.ReadAllBytes(path), Json) ?? [];
            _groups = [.. Defaults.Select(g => g with { Enabled = saved.Any(s => s is { BuiltIn: true, Enabled: true } && s.Name == g.Name) }),
                .. saved.Where(g => g is { BuiltIn: false } && Valid(g))];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
    }

    internal static bool PublicUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.')
        && !uri.IsLoopback && uri.UserInfo.Length == 0 && uri.IsDefaultPort && !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);

    private static bool Valid(SourceGroup g) => !string.IsNullOrWhiteSpace(g.Name) && g.Name.Length <= 64
        && g.Sources is { Length: > 0 and <= 12 } && g.Sources.All(s => s is not null
            && s.Provider is "netease" or "qq" or "kugou" or "kuwo" or "migu" or "taihe" or "audius"
            && (g.Script != null ? g.Script.Length is > 0 and <= 1048576 : !string.IsNullOrWhiteSpace(s.UrlPath) && PublicUrl(s.Url) && s.Url.Contains("{id}")
            && s.Url.IndexOf("{id}", StringComparison.Ordinal) >= new Uri(s.Url).GetLeftPart(UriPartial.Authority).Length));

    public async Task ImportAsync(Stream input, string? subscription = null)
    {
        var bytes = new byte[1048577];
        var n = await input.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false);
        if (n == bytes.Length || (subscription != null && !PublicUrl(subscription))) throw new InvalidDataException();
        var start = bytes.AsSpan(0,n).StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        var text = Encoding.UTF8.GetString(bytes, start, n-start).Trim();
        SourceGroup? group;
        if (text.StartsWith('{'))
        {
            if (n > 65536) throw new InvalidDataException();
            group = JsonSerializer.Deserialize<SourceGroup>(text, Json);
            if (group?.Script != null) throw new InvalidDataException();
        }
        else group = await Task.Run(() => LxSource.Inspect(text));
        if (group == null || !Valid(group)) throw new InvalidDataException();
        var old = subscription == null ? null : _groups.FirstOrDefault(x => x.Subscription == subscription);
        if (_groups.Any(x => x != old && string.Equals(x.Name, group.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException();
        var next = group with { BuiltIn = false, Enabled = old?.Enabled ?? false, Subscription = subscription };
        Save(old == null ? [.. _groups, next] : _groups.Select(g => g == old ? next : g).ToArray());
    }

    public async Task SubscribeAsync(string url)
    {
        if (!PublicUrl(url)) throw new InvalidDataException();
        using var stream = new MemoryStream(await _http.GetByteArrayAsync(url));
        await ImportAsync(stream, url);
    }

    public void Toggle(SourceGroup group) => Save(_groups.Select(g => g == group ? g with { Enabled = !g.Enabled } : g).ToArray());
    public void Remove(SourceGroup group) => Save(_groups.Where(g => g.BuiltIn || g != group).ToArray());
    private void Save(SourceGroup[] next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllBytes(_path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(next, Json));
        File.Move(_path + ".tmp", _path, true);
        _groups = next;
        _priority.Reset();
    }

    private static string? Read(JsonElement data, string path)
    {
        foreach (var field in path.Split('.'))
        {
            if (data.ValueKind == JsonValueKind.Array && int.TryParse(field, out var i) && i >= 0 && i < data.GetArrayLength()) data = data[i];
            else if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty(field, out data)) return null;
        }
        return data.ToString();
    }

    public async Task<SourceCheck> CheckAsync(SourceGroup group, TrackModel? current, CancellationToken token)
    {
        // Never consult the audio cache, other groups, or the normal provider fallback here.
        bool Supports(string key) => group.Sources.Any(s => s.Provider == key);
        string? provider = null, id = null;
        if (current is { IsRemote: true })
        {
            if (Supports(current.Provider) && !string.IsNullOrWhiteSpace(current.OnlineProviderTrackId))
                (provider,id) = (current.Provider,current.OnlineProviderTrackId);
            else if (Uri.TryCreate(current.Path, UriKind.Absolute, out var path) && path.Scheme is "online" or "hits" && Supports(path.Host))
                (provider,id) = (path.Host,Uri.UnescapeDataString(path.AbsolutePath.Trim('/')));
        }
        if (provider == null || string.IsNullOrWhiteSpace(id))
        {
            return new("", string.Join(" / ",group.Sources.Select(s => s.Provider).Distinct()), "need-track", null, 0);
        }
        var watch = Stopwatch.StartNew();
        string outcome = "timeout";
        int? status = null;
        await ResolveCoreAsync(current!,provider!,id,new(),token,group, (reason,code) => (outcome,status) = (reason,code));
        return new(current!.Title,provider!,outcome,status,watch.ElapsedMilliseconds);
    }

    private static string Route(string provider, string group) => provider + ":" + group;

    internal void PlaybackFailed(string provider, string group) => _priority.Failed(Route(provider, group));

    internal async Task<OnlinePlaybackResolution?> ResolveAsync(TrackModel track, string provider, string id,
        OnlinePlaybackExclusions exclusions, CancellationToken token)
    {
        var groups = _groups.Where(g => g.Enabled && g.Sources.Any(s => s.Provider == provider))
            .Where(g => track.BackupSourceName != g.Name || track.Provider != provider ||
                !exclusions.ContainsCandidate(track.OnlineCandidateKey))
            .Select(g => (Group: g, Rank: _priority.Rank(Route(provider, g.Name))))
            .Where(item => double.IsFinite(item.Rank)).OrderBy(item => item.Rank).ToArray();
        if (groups.Length == 0) return null;
        using var race = CancellationTokenSource.CreateLinkedTokenSource(token);
        race.CancelAfter(TimeSpan.FromSeconds(12));
        var pending = new List<Task<OnlinePlaybackResolution?>>(3);
        int next = 0;
        try
        {
            while (pending.Count > 0 || next < groups.Length)
            {
                race.Token.ThrowIfCancellationRequested();
                // Give earlier groups a short head start, not the whole playback deadline.
                if (next < groups.Length && pending.Count < 3)
                {
                    var group = groups[next++].Group;
                    pending.Add(ResolveCoreAsync(track, provider, id, exclusions, race.Token, group));
                }
                var first = Task.WhenAny(pending);
                if (next < groups.Length && pending.Count < 3 && !first.IsCompleted
                    && await Task.WhenAny(first, Task.Delay(groups[next - 1].Rank >= 15000 ? 1 : 350, race.Token)) != first) continue;
                var completed = await first;
                pending.Remove(completed);
                if (await completed is { } ready) return ready;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && race.IsCancellationRequested) { }
        finally
        {
            race.Cancel();
            foreach (var remaining in pending) _ = ObserveAsync(remaining);
        }
        token.ThrowIfCancellationRequested();
        return null;

        static async Task ObserveAsync(Task task) => await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    // Platform catalogues differ in punctuation width. Preserve every version qualifier.
    private static bool SameTitle(string? returned, string requested) => !string.IsNullOrWhiteSpace(returned)
        && string.Equals(returned.Trim().Normalize(NormalizationForm.FormKC),
            requested.Trim().Normalize(NormalizationForm.FormKC), StringComparison.OrdinalIgnoreCase);

    // LX sources may return a redirect endpoint instead of the media host. Validate
    // each hop and give the player the same URL we actually checked.
    private async Task<(HttpResponseMessage Response, string Url)> ProbeAsync(string url, bool script, CancellationToken token)
    {
        for (var hop = 0; ; hop++)
        {
            using var probe = new HttpRequestMessage(HttpMethod.Get, url);
            probe.Headers.Range = new(0, 127);
            var response = await (script || hop > 0 ? _scripts : _http).SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, token);
            if (hop >= 3 || (int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)
                || response.Headers.Location is not { } target
                || !Uri.TryCreate(probe.RequestUri, target, out var next) || !PublicUrl(next.AbsoluteUri))
                return (response, url);
            response.Dispose();
            url = next.AbsoluteUri;
        }
    }

    private async Task<OnlinePlaybackResolution?> ResolveCoreAsync(TrackModel track, string provider, string id,
        OnlinePlaybackExclusions exclusions, CancellationToken token, SourceGroup group,
        Action<string,int?>? report = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(10));
        foreach (var source in group.Sources.Where(s => s.Provider == provider))
        {
            token.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested) return null;
            var ct = budget.Token;
            var start = Stopwatch.GetTimestamp();
            var stage = "lookup";
            var outcome = "invalid-url";
            int? status = null;
            try
            {
                string? url;
                if (group.Script is { } script)
                {
                    stage = "lx";
                    try
                    {
                        url = await Task.Run(() => LxSource.ResolveAsync(script, source.Name, track, id, Quality(), _scripts, ct), ct);
                    }
                    catch (TimeoutException) { outcome = "timeout"; continue; }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { outcome = ex.GetType().Name; continue; }
                }
                else
                {
                    var request = source.Url.Replace("{id}", Uri.EscapeDataString(id));
                    using var lookup = await _http.GetAsync(request, ct);
                    status = (int)lookup.StatusCode;
                    if (!lookup.IsSuccessStatusCode) { outcome = "http"; continue; }
                    using var json = JsonDocument.Parse(await lookup.Content.ReadAsByteArrayAsync(ct));
                    var root = json.RootElement;
                    if (source.IdPath != null && Read(root, source.IdPath) != id) { outcome = "id-mismatch"; continue; }
                    if (source.TitlePath != null && !SameTitle(Read(root, source.TitlePath), track.Title)) { outcome = "title-mismatch"; continue; }
                    url = Read(root, source.UrlPath);
                }
                if (url?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true) url = "https://" + url[7..];
                if (string.IsNullOrWhiteSpace(url)) { outcome = "no-url"; continue; }
                if (!PublicUrl(url)) continue;
                if (exclusions.ContainsPlaybackUrl(url)) { outcome = "excluded"; continue; }
                stage = "media";
                status = null;
                var media = await ProbeAsync(url!, group.Script != null, ct);
                using var response = media.Response;
                var result = new OnlinePlaybackResolution(media.Url, provider, id, CoverUrl: track.CoverPath,
                    DurationSeconds: track.DurationSeconds, CandidateKey: "backup:" + OnlinePlaybackCandidateKey.Create(null, null, media.Url))
                    { BackupSourceName = group.Name };
                if (exclusions.Contains(result)) { outcome = "excluded"; continue; }
                var headers = response.Content.Headers;
                var size = headers.ContentRange?.Length ?? headers.ContentLength;
                var type = headers.ContentType?.MediaType;
                status = (int)response.StatusCode;
                if (!response.IsSuccessStatusCode) { outcome = "http"; continue; }
                if (!(type?.StartsWith("audio/") == true || type == "application/octet-stream")) { outcome = "not-audio"; continue; }
                if (size is > 0 && size < track.DurationSeconds * 4000) { outcome = "short-clip"; continue; }
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                if (await stream.ReadAtLeastAsync(new byte[128], 16, false, ct) < 16) { outcome = "not-audio"; continue; }
                outcome = "ready";
                token.ThrowIfCancellationRequested();
                return result;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or OperationCanceledException or UriFormatException)
            {
                outcome = token.IsCancellationRequested ? "cancelled" : ex is OperationCanceledException ? "timeout" : ex is HttpRequestException network ? network.HttpRequestError.ToString() : ex.GetType().Name;
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                var key = Route(provider, group.Name);
                if (!token.IsCancellationRequested)
                {
                    if (outcome == "ready") _priority.Ready(key, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    else if (outcome is "timeout" or "ConnectionError" or "SecureConnectionError" or "NameResolutionError"
                        or "HttpProtocolError" or "InvalidResponse" or "JsonReaderException" or "IOException"
                        || status is 408 or 429 or >= 500) _priority.Failed(key);
                }
                report?.Invoke(outcome, status);
                StartupLog.Write($"online.{(report == null ? "backup" : "backup-test")}: provider={provider}, group={group.Name.ReplaceLineEndings(" ")}, host={(group.Script == null ? new Uri(source.Url).Host : "lx-" + source.Name)}, stage={stage}, status={status}, result={outcome}, elapsed={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0}ms");
            }
        }
        return null;
    }
}
