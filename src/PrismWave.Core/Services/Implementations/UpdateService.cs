using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

/// <summary>Uses the same official GitHub Releases source as the legacy desktop app.</summary>
public sealed partial class UpdateService : IUpdateService, IIncrementalUpdateService
{
    public const string LatestReleaseApi = "https://api.github.com/repos/shanbei2033/PrismWave/releases/latest";
    private const string ReleaseRoot = "https://github.com/shanbei2033/PrismWave/releases";
    private static readonly HttpClient SharedClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _client;
    public string CurrentVersion { get; }

    public UpdateService() : this(SharedClient, ApplicationVersion.Current)
    {
        _installation = new Lazy<string?>(FindInstallationScope);
    }
    public UpdateService(HttpClient client, string currentVersion)
    {
        _client = client;
        CurrentVersion = NormalizeVersion(currentVersion);
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var result = await CheckApiAsync(cancellationToken).ConfigureAwait(false);
        if (result.Succeeded) return result;
        StartupLog.Write($"update.api.failed: {result.Error}");
        // The public release redirect is independent of the anonymous API quota.
        // It also gives networks that block api.github.com an official fallback.
        try
        {
            string? resolvedVersion = null;
            string? resolvedReleaseUrl = null;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{ReleaseRoot}/latest");
                request.Headers.UserAgent.ParseAdd($"PrismWave/{CurrentVersion}");
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                var uri = response.RequestMessage?.RequestUri;
                var prefix = new Uri($"{ReleaseRoot}/tag/");
                if (response.IsSuccessStatusCode && uri is not null && uri.Scheme == Uri.UriSchemeHttps &&
                    uri.Host.Equals(prefix.Host, StringComparison.OrdinalIgnoreCase) &&
                    uri.AbsolutePath.StartsWith(prefix.AbsolutePath, StringComparison.Ordinal))
                {
                    var tag = Uri.UnescapeDataString(uri.AbsolutePath[prefix.AbsolutePath.Length..]);
                    var version = NormalizeVersion(tag);
                    if (Version.TryParse(version, out _) && !tag.Contains('/'))
                    {
                        resolvedVersion = version;
                        resolvedReleaseUrl = uri.GetLeftPart(UriPartial.Path);
                    }
                }
                if (resolvedVersion is null)
                    StartupLog.Write($"update.release-fallback.failed: HTTP {(int)response.StatusCode}, invalid-or-missing-stable-tag");
            }

            if (resolvedVersion is not null)
            {
                var isNewer = IsNewerVersion(resolvedVersion, CurrentVersion);
                var isWindowsX64 = OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
                var downloadUrl = isWindowsX64
                    ? $"{ReleaseRoot}/download/v{resolvedVersion}/PrismWave-Setup-{resolvedVersion}.exe"
                    : null;
                UpdatePatch? fallbackPatch = null;
                if (isNewer && isWindowsX64 && (_installation == null || _installation.Value != null))
                    fallbackPatch = await ResolveFallbackPatchAsync(resolvedVersion, cancellationToken).ConfigureAwait(false);
                StartupLog.Write($"update.release-fallback.ready: version={resolvedVersion}, patch={(fallbackPatch is not null ? fallbackPatch.Size : 0)}");
                return new UpdateCheckResult(isNewer ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate,
                    CurrentVersion, resolvedVersion, downloadUrl, resolvedReleaseUrl, Patch: fallbackPatch);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { StartupLog.Write("update.release-fallback.failed: timeout"); }
        catch (HttpRequestException exception) { StartupLog.Write($"update.release-fallback.failed: {exception.Message}"); }
        catch (IOException exception) { StartupLog.Write($"update.release-fallback.failed: {exception.Message}"); }
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private async Task<UpdateCheckResult> CheckApiAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            request.Headers.UserAgent.ParseAdd($"PrismWave/{CurrentVersion}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return Failed($"HTTP {(int)response.StatusCode}");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String)
                return Failed("Invalid release data");
            var version = NormalizeVersion(tag.GetString() ?? "");
            if (!Version.TryParse(version, out _)) return Failed("Invalid release version");
            // Only stable releases belong in the desktop update channel.
            if ((root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) ||
                (root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True))
                return Failed("No stable release available");
            var releaseUrl = $"{ReleaseRoot}/tag/{Uri.EscapeDataString(tag.GetString()!)}";
            string? downloadUrl = null;
            UpdatePatch? universalPatch = null;
            UpdatePatch? legacyPatch = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                var rid = (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux") + "-" +
                    RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
                string? portableUrl = null;
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object || !asset.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                        !asset.TryGetProperty("browser_download_url", out var url) || url.ValueKind != JsonValueKind.String) continue;
                    var filename = name.GetString();
                    if (string.IsNullOrWhiteSpace(filename)) continue;
                    if (filename.IndexOfAny(['/', '\\']) >= 0 || filename is "." or ".." ||
                        !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var assetUri) ||
                        assetUri.AbsoluteUri != $"{ReleaseRoot}/download/{Uri.EscapeDataString(tag.GetString()!)}/{Uri.EscapeDataString(filename)}") continue;
                    if (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
                        asset.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number &&
                        size.TryGetInt64(out var bytes) && bytes is > 0 and <= MaxPatchSize &&
                        asset.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String &&
                        digest.GetString() is { Length: 71 } hash && hash.StartsWith("sha256:", StringComparison.Ordinal) &&
                        hash.AsSpan(7).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0)
                    {
                        if (filename == UniversalPatchName(version) && assetUri.AbsoluteUri == UniversalPatchUrl(version))
                            universalPatch = new UpdatePatch(assetUri.AbsoluteUri, bytes, hash[7..]);
                        else if (filename == LegacyPatchName(version) && assetUri.AbsoluteUri == LegacyPatchUrl(version))
                            legacyPatch = new UpdatePatch(assetUri.AbsoluteUri, bytes, hash[7..]);
                    }
                    // Keep the established installer name so existing Windows releases
                    // and this release agree on the asset used for upgrades.
                    if (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
                        filename.Equals($"PrismWave-Setup-{version}.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = assetUri.AbsoluteUri;
                        continue;
                    }
                    if (filename.Contains(rid, StringComparison.OrdinalIgnoreCase) &&
                        (filename.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || filename.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase) ||
                         filename.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) || filename.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)))
                        portableUrl ??= assetUri.AbsoluteUri;
                }
                downloadUrl ??= portableUrl;
            }
            var patch = universalPatch ?? legacyPatch;
            var isNewer = IsNewerVersion(version, CurrentVersion);
            return new UpdateCheckResult(isNewer ? UpdateCheckStatus.UpdateAvailable : UpdateCheckStatus.UpToDate,
                CurrentVersion, version, downloadUrl, releaseUrl,
                Patch: isNewer && patch != null && (_installation == null || _installation.Value != null) ? patch : null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return Failed("Request timed out"); }
        catch (HttpRequestException exception) { return Failed(exception.Message); }
        catch (JsonException) { return Failed("Invalid release data"); }
        catch (IOException exception) { return Failed(exception.Message); }
    }

    private UpdateCheckResult Failed(string error) => new(UpdateCheckStatus.Failed, CurrentVersion, Error: error);
    public static string NormalizeVersion(string value) => value.Trim().TrimStart('v', 'V').Split('+')[0].Trim();
    public static bool IsNewerVersion(string candidate, string current)
    {
        if (!TryNormalizeComparableVersion(candidate, out var newer) || !TryNormalizeComparableVersion(current, out var installed)) return false;
        return newer > installed;
    }

    internal static bool AreSameVersion(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        if (TryNormalizeComparableVersion(left, out var a) && TryNormalizeComparableVersion(right, out var b))
            return a == b;
        return string.Equals(NormalizeVersion(left), NormalizeVersion(right), StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryNormalizeComparableVersion(string value, out Version normalized)
    {
        if (!Version.TryParse(NormalizeVersion(value), out var parsed))
        {
            normalized = default!;
            return false;
        }
        normalized = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build), Math.Max(0, parsed.Revision));
        return true;
    }
}
