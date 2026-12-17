using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jint;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

// LX scripts communicate through JSON queues only. No CLR objects or host delegates enter the engine.
internal static class LxSource
{
    // Resolve and connect to the same public address. Scripts never inherit host cookies or credentials.
    internal static readonly HttpClient Network = new(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, UseProxy = false,
        ConnectCallback = async (ctx, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct);
            // TUN clients can route virtual DNS answers via an adapter on 198.18/15.
            var virtualRoute = addresses.Any(IsVirtual) && System.Net.NetworkInformation.NetworkInterface
                .GetAllNetworkInterfaces().Any(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                    && n.GetIPProperties().UnicastAddresses.Any(a => IsVirtual(a.Address)));
            var allowed = addresses.Where(ip => IsPublic(ip) || virtualRoute && IsVirtual(ip)).ToArray();
            if (allowed.Length == 0) throw new HttpRequestException("No public address");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, ctx.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
    }) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 1048576 };

    private static bool IsVirtual(IPAddress ip) => ip.GetAddressBytes() is [198, 18 or 19, _, _];

    private static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        if (b.Length == 16) return (b[0] & 0xe0) == 0x20 && !(b[0] == 0x20 && b[1] == 2);
        return b[0] is not (0 or 10 or 127 or >= 224) && (b[0],b[1]) is not
            ((169,254) or (172,>=16 and <=31) or (192,168) or (100,>=64 and <=127) or (198,18 or 19));
    }

    private static readonly Dictionary<string,string> Platforms = new()
        { ["tx"]="qq", ["wy"]="netease", ["kw"]="kuwo", ["kg"]="kugou", ["mg"]="migu" };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Bridge = """
        globalThis.window = globalThis;
        globalThis.console = {log(){},warn(){},error(){},info(){},debug(){}};
        (() => {
          const handlers = {}, callbacks = new Map(), queue = [];
          let seq = 0, sources = {}, result = null, done = false, expired = false;
          function enqueue(fn, options) {
            const id = ++seq;
            callbacks.set(id,fn); queue.push({...options,id}); return id;
          }
          function cancel(id) { if(callbacks.delete(id)) queue.push({id,cancel:true}); }
          globalThis.setTimeout = (fn,ms,...args) => enqueue(()=>fn(...args),{delay:Math.max(0,Math.floor(+ms||0))});
          globalThis.clearTimeout = cancel;
          globalThis.lx = {
            version:'2.0.0',env:'desktop', EVENT_NAMES:{request:'request',inited:'inited',updateAlert:'updateAlert',showConfigView:'showConfigView'},
            on(key,fn){handlers[key]=fn},
            send(key,data){if(key==='inited' && data.status!==false) sources=data.sources||{}; return Promise.resolve()},
            request(url,options,cb){
              if(typeof options==='function'){cb=options;options={}}
              const o=options||{};
              const id=enqueue(r=>cb(r?null:Error('request failed'),r,r?.body),{
                url,method:o.method||'GET',headers:o.headers,body:o.body,timeout:o.timeout
              }); return ()=>cancel(id);
            }
          };
          globalThis.__platforms=()=>JSON.stringify(Object.keys(sources).filter(k=>handlers.request && sources[k].actions?.includes('musicUrl')));
          globalThis.__start=(payload)=>{
            const event=JSON.parse(payload), q=sources[event.source]?.qualitys||[];
            if(q.length&&!q.includes(event.info.type))event.info.type=q.includes('320k')?'320k':q[0];
            Promise.resolve(handlers.request(event)).then(v=>{result=typeof v==='string'?v:v?.url;done=true},err=>{expired=/timeout|timed out|超时|超过/i.test(String(err?.message||err));done=true});
          };
          globalThis.__drain=()=>JSON.stringify({done,expired,result,jobs:queue.splice(0)});
          globalThis.__reply=(id,data)=>{const fn=callbacks.get(id);callbacks.delete(id);if(fn)fn(JSON.parse(data))};
        })();
        """;

    private static Engine Create(string text, CancellationToken token)
    {
        var engine = new Engine(o => o.DisableStringCompilation().LimitRecursion(96).LimitMemory(24_000_000)
            .MaxStatements(150000).TimeoutInterval(TimeSpan.FromSeconds(1)).CancellationToken(token));
        try { return engine.Execute(Bridge).Execute(text); }
        catch { engine.Dispose(); throw; }
    }

    public static SourceGroup Inspect(string text)
    {
        var name = Regex.Match(text, @"(?m)^[\t *]*@name[ \t]+([^\r\n]+)").Groups[1].Value.Trim();
        if (name.Length is 0 or > 64) throw new InvalidDataException();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        using var engine = Create(text, deadline.Token);
        var keys = JsonSerializer.Deserialize<string[]>(engine.Invoke("__platforms").AsString())!;
        var routes = keys.Where(Platforms.ContainsKey).Distinct().Select(k => new MusicSource(k, Platforms[k], "")).ToArray();
        if (routes.Length == 0) throw new InvalidDataException();
        return new SourceGroup(name, routes, Script: text);
    }

    private sealed record Job(int Id, bool Cancel, int? Delay, string? Url, string? Method,
        Dictionary<string,string>? Headers, JsonElement Body, int? Timeout);
    private sealed record State(bool Done, bool Expired, string? Result, Job[] Jobs);

    public static async Task<string?> ResolveAsync(string script, string key, TrackModel track, string id,
        OnlineQualityPreference quality, HttpClient http, CancellationToken token)
    {
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var engine = Create(script, scope.Token);
        var type = quality switch { OnlineQualityPreference.Standard => "128k", OnlineQualityPreference.High => "320k", _ => "flac" };
        var musicInfo = new { id, songmid=id, hash=key=="kg"?id:null, copyrightId=id, source=key,
            name=track.Title, singer=track.Artist, albumName=track.Album, interval=track.Duration,
            duration=track.DurationSeconds, meta=new { mid=id, songId=id } };
        engine.Invoke("__start", JsonSerializer.Serialize(new { source=key, action="musicUrl", info=new { type, musicInfo } }));
        var pending = new Dictionary<int,(CancellationTokenSource Cancel,Task<string> Reply)>();
        int jobs = 0, requests = 0;
        bool timedOut = false;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                engine.Advanced.ProcessTasks();
                var state = JsonSerializer.Deserialize<State>(engine.Invoke("__drain").AsString(), Json)!;
                if (state.Done)
                {
                    if ((timedOut || state.Expired) && string.IsNullOrEmpty(state.Result)) throw new TimeoutException();
                    return state.Result;
                }
                foreach (var job in state.Jobs)
                {
                    if (job.Cancel)
                    {
                        if (pending.Remove(job.Id, out var active)) { active.Cancel.Cancel(); active.Cancel.Dispose(); }
                        continue;
                    }
                    if (++jobs > 80 || (job.Delay == null && ++requests > 16) || pending.ContainsKey(job.Id)) return null;
                    var cancel = CancellationTokenSource.CreateLinkedTokenSource(scope.Token);
                    cancel.CancelAfter(Math.Clamp(job.Timeout ?? 8000, 1, 8000));
                    pending.Add(job.Id, (cancel, RunAsync(job,http,cancel.Token)));
                }
                if (pending.Count == 0) return null;
                var reply = await Task.WhenAny(pending.Values.Select(x=>x.Reply));
                var entry = pending.First(x=>x.Value.Reply==reply);
                pending.Remove(entry.Key);
                timedOut |= entry.Value.Cancel.IsCancellationRequested;
                entry.Value.Cancel.Dispose();
                engine.Invoke("__reply",entry.Key,await reply);
            }
        }
        finally
        {
            scope.Cancel();
            foreach (var item in pending.Values) item.Cancel.Dispose();
        }
    }

    private static async Task<string> RunAsync(Job job, HttpClient http, CancellationToken token)
    {
        try
        {
            if (job.Delay is int delay) { await Task.Delay(Math.Clamp(delay,1,10000),token); return "null"; }
            if (!MusicSources.PublicUrl(job.Url) || job.Method?.ToUpperInvariant() is not ("GET" or "POST" or "HEAD")) return "null";
            using var request = new HttpRequestMessage(new HttpMethod(job.Method.ToUpperInvariant()),job.Url);
            if (request.Method == HttpMethod.Post)
            {
                var body = job.Body.ValueKind == JsonValueKind.Undefined ? "" : job.Body.ToString();
                if (body.Length > 32768) return "null";
                request.Content = new StringContent(body,Encoding.UTF8);
            }
            if (job.Headers != null) foreach (var (key,value) in job.Headers)
            {
                if (key.ToLowerInvariant() is "accept" or "user-agent" or "referer" or "origin") request.Headers.Add(key,value);
                if (key.Equals("Content-Type",StringComparison.OrdinalIgnoreCase) && request.Content != null)
                    request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(value);
            }
            using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
            var content = response.Content.Headers;
            var headers = new Dictionary<string,string?> { ["content-type"]=content.ContentType?.ToString(), ["content-length"]=content.ContentLength?.ToString() };
            var bodyText = "";
            if (request.Method != HttpMethod.Head)
            {
                await response.Content.LoadIntoBufferAsync(262144,token);
                bodyText = await response.Content.ReadAsStringAsync(token);
                // OIAPI moved its NetEase result from data[] to data.items[] after older LX releases.
                if (request.RequestUri is { Host: "oiapi.net", AbsolutePath: "/api/Music_163" } && response.IsSuccessStatusCode)
                {
                    var root = System.Text.Json.Nodes.JsonNode.Parse(bodyText);
                    if (root?["data"] is System.Text.Json.Nodes.JsonObject data && data["items"] is System.Text.Json.Nodes.JsonArray items)
                    {
                        data.Remove("items");
                        root["data"] = items;
                        bodyText = root.ToJsonString();
                    }
                }
            }
            return JsonSerializer.Serialize(new { statusCode=(int)response.StatusCode, headers, body=bodyText });
        }
        catch (Exception) { return "null"; }
    }
}
