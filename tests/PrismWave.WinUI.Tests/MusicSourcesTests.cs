using System.Net;
using System.Text;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class MusicSourcesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private string FilePath => Path.Combine(_dir, "sources.json");
    private const string Config = """
        {"name":"My source","enabled":true,"sources":[{"name":"test","provider":"netease","url":"https://example.org/music/{id}","urlPath":"data.0.url","titlePath":"data.0.title"}]}
        """;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task SubscriptionKeepsEnabledStateAndLastGoodVersion()
    {
        var handler = new Handler { Body = Config };
        using var client = new HttpClient(handler);
        var sources = new MusicSources(FilePath, client);
        const string url = "https://example.org/sub.json";
        await sources.SubscribeAsync(url);
        Assert.False(sources.Groups.Last().Enabled);
        sources.Toggle(sources.Groups.Last());
        handler.Body = Config.Replace("My source", "Updated");
        await sources.SubscribeAsync(url);
        handler.Body = "{}";
        await Assert.ThrowsAsync<InvalidDataException>(() => sources.SubscribeAsync(url));
        var saved = new MusicSources(FilePath).Groups.Single(g => !g.BuiltIn);
        Assert.True(saved.Enabled);
        Assert.Equal("Updated", saved.Name);
        Assert.Equal(url, saved.Subscription);
        sources.Remove(sources.Groups.Last());
        Assert.All(new MusicSources(FilePath).Groups, g => Assert.True(g.BuiltIn));
    }

    [Theory]
    [InlineData("Song", 5200000, true)]
    [InlineData("Song (DJ LayE版)", 5200000, false)]
    [InlineData("Song", 480813, false)]
    public async Task BackupChecksTitleAndRejectsShortClips(string title, int size, bool expected)
    {
        using var client = new HttpClient(new Handler { Size = size, DelayMs = expected ? 3100 : 0, Body = System.Text.Json.JsonSerializer.Serialize(
            new { data = new[] { new { title, url = "https://cdn.example.org/song.mp3" } } }) });
        var sources = new MusicSources(FilePath, client);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Config));
        await sources.ImportAsync(input);
        var resolver = new OnlinePlaybackResolver(new OnlineProviderService(adapters: []) { BackupSources = sources });
        var track = new TrackModel("1", "online://netease/1", "Song", "Artist", "Album", "03:36", null, true, "netease", DurationSeconds: 216);
        Assert.Null(await resolver.ResolveAsync(track));
        sources.Toggle(sources.Groups.Last());
        Assert.Equal(expected, await resolver.ResolveAsync(track) != null);
    }

    [Fact]
    public async Task LxSubscriptionRestoresScriptAndRunsTimerAndRequest()
    {
        var handler = new Handler { Size = 5000000, Body = """
            /**
             * @name LX demo
             */
            const {send,on,request,EVENT_NAMES}=globalThis.lx;
            on(EVENT_NAMES.request, ({action,source,info}) => new Promise((resolve,reject)=>{
                if(source!=='wy'||action!=='musicUrl'||info.type!=='128k'||info.musicInfo.songmid!=='123') return reject();
                setTimeout(()=>request('https://oiapi.net/api/Music_163?id=123',{},(err,res)=>{
                    if(err)return reject(); resolve(JSON.parse(res.body).data[0].url);
                }),5);
            }));
            send(EVENT_NAMES.inited,{status:true,sources:{wy:{actions:['musicUrl'],qualitys:['128k']}}});
            """ };
        using var http = new HttpClient(handler);
        var sources = new MusicSources(FilePath,http);
        const string subscription = "https://example.org/latest.js";
        await sources.SubscribeAsync(subscription);
        var group = sources.Groups.Last();
        Assert.False(group.Enabled);
        sources.Toggle(group);
        handler.Body = "// not a valid script";
        await Assert.ThrowsAsync<InvalidDataException>(()=>sources.SubscribeAsync(subscription));
        handler.Body = """{"code":0,"data":{"items":[{"url":"https://cdn.example.org/audio.mp3"}]}}""";
        var saved = new MusicSources(FilePath,http);
        var resolver = new OnlinePlaybackResolver(new OnlineProviderService(adapters: []) { BackupSources = saved });
        var track = new TrackModel("123","online://netease/123","Song","Artist","Album","03:36",null,true,"netease",DurationSeconds:216);
        var resolution = await resolver.ResolveAsync(track);
        Assert.Equal("https://cdn.example.org/audio.mp3", resolution?.PlaybackUrl);
        Assert.Equal("LX demo", OnlinePlaybackTrack.ApplyResolution(track, resolution!).BackupSourceName);
        var check = await saved.CheckAsync(saved.Groups.Last(), track, default);
        Assert.Equal(("Song", "netease", "ready", 206), (check.Title, check.Provider, check.Outcome, check.HttpStatus));
        handler.Size = 480813;
        Assert.Equal("short-clip", (await saved.CheckAsync(saved.Groups.Last(), track, default)).Outcome);
    }

    [Fact]
    public async Task ManualCheckNeverSubstitutesADifferentSongOrPlatform()
    {
        var handler = new Handler { Body = """{"music_url":"https://cdn.example.org/test.mp3","title":"Chosen"}""", Size=5200000 };
        using var http = new HttpClient(handler);
        var sources = new MusicSources(FilePath, http);
        var group = sources.Groups.Single(g => g.Sources.Any(s => s.Provider == "qq"));
        var selection = new TrackModel("custom", "online://qq/chosen-mid", "Chosen", "Singer", "Album", "03:30", null,
            true, "qq", DurationSeconds: 210);
        Assert.Equal("need-track", (await sources.CheckAsync(group, null, default)).Outcome);
        Assert.Equal("need-track", (await sources.CheckAsync(group, selection with { Path="online://netease/45", Provider="netease" }, default)).Outcome);
        Assert.Null(handler.Lookup);
        var check = await sources.CheckAsync(group, selection, default);
        Assert.Equal(("Chosen", "qq", "ready"), (check.Title, check.Provider, check.Outcome));
        Assert.Contains("mid=chosen-mid", handler.Lookup!.Query);
    }

    [Fact]
    public async Task SlowFirstGroupDoesNotBlockWidthEquivalentTitleAndRedirectedAudio()
    {
        var handler = new Handler { Size = 5693881, SlowHost = "api.xunhuisi.store", Redirect = true,
            Body = """{"title":"す、好きなんかじゃない！","url":"https://cdn.example.org/start"}""" };
        using var http = new HttpClient(handler);
        var sources = new MusicSources(FilePath, http);
        sources.Toggle(sources.Groups.Single(g => g.Sources.Any(s => s.Provider == "qq")));
        using var input = new MemoryStream(Encoding.UTF8.GetBytes("""
            {"name":"Second","sources":[{"provider":"qq","url":"https://example.org/{id}","titlePath":"title"}]}
            """));
        await sources.ImportAsync(input);
        sources.Toggle(sources.Groups.Last());
        var track = new TrackModel("mid", "online://qq/mid", "す、好きなんかじゃない!", "伊藤彩沙", "", "03:55", null, true, "qq", DurationSeconds: 235);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var result = await sources.ResolveAsync(track, "qq", "mid", new(), deadline.Token);
        Assert.Equal("Second", result?.BackupSourceName);
        Assert.Equal("https://media.example.org/sample.mp3", result?.PlaybackUrl);
        await handler.Cancelled.Task.WaitAsync(deadline.Token);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public string Body = "";
        public int Size;
        public int DelayMs;
        public Uri? Lookup;
        public string? SlowHost;
        public bool Redirect;
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == SlowHost)
            {
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { Cancelled.TrySetResult(); }
            }
            if (Redirect && request.RequestUri.AbsolutePath == "/start")
                return new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://media.example.org/sample.mp3") } };
            if (request.Headers.Range == null)
            {
                Lookup = request.RequestUri;
                // A valid response can arrive after the former three-second cutoff.
                await Task.Delay(DelayMs, token);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body) };
            }
            var audio = new ByteArrayContent(new byte[128]);
            audio.Headers.ContentRange = new(0, 127, Size);
            audio.Headers.ContentType = new("audio/mpeg");
            return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = audio };
        }
    }
}
