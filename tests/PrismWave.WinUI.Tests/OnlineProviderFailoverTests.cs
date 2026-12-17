using System.Net;
using System.Text;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class OnlineProviderFailoverTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task FailedPinUsesSameIdBackupAndLearnsFromLiveAndManualResults()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var clock = new Clock();
            var handler = new Routes();
            using var client = new HttpClient(handler);
            var sources = new MusicSources(file, client, clock);
            foreach (var name in new[] { "first", "second" })
            {
                var config = $$"""{"name":"{{name}}","sources":[{"name":"test","provider":"qq","url":"https://{{name}}.test/{id}"}]}""";
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(config));
                await sources.ImportAsync(input);
                sources.Toggle(sources.Groups.Last());
            }
            var first = sources.Groups.Single(g => g.Name == "first");
            var resolver = new OnlinePlaybackResolver(new OnlineProviderService(adapters: []) { BackupSources = sources });
            var track = new TrackModel("id", "online://qq/123", "Song", "Artist", "Album", "03:00", null, true, "qq", DurationSeconds: 180);
            var result = await resolver.ResolveNextAsync(track, new HashSet<string>{ "qq:123" }, 2);
            Assert.Equal("second", result?.BackupSourceName);
            Assert.Equal(1, handler.FirstCalls);
            Assert.Equal("second", (await resolver.ResolveAsync(track))?.BackupSourceName);
            Assert.Equal(1, handler.FirstCalls);
            Assert.Equal(502, (await sources.CheckAsync(first, track, default)).HttpStatus);
            handler.Broken = false;
            Assert.Equal("second", (await resolver.ResolveAsync(track))?.BackupSourceName);
            Assert.Equal(2, handler.FirstCalls);
            clock.Now += TimeSpan.FromSeconds(6);
            Assert.Equal("first", (await resolver.ResolveAsync(track))?.BackupSourceName);
            Assert.Equal(3, handler.FirstCalls);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task GdOutageStopsDuplicateCallsAndReopensWithoutRestart()
    {
        var clock = new Clock();
        var handler = new Routes();
        using var client = new HttpClient(handler);
        var service = new OnlineProviderService(client,clock);
        Assert.Null(await service.ResolveAsync("netease","123"));
        Assert.Null(await service.ResolveAsync("netease","456"));
        Assert.Equal(1,handler.GdCalls);
        handler.Broken = false;
        clock.Now += TimeSpan.FromSeconds(6);
        Assert.NotNull(await service.ResolveAsync("netease","456"));
        Assert.Equal(2,handler.GdCalls);
    }

    [Fact]
    public async Task NativeEndpointCoolsDownEvenWhenGdSucceeds()
    {
        var clock = new Clock();
        var handler = new Routes { Broken = false, NativeDown = true };
        using var client = new HttpClient(handler);
        var service = new OnlineProviderService(client, clock);
        foreach (var id in new[] { "123", "456", "789" })
            Assert.NotNull(await service.ResolveAsync("netease", id));
        Assert.Equal(2, handler.NativeCalls);
        Assert.Equal(3, handler.GdCalls);
        clock.Now += TimeSpan.FromSeconds(6);
        Assert.NotNull(await service.ResolveAsync("netease", "987"));
        Assert.Equal(3, handler.NativeCalls);
    }

    [Fact]
    public async Task UnsupportedGdPlatformDoesNotDisableOthers()
    {
        var handler = new Routes { Broken = false };
        using var client = new HttpClient(handler);
        var service = new OnlineProviderService(client);
        Assert.Null(await service.ResolveAsync("kugou","123"));
        Assert.Null(await service.ResolveAsync("kugou","456"));
        Assert.Equal(1,handler.GdCalls);
        Assert.NotNull(await service.ResolveAsync("netease","456"));
        Assert.Equal(2,handler.GdCalls);
    }

    private sealed class Routes : HttpMessageHandler
    {
        public bool Broken = true;
        public bool NativeDown;
        public int FirstCalls, GdCalls, NativeCalls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "first.test") FirstCalls++;
            if (uri.Host == "music.163.com")
            {
                NativeCalls++;
                if (NativeDown) return Reply(502, "bad gateway");
            }
            if (uri.Host == "music-api.gdstudio.xyz")
            {
                GdCalls++;
                if (uri.Query.Contains("source=kugou")) return Reply(400,"Value of `source` is not supported.");
                if (Broken) return Reply(521,"error");
            }
            if (uri.Host == "first.test" && Broken) return Reply(502,"gateway");
            if (uri.Host == "media.test")
            {
                var content = new ByteArrayContent(new byte[128]);
                content.Headers.ContentRange = new(0,127,5000000);
                content.Headers.ContentType = new("audio/mpeg");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent){Content=content});
            }
            if (uri.Host is "music-api.gdstudio.xyz" or "first.test" or "second.test")
                return Reply(200,"""{"url":"https://media.test/song.mp3"}""");
            return Reply(200,"""{"data":[{"url":null,"fee":1}]}""");
        }
        private static Task<HttpResponseMessage> Reply(int code,string text) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)code){ Content=new StringContent(text) });
    }
}
