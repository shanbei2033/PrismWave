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
        using var client = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                if (!limited) throw new HttpRequestException("API host unavailable");
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            Assert.Equal("https://github.com/shanbei2033/PrismWave/releases/latest", request.RequestUri.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/shanbei2033/PrismWave/releases/tag/v2.1.0")
            };
        }));
        var result = await new UpdateService(client, "2.0.0").CheckForUpdatesAsync();
        Assert.True(result.HasUpdate);
        Assert.Equal("2.1.0", result.LatestVersion);
        Assert.Equal("https://github.com/shanbei2033/PrismWave/releases/tag/v2.1.0", result.ReleaseNotesUrl);
        Assert.Null(result.DownloadUrl);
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
    public void AssemblyVersionIsTwoPointFiveThree() => Assert.Equal("2.5.3", ApplicationVersion.Current);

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
