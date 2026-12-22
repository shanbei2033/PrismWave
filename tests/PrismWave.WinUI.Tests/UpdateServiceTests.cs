using System.Net;
using System.Text;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData("v2.0.1", "2.0.0", true)]
    [InlineData("2.1", "2.0.9", true)]
    [InlineData("2.0.0", "2.0.0.0", false)]
    [InlineData("1.10.0", "2.0.0", false)]
    [InlineData("V2.0.0+release", "2.0.0", false)]
    [InlineData("2.0.0-beta", "2.0.0", false)]
    [InlineData("not a version", "2.0.0", false)]
    public void ComparesStableNumericVersions(string candidate, string current, bool expected) =>
        Assert.Equal(expected, UpdateService.IsNewerVersion(candidate, current));

    [Fact]
    public async Task OfficialEndpointHeadersAndReleaseFallbackArePreserved()
    {
        using var client = new HttpClient(new Handler(request =>
        {
            Assert.Equal(UpdateService.LatestReleaseApi, request.RequestUri!.AbsoluteUri);
            Assert.Contains("PrismWave/2.0.0", request.Headers.UserAgent.ToString());
            Assert.Contains(request.Headers.Accept, item => item.MediaType == "application/vnd.github+json");
            return Json("""{"tag_name":"v2.1.0","assets":[]}""");
        }));
        var result = await new UpdateService(client, "2.0.0").CheckForUpdatesAsync();
        Assert.True(result.Succeeded);
        Assert.True(result.HasUpdate);
        Assert.Equal("2.1.0", result.LatestVersion);
        Assert.Null(result.DownloadUrl);
        Assert.Equal("https://github.com/shanbei2033/PrismWave/releases/tag/v2.1.0", result.ReleaseNotesUrl);
    }

    [Fact]
    public async Task CompatibleWindowsPortableAssetIsUsedWhenAvailable()
    {
        if (!OperatingSystem.IsWindows()) return;
        var rid = "win-" + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        var url = "https://github.com/shanbei2033/PrismWave/releases/download/v2.1.0/PrismWave-" + rid + ".zip";
        var json = System.Text.Json.JsonSerializer.Serialize(new { tag_name = "v2.1.0", assets = new[]
        {
            new { name = "source.zip", browser_download_url = "https://example.com/source.zip" },
            new { name = "PrismWave-" + rid + ".zip", browser_download_url = url }
        }});
        using var client = new HttpClient(new Handler(_ => Json(json)));
        Assert.Equal(url, (await new UpdateService(client, "2.0.0").CheckForUpdatesAsync()).DownloadUrl);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WindowsInstallerIsPreferredRegardlessOfAssetOrder(bool installerFirst)
    {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64) return;
        const string installerUrl = "https://github.com/shanbei2033/PrismWave/releases/download/v2.1.0/PrismWave-Setup-2.1.0.exe";
        var installer = new { name = "PrismWave-Setup-2.1.0.exe", browser_download_url = installerUrl };
        var portable = new { name = "PrismWave-win-x64.zip", browser_download_url = "https://github.com/shanbei2033/PrismWave/releases/download/v2.1.0/PrismWave-win-x64.zip" };
        var assets = installerFirst ? new[] { installer, portable } : new[] { portable, installer };
        var json = System.Text.Json.JsonSerializer.Serialize(new { tag_name = "v2.1.0", assets });
        using var client = new HttpClient(new Handler(_ => Json(json)));
        Assert.Equal(installerUrl, (await new UpdateService(client, "2.0.0").CheckForUpdatesAsync()).DownloadUrl);
    }

    [Theory]
    [InlineData("PrismWave-Setup-2.1.0.exe", "https://example.com/PrismWave-Setup-2.1.0.exe")]
    [InlineData("PrismWave-Setup-2.1.0.exe", "http://github.com/PrismWave-Setup-2.1.0.exe")]
    [InlineData("PrismWave-Setup-1.1.2.exe", "https://github.com/shanbei2033/PrismWave/releases/download/v1.1.2/PrismWave-Setup-1.1.2.exe")]
    public async Task UntrustedOrMismatchedInstallersAreSkipped(string name, string browser_download_url)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { tag_name = "v2.1.0", assets = new[] { new { name, browser_download_url } } });
        using var client = new HttpClient(new Handler(_ => Json(json)));
        var result = await new UpdateService(client, "2.0.0").CheckForUpdatesAsync();
        Assert.True(result.HasUpdate);
        Assert.Null(result.DownloadUrl);
    }

    [Fact]
    public async Task MalformedAssetEntriesAreSkippedWithoutBreakingUpdateChecks()
    {
        using var client = new HttpClient(new Handler(_ => Json("""{"tag_name":"v2.1.0","assets":[null,"bad",{}, {"name":null,"browser_download_url":"bad"}]}""")));
        var result = await new UpdateService(client, "2.0.0").CheckForUpdatesAsync();
        Assert.True(result.HasUpdate);
        Assert.Null(result.DownloadUrl);
        Assert.Equal("https://github.com/shanbei2033/PrismWave/releases/tag/v2.1.0", result.ReleaseNotesUrl);
    }

    [Theory]
    [InlineData("{broken json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"tag_name\":\"v2.1.0-beta\"}")]
    [InlineData("{\"tag_name\":\"v2.1.0\",\"prerelease\":true}")]
    public async Task MalformedAndPreviewReleasesAreNotReportedAsUpToDate(string json)
    {
        using var client = new HttpClient(new Handler(_ => Json(json)));
        var result = await new UpdateService(client, "2.0.0").CheckForUpdatesAsync();
        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.False(result.Succeeded);
        Assert.False(result.HasUpdate);
    }

    [Fact]
    public async Task NetworkErrorsAreNotReportedAsUpToDate()
    {
        using var client = new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        Assert.Equal(UpdateCheckStatus.Failed, (await new UpdateService(client, "2.0.0").CheckForUpdatesAsync()).Status);
        using var offline = new HttpClient(new Handler(_ => throw new HttpRequestException("offline")));
        Assert.Equal(UpdateCheckStatus.Failed, (await new UpdateService(offline, "2.0.0").CheckForUpdatesAsync()).Status);
    }

    [Fact]
    public async Task CallerCancellationIsRespected()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var client = new HttpClient(new Handler(_ => Json("{}")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new UpdateService(client, "2.0.0").CheckForUpdatesAsync(cts.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApiFailureFallsBackToOfficialStableReleaseRedirect(bool limited)
    {
        var hitReleaseRedirect = false;
        using var client = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                if (!limited) throw new HttpRequestException("API host unavailable");
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (request.RequestUri.AbsoluteUri == "https://github.com/shanbei2033/PrismWave/releases/latest")
            {
                hitReleaseRedirect = true;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/shanbei2033/PrismWave/releases/tag/v2.1.0")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        var result = await new UpdateService(client, "2.0.0").CheckForUpdatesAsync();
        Assert.True(hitReleaseRedirect);
        Assert.True(result.HasUpdate);
        Assert.Equal("2.1.0", result.LatestVersion);
        Assert.Equal("https://github.com/shanbei2033/PrismWave/releases/tag/v2.1.0", result.ReleaseNotesUrl);
        Assert.Null(result.Patch);
        if (OperatingSystem.IsWindows() &&
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64)
            Assert.Equal("https://github.com/shanbei2033/PrismWave/releases/download/v2.1.0/PrismWave-Setup-2.1.0.exe", result.DownloadUrl);
        else
            Assert.Null(result.DownloadUrl);
    }

    [Fact]
    public async Task ApiRateLimitFallbackResolvesUniversalPatchViaSha256AndHead()
    {
        if (!OperatingSystem.IsWindows() ||
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
            return;

        const string hash = "B87C79CF990E7AA3587698E7836277443C8281A26D75E6D79D40066663C93C49";
        const long patchSize = 3_093_681;
        const string patchUrl = "https://github.com/shanbei2033/PrismWave/releases/download/v2.7.1/PrismWave-Patch-2.7.1.exe";

        using var client = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if (request.RequestUri.AbsoluteUri == "https://github.com/shanbei2033/PrismWave/releases/latest")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/shanbei2033/PrismWave/releases/tag/v2.7.1")
                };
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == patchUrl + ".sha256")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://objects.githubusercontent.com/github-production-release-asset/PrismWave-Patch-2.7.1.exe.sha256"),
                    Content = new StringContent($"{hash}  PrismWave-Patch-2.7.1.exe\n", Encoding.UTF8)
                };
            if (request.Method == HttpMethod.Head && request.RequestUri.AbsoluteUri == patchUrl)
            {
                var content = new ByteArrayContent([]);
                content.Headers.ContentLength = patchSize;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Head, "https://release-assets.githubusercontent.com/github-production-release-asset/PrismWave-Patch-2.7.1.exe"),
                    Content = content
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var result = await new UpdateService(client, "2.7.0").CheckForUpdatesAsync();
        Assert.True(result.Succeeded);
        Assert.True(result.HasUpdate);
        Assert.Equal("2.7.1", result.LatestVersion);
        Assert.Equal("https://github.com/shanbei2033/PrismWave/releases/download/v2.7.1/PrismWave-Setup-2.7.1.exe", result.DownloadUrl);
        Assert.Equal("https://github.com/shanbei2033/PrismWave/releases/tag/v2.7.1", result.ReleaseNotesUrl);
        Assert.Equal(new UpdatePatch(patchUrl, patchSize, hash.ToLowerInvariant()), result.Patch);
    }

    [Fact]
    public async Task ApiRateLimitFallbackFallsBackToLegacyPatchWhenUniversalSha256IsMissing()
    {
        if (!OperatingSystem.IsWindows() ||
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
            return;

        const string hash = "b4fe3a60943f00c2042439b4c3adb7464dbd3e5fd395ddbeef7a3b1c5ed436cc";
        const long patchSize = 2_973_571;
        const string universalShaUrl = "https://github.com/shanbei2033/PrismWave/releases/download/v2.7.1/PrismWave-Patch-2.7.1.exe.sha256";
        const string legacyUrl = "https://github.com/shanbei2033/PrismWave/releases/download/v2.7.1/PrismWave-Patch-2.5.4-2.7.1.exe";

        using var client = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if (request.RequestUri.AbsoluteUri == "https://github.com/shanbei2033/PrismWave/releases/latest")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/shanbei2033/PrismWave/releases/tag/v2.7.1")
                };
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == universalShaUrl)
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == legacyUrl + ".sha256")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent($"{hash} *PrismWave-Patch-2.5.4-2.7.1.exe\r\n", Encoding.UTF8)
                };
            if (request.Method == HttpMethod.Head && request.RequestUri.AbsoluteUri == legacyUrl)
            {
                var content = new ByteArrayContent([]);
                content.Headers.ContentLength = patchSize;
                return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = content };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var result = await new UpdateService(client, "2.5.4").CheckForUpdatesAsync();
        Assert.True(result.HasUpdate);
        Assert.Equal(new UpdatePatch(legacyUrl, patchSize, hash), result.Patch);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task ApiRateLimitFallbackUsesByteRangeWhenHeadOmitsContentLengthOrIsNotAllowed(HttpStatusCode headStatus)
    {
        if (!OperatingSystem.IsWindows() ||
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
            return;

        const string hash = "129486f1903d0683d6867a14eba6bb09852159aa79835b1b2445ab058166d81f";
        const long patchSize = 3_112_448;
        const string patchUrl = "https://github.com/shanbei2033/PrismWave/releases/download/v2.7.1/PrismWave-Patch-2.7.1.exe";

        using var client = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if (request.RequestUri.AbsoluteUri == "https://github.com/shanbei2033/PrismWave/releases/latest")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/shanbei2033/PrismWave/releases/tag/v2.7.1")
                };
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == patchUrl + ".sha256")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent($"{hash}  PrismWave-Patch-2.7.1.exe", Encoding.UTF8)
                };
            if (request.Method == HttpMethod.Head && request.RequestUri.AbsoluteUri == patchUrl)
                return new HttpResponseMessage(headStatus) { RequestMessage = request };
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == patchUrl)
            {
                Assert.NotNull(request.Headers.Range);
                Assert.Equal("bytes=0-0", request.Headers.Range!.ToString());
                var content = new ByteArrayContent([0x4D]);
                content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(0, 0, patchSize);
                return new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://objects.githubusercontent.com/asset/PrismWave-Patch-2.7.1.exe"),
                    Content = content
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var result = await new UpdateService(client, "2.7.0").CheckForUpdatesAsync();
        Assert.True(result.HasUpdate);
        Assert.Equal(new UpdatePatch(patchUrl, patchSize, hash), result.Patch);
    }

    [Theory]
    [InlineData("mismatchedFilename")]
    [InlineData("malformedHash")]
    [InlineData("untrustedShaHost")]
    [InlineData("untrustedHeadHost")]
    [InlineData("oversize")]
    public async Task ApiRateLimitFallbackRejectsInvalidOrUntrustedPatchMetadataButKeepsUpdateAvailable(string scenario)
    {
        if (!OperatingSystem.IsWindows() ||
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
            return;

        const string validHash = "129486f1903d0683d6867a14eba6bb09852159aa79835b1b2445ab058166d81f";
        const string patchUrl = "https://github.com/shanbei2033/PrismWave/releases/download/v2.7.1/PrismWave-Patch-2.7.1.exe";

        using var client = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if (request.RequestUri.AbsoluteUri == "https://github.com/shanbei2033/PrismWave/releases/latest")
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/shanbei2033/PrismWave/releases/tag/v2.7.1")
                };
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == patchUrl + ".sha256")
            {
                var body = scenario switch
                {
                    "mismatchedFilename" => $"{validHash}  PrismWave-Patch-2.7.0.exe\n",
                    "malformedHash" => "not-a-valid-sha256-hash  PrismWave-Patch-2.7.1.exe\n",
                    _ => $"{validHash}  PrismWave-Patch-2.7.1.exe\n"
                };
                var finalUri = scenario == "untrustedShaHost"
                    ? "https://evil.example.com/PrismWave-Patch-2.7.1.exe.sha256"
                    : "https://objects.githubusercontent.com/PrismWave-Patch-2.7.1.exe.sha256";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, finalUri),
                    Content = new StringContent(body, Encoding.UTF8)
                };
            }
            if (request.Method == HttpMethod.Head && request.RequestUri.AbsoluteUri == patchUrl)
            {
                var content = new ByteArrayContent([]);
                content.Headers.ContentLength = scenario == "oversize" ? (128L * 1024 * 1024) + 1 : 3_093_681;
                var finalUri = scenario == "untrustedHeadHost"
                    ? "https://evil.example.com/PrismWave-Patch-2.7.1.exe"
                    : "https://release-assets.githubusercontent.com/PrismWave-Patch-2.7.1.exe";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Head, finalUri),
                    Content = content
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var result = await new UpdateService(client, "2.7.0").CheckForUpdatesAsync();
        Assert.True(result.Succeeded);
        Assert.True(result.HasUpdate);
        Assert.Equal("2.7.1", result.LatestVersion);
        Assert.Equal("https://github.com/shanbei2033/PrismWave/releases/download/v2.7.1/PrismWave-Setup-2.7.1.exe", result.DownloadUrl);
        Assert.Null(result.Patch);
    }

    [Theory]
    [InlineData("https://example.com/shanbei2033/PrismWave/releases/tag/v9.0.0")]
    [InlineData("http://github.com/shanbei2033/PrismWave/releases/tag/v9.0.0")]
    [InlineData("https://github.com/another/repo/releases/tag/v9.0.0")]
    [InlineData("https://github.com/shanbei2033/PrismWave/releases/tag/v9.0.0-beta")]
    [InlineData("https://github.com/shanbei2033/PrismWave/releases/latest")]
    public async Task FallbackRejectsUntrustedOrUnresolvedReleaseRedirects(string target)
    {
        using var client = new HttpClient(new Handler(request => request.RequestUri!.Host == "api.github.com"
            ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = new HttpRequestMessage(HttpMethod.Get, target) }));
        Assert.False((await new UpdateService(client, "2.0.0").CheckForUpdatesAsync()).Succeeded);
    }

    [Fact]
    public void AssemblyVersionIsTwoPointSevenOne() => Assert.Equal("2.7.1", ApplicationVersion.Current);

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
}
