using System.Net;
using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class AudiusArtworkTests
{
    [Fact]
    public async Task SearchKeepsOriginalUrlAndRanksSameSizeMirrorsBeforeExplicitSmallerImages()
    {
        var handler = new SearchHandler("""
            {"data":[{"id":"track","title":"Song","artwork":{
                "1000x1000":"https://primary.test/content/AbC/1000x1000.jpg?orig=1",
                "480x480":"https://other.test/content/AbC/480x480.jpg?size=480",
                "150x150":"https://small.test/cover.jpg",
                "mirrors":["https://primary.test/","https://replica.test","https://replica.test/",
                    "https://validator.soundmaxx.xyz",null,{},"http://insecure.test",
                    "https://bad.test/path","https://bad.test/?query=1","https://bad.test/#fragment",
                    "https://user@bad.test","https://v.monophonic.digital/"]
            }}]}
            """);
        using var client = new HttpClient(handler);
        var service = new OnlineProviderService(client);

        var track = Assert.Single(await service.SearchProviderAsync("Song", "audius"));
        Assert.Equal("https://primary.test/content/AbC/1000x1000.jpg?orig=1", track.CoverUrl);
        var source = new Uri(track.CoverUrl!);
        var candidates = AudiusArtwork.GetCandidates(source);

        Assert.Same(source, candidates[0]);
        Assert.Equal(new[]
        {
            source.AbsoluteUri,
            "https://v.monophonic.digital/content/AbC/1000x1000.jpg",
            "https://validator.soundmaxx.xyz/content/AbC/1000x1000.jpg",
            "https://replica.test/content/AbC/1000x1000.jpg",
            "https://other.test/content/AbC/480x480.jpg?size=480",
            "https://v.monophonic.digital/content/AbC/480x480.jpg",
            "https://validator.soundmaxx.xyz/content/AbC/480x480.jpg",
            "https://replica.test/content/AbC/480x480.jpg",
            "https://small.test/cover.jpg"
        }, candidates.Select(uri => uri.AbsoluteUri));
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task SearchSkipsMalformedArtworkAndSelectsFirstValidSizeWithoutLosingTracks()
    {
        using var client = new HttpClient(new SearchHandler("""
            {"data":[
                {"id":"1","title":"One","artwork":null},
                {"id":"2","title":"Two","artwork":[]},
                {"id":"3","title":"Three","artwork":{"1000x1000":" ","480x480":" https://cdn.test/medium.jpg ",
                    "150x150":"https://cdn.test/small.jpg","mirrors":"bad"}},
                {"id":"4","title":"Four","artwork":{"1000x1000":"not a URL","480x480":{},
                    "150x150":"https://cdn.test/tiny.jpg"}},
                {"id":"5","title":"Five","artwork":{"1000x1000":"file:///cover.jpg","480x480":"/relative","150x150":0}}
            ]}
            """));
        var tracks = await new OnlineProviderService(client).SearchProviderAsync("Song", "audius");

        Assert.Equal(new string?[] { null, null, "https://cdn.test/medium.jpg", "https://cdn.test/tiny.jpg", null },
            tracks.Select(track => track.CoverUrl));
        Assert.Equal(new[] { "https://cdn.test/medium.jpg", "https://cdn.test/small.jpg" },
            AudiusArtwork.GetCandidates(new Uri(tracks[2].CoverUrl!)).Select(uri => uri.AbsoluteUri));
    }

    [Fact]
    public void SearchWithoutUsableMirrorsFallsBackFromFirstValidSizeOnAnUnlistedNode()
    {
        using var document = JsonDocument.Parse("""
            {"1000x1000":"", "480x480":"https://new-node.test/content/medium/480x480.jpg",
             "mirrors":[null,"https://new-node.test/","https://invalid.test/content/"]}
            """);
        var source = new Uri(AudiusArtwork.Parse(document.RootElement)!);
        var candidates = AudiusArtwork.GetCandidates(source);

        Assert.Same(source, candidates[0]);
        Assert.Equal("https://v.monophonic.digital/content/medium/480x480.jpg", candidates[1].AbsoluteUri);
        Assert.Contains(new Uri(source, "150x150.jpg"), candidates);
        Assert.DoesNotContain(candidates, uri => uri.AbsolutePath.EndsWith("1000x1000.jpg", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("audius-nodes.com")]
    [InlineData("content-2.audius-nodes.com")]
    [InlineData("val010.open-audio-validator.com")]
    [InlineData("creatornode.audius.co")]
    [InlineData("audius-content-14.figment.io")]
    [InlineData("audius-creator-9.theblueprint.xyz")]
    public void CachedCoverUsesVerifiedNodesInOrderThenSmallerSizes(string host)
    {
        var source = new Uri($"https://{host}/content/old-Id_1/1000x1000.jpg");
        var candidates = AudiusArtwork.GetCandidates(source);

        Assert.Same(source, candidates[0]);
        Assert.Equal(new[] { host, "v.monophonic.digital", "validator.soundmaxx.xyz", "cn0.mainnet.audiusindex.org" },
            candidates.Take(4).Select(uri => uri.Host));
        Assert.All(candidates.Take(4), uri => Assert.Equal(source.AbsolutePath, uri.AbsolutePath));
        Assert.Equal(new Uri(source, "480x480.jpg"), candidates[4]);
        Assert.Contains(new Uri(source, "150x150.jpg"), candidates);
        Assert.Equal(candidates.Count, candidates.Distinct().Count());
    }

    [Fact]
    public void StartingAtSmallerSizeSkipsLargerFilesAndDuplicateNodes()
    {
        var source = new Uri("https://v.monophonic.digital/content/older/480x480.jpg");
        var candidates = AudiusArtwork.GetCandidates(source);

        Assert.Same(source, candidates[0]);
        Assert.Equal("validator.soundmaxx.xyz", candidates[1].Host);
        Assert.DoesNotContain(candidates, uri => uri.AbsolutePath.EndsWith("1000x1000.jpg", StringComparison.Ordinal));
        Assert.Equal(candidates.Count, candidates.Distinct().Count());
    }

    [Theory]
    [InlineData("https://other.test/content/AbC/1000x1000.jpg")]
    [InlineData("https://fakeaudius-nodes.com/content/AbC/1000x1000.jpg")]
    [InlineData("https://val010.open-audio-validator.com.example.org/content/AbC/1000x1000.jpg")]
    [InlineData("https://node.audius-nodes.com/other/AbC/1000x1000.jpg")]
    [InlineData("https://node.audius-nodes.com/content/AbC/track.mp3")]
    [InlineData("https://node.audius-nodes.com/content/AbC/extra/480x480.jpg")]
    [InlineData("cover.jpg")]
    public void UnrelatedUrlsAreUnchanged(string url)
    {
        var source = new Uri(url, UriKind.RelativeOrAbsolute);
        Assert.Same(source, Assert.Single(AudiusArtwork.GetCandidates(source)));
    }

    [Fact]
    public void LatePreferredMirrorSurvivesLimitAndMetadataStaysSpecificToOriginalUrl()
    {
        using var document = JsonDocument.Parse("""
            {"1000x1000":"https://node.test/content/MixedCase/1000x1000.jpg",
             "mirrors":["https://a.test","https://b.test","https://c.test","https://d.test",
                        "https://e.test","https://f.test","https://g.test","https://v.monophonic.digital"]}
            """);
        var source = new Uri(AudiusArtwork.Parse(document.RootElement)!);
        var candidates = AudiusArtwork.GetCandidates(source);
        Assert.Equal("v.monophonic.digital", candidates[1].Host);
        Assert.Equal(7, candidates.Count(uri => uri.AbsolutePath == source.AbsolutePath));
        Assert.Single(AudiusArtwork.GetCandidates(new Uri(source.AbsoluteUri.ToLowerInvariant())));
    }

    private sealed class SearchHandler(string payload) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal("api.audius.co", request.RequestUri!.Host);
            Assert.Equal("/v1/tracks/search", request.RequestUri.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) });
        }
    }
}
