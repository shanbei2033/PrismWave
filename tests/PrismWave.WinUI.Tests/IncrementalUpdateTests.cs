using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class IncrementalUpdateTests : IDisposable
{
    private const string Root = "https://github.com/shanbei2033/PrismWave/releases/download/v2.5.0/";
    private const string FileName = "PrismWave-Patch-2.4.0-2.5.0.exe";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"PrismWavePatch {Guid.NewGuid():N}");
    private readonly byte[] _data = "placeholder patch"u8.ToArray();
    private string Hash => Convert.ToHexStringLower(SHA256.HashData(_data));
    private UpdateCheckResult Release => new(UpdateCheckStatus.UpdateAvailable, "2.4.0", "2.5.0",
        Patch: new UpdatePatch(Root + FileName, _data.Length, Hash));

    [Theory]
    [InlineData("2.5.0", "2.5.5")]
    [InlineData("2.5.4", "2.10.0")]
    [InlineData("2.99.0", "3.0.0")]
    public async Task SingleUniversalPatchAppliesToAnyInstalledVersionAndIsPreferred(string current, string target)
    {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64) return;
        var root = $"https://github.com/shanbei2033/PrismWave/releases/download/v{target}/";
        var universalName = $"PrismWave-Patch-{target}.exe";
        var legacyName = $"PrismWave-Patch-{current}-{target}.exe";
        var assets = new object[]
        {
            new { name = legacyName, browser_download_url = root + legacyName, size = _data.Length, digest = "sha256:" + Hash },
            new { name = universalName, browser_download_url = root + universalName, size = _data.Length, digest = "sha256:" + Hash }
        };
        var json = JsonSerializer.Serialize(new { tag_name = "v" + target, assets });
        ProcessStartInfo? invocation = null;
        using var client = new HttpClient(new Handler(req =>
            req.RequestUri!.AbsoluteUri.EndsWith(universalName, StringComparison.Ordinal)
                ? new ByteArrayContent(_data)
                : new StringContent(json)));
        var updater = new UpdateService(client, current, _directory, info => invocation = info);
        var release = await updater.CheckForUpdatesAsync();
        Assert.True(release.HasUpdate);
        Assert.Equal(root + universalName, release.Patch?.Url);
        await updater.PrepareAsync(release, new Progress<int>(), default);
        await updater.StartInstallerAsync(release, default);
        Assert.Equal(Path.Combine(_directory, universalName), invocation!.FileName);
    }

    [Theory]
    [InlineData("2.5.0", "2.5.3")]
    [InlineData("2.5.1", "2.10.0")]
    [InlineData("2.5.2", "4.0.0")]
    public async Task SkippedReleasesUseOnlyTheDirectPatchForThisInstallation(string current, string target)
    {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64) return;
        var root = $"https://github.com/shanbei2033/PrismWave/releases/download/v{target}/";
        var assets = new[] { "2.5.0", "2.5.1", "2.5.2" }.Select(source =>
        {
            var name = $"PrismWave-Patch-{source}-{target}.exe";
            return new { name, browser_download_url = root + name, size = _data.Length, digest = "sha256:" + Hash };
        });
        var json = JsonSerializer.Serialize(new { tag_name = "v" + target, assets });
        using var client = new HttpClient(new Handler(_ => new StringContent(json)));
        var release = await new UpdateService(client, current).CheckForUpdatesAsync();
        Assert.True(release.HasUpdate);
        Assert.Equal(root + $"PrismWave-Patch-{current}-{target}.exe", release.Patch?.Url);
    }

    [Theory]
    [InlineData("valid", true)]
    [InlineData("missingDigest", false)]
    [InlineData("badDigest", false)]
    [InlineData("wrongUrl", false)]
    [InlineData("wrongBase", false)]
    [InlineData("oversize", false)]
    public async Task SelectsOnlyExactPatchAndKeepsInstaller(string input, bool expected)
    {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64) return;
        const string installer = "PrismWave-Setup-2.5.0.exe";
        var name = input == "wrongBase" ? FileName.Replace("2.4.0", "2.3.0") : FileName;
        var json = JsonSerializer.Serialize(new {tag_name = "v2.5.0", assets = new object[] {
            new {name = installer, browser_download_url = Root + installer},
            new {name, browser_download_url = (input == "wrongUrl" ? Root.Replace("shanbei2033", "unrelated") : Root) + name,
                size = input == "oversize" ? long.MaxValue : _data.Length,
                digest = input switch { "missingDigest" => null, "badDigest" => "sha256:" + new string('x', 64), _ => "sha256:" + Hash }}
        }});
        using var client = new HttpClient(new Handler(_ => new StringContent(json)));
        var result = await new UpdateService(client, "2.4.0").CheckForUpdatesAsync();
        Assert.Equal(Root + installer, result.DownloadUrl);
        Assert.Equal(expected ? Release.Patch : null, result.Patch);
    }

    [Fact]
    public async Task DownloadIsReusableAndInstallerRechecksHashBeforeLaunch()
    {
        var requests = 0;
        ProcessStartInfo? invocation = null;
        using var client = new HttpClient(new Handler(req =>
        {
            Assert.Equal(Root + FileName, req.RequestUri!.AbsoluteUri);
            requests++;
            return new ByteArrayContent(_data);
        }));
        var updater = new UpdateService(client, "2.4.0", _directory, info => invocation = info);
        await updater.PrepareAsync(Release, new Progress<int>(), default);
        await updater.PrepareAsync(Release, new Progress<int>(), default);
        Assert.Equal(1, requests);
        Assert.Null(invocation);
        var path = Path.Combine(_directory, FileName);
        await File.WriteAllBytesAsync(path, new byte[_data.Length]);
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.StartInstallerAsync(Release, default));
        Assert.Null(invocation);
        await updater.PrepareAsync(Release, new Progress<int>(), default);
        await updater.StartInstallerAsync(Release, default);
        Assert.Equal(2, requests);
        Assert.Equal(path, invocation!.FileName);
        Assert.Contains("/WAITPID=" + Environment.ProcessId, invocation.ArgumentList);
        Assert.Contains("/DIR=" + Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), invocation.ArgumentList);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task CorruptOrIncompleteUpdateLeavesNoExecutable(int difference)
    {
        using var client = new HttpClient(new Handler(_ => new ByteArrayContent(new byte[_data.Length + difference])));
        var updater = new UpdateService(client, "2.4.0", _directory, _ => Assert.Fail());
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.PrepareAsync(Release, new Progress<int>(), default));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpContent> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = respond(request) });
    }
}
