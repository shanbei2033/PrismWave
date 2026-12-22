using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed partial class UpdateService
{
    private const long MaxPatchSize = 128L * 1024 * 1024;
    private readonly Lazy<string?>? _installation;

    private string? FindInstallationScope()
    {
        if (!OperatingSystem.IsWindows()) return null;
        return FindWindowsInstallationScope();
    }

    [SupportedOSPlatform("windows")]
    private string? FindWindowsInstallationScope()
    {
        const string uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{8F1D9A42-3C5B-4E7A-9D2F-6A8B0C1D2E3F}_is1";
        try
        {
            return MatchInstallationScope(ReadUninstallEntry, CurrentVersion, AppContext.BaseDirectory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return null;

        [SupportedOSPlatform("windows")]
        static (string? DisplayVersion, string? InstallLocation)? ReadUninstallEntry(RegistryHive hive)
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = root.OpenSubKey(uninstall);
            if (key is null) return null;
            return (key.GetValue("DisplayVersion") as string, key.GetValue("InstallLocation") as string);
        }
    }

    [SupportedOSPlatform("windows")]
    internal static string? MatchInstallationScope(
        Func<RegistryHive, (string? DisplayVersion, string? InstallLocation)?> readScope,
        string currentVersion,
        string baseDirectory)
    {
        var normalizedBase = NormalizeInstallPath(baseDirectory);
        if (normalizedBase is null) return null;
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            var entry = readScope(hive);
            if (entry is null) continue;
            var (displayVersion, installLocation) = entry.Value;
            var normalizedInstall = NormalizeInstallPath(installLocation);
            if (AreSameVersion(displayVersion, currentVersion) &&
                normalizedInstall is not null &&
                string.Equals(normalizedInstall, normalizedBase, StringComparison.OrdinalIgnoreCase))
                return hive == RegistryHive.CurrentUser ? "/CURRENTUSER" : "/ALLUSERS";
        }
        return null;
    }

    private static string? NormalizeInstallPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim().Trim('"').Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
    private readonly string _patchDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismWave", "updates");
    private readonly Action<ProcessStartInfo> _launch = info =>
    {
        using var installer = Process.Start(info) ?? throw new InvalidOperationException("Installer did not start.");
    };

    internal UpdateService(HttpClient client, string currentVersion, string directory, Action<ProcessStartInfo> launch)
        : this(client, currentVersion) => (_patchDirectory, _launch) = (directory, launch);

    // Single universal patch shared across all compatible installed versions (preferred),
    // with fallback to legacy version-paired patch names for older releases.
    private static string UniversalPatchName(string version) => $"PrismWave-Patch-{version}.exe";
    private static string UniversalPatchUrl(string version) => $"{ReleaseRoot}/download/v{version}/{UniversalPatchName(version)}";
    private string LegacyPatchName(string version) => $"PrismWave-Patch-{CurrentVersion}-{version}.exe";
    private string LegacyPatchUrl(string version) => $"{ReleaseRoot}/download/v{version}/{LegacyPatchName(version)}";

    private async Task<UpdatePatch?> ResolveFallbackPatchAsync(string version, CancellationToken cancellationToken)
    {
        if (!Version.TryParse(version, out var parsed) || parsed.ToString() != version)
            return null;

        (string Name, string Url)[] candidates =
        [
            (UniversalPatchName(version), UniversalPatchUrl(version)),
            (LegacyPatchName(version), LegacyPatchUrl(version))
        ];

        foreach (var (patchName, patchUrl) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                var patch = await ProbeFallbackCandidateAsync(patchName, patchUrl, timeout.Token).ConfigureAwait(false);
                if (patch is not null) return patch;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                StartupLog.Write($"update.release-fallback.probe-timeout: asset={patchName}");
            }
            catch (HttpRequestException exception)
            {
                StartupLog.Write($"update.release-fallback.probe-failed: asset={patchName}, error={exception.Message}");
            }
            catch (IOException exception)
            {
                StartupLog.Write($"update.release-fallback.probe-failed: asset={patchName}, error={exception.Message}");
            }
        }

        return null;
    }

    private async Task<UpdatePatch?> ProbeFallbackCandidateAsync(string patchName, string patchUrl, CancellationToken token)
    {
        string sha256;
        using (var shaRequest = new HttpRequestMessage(HttpMethod.Get, patchUrl + ".sha256"))
        {
            shaRequest.Headers.UserAgent.ParseAdd($"PrismWave/{CurrentVersion}");
            using var shaResponse = await _client.SendAsync(shaRequest, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!shaResponse.IsSuccessStatusCode || !IsTrustedGitHubAssetUri(shaResponse.RequestMessage?.RequestUri))
                return null;
            var checksumText = await ReadBoundedUtf8Async(shaResponse.Content, 4096, token).ConfigureAwait(false);
            if (checksumText is null || !TryParseChecksumFile(checksumText, patchName, out sha256))
                return null;
        }

        long? size = null;
        using (var headRequest = new HttpRequestMessage(HttpMethod.Head, patchUrl))
        {
            headRequest.Headers.UserAgent.ParseAdd($"PrismWave/{CurrentVersion}");
            using var headResponse = await _client.SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!IsTrustedGitHubAssetUri(headResponse.RequestMessage?.RequestUri))
                return null;
            if (headResponse.IsSuccessStatusCode)
            {
                if (headResponse.Content.Headers.ContentLength is long headLength and > 0)
                    size = headLength;
            }
            else if (headResponse.StatusCode != HttpStatusCode.MethodNotAllowed)
            {
                return null;
            }
        }

        if (size is null)
        {
            using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, patchUrl);
            rangeRequest.Headers.UserAgent.ParseAdd($"PrismWave/{CurrentVersion}");
            rangeRequest.Headers.Range = new RangeHeaderValue(0, 0);
            using var rangeResponse = await _client.SendAsync(rangeRequest, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!rangeResponse.IsSuccessStatusCode || !IsTrustedGitHubAssetUri(rangeResponse.RequestMessage?.RequestUri))
                return null;
            if (rangeResponse.Content.Headers.ContentRange?.Length is long rangeLength and > 0)
                size = rangeLength;
        }

        return size is > 0 and <= MaxPatchSize ? new UpdatePatch(patchUrl, size.Value, sha256) : null;
    }

    private static bool IsTrustedGitHubAssetUri(Uri? uri) =>
        uri is not null &&
        uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    private static async Task<string?> ReadBoundedUtf8Async(HttpContent content, int maxBytes, CancellationToken token)
    {
        if (content.Headers.ContentLength is long declaredLength && declaredLength > maxBytes)
            return null;
        await using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[maxBytes + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), token).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > maxBytes) return null;
        }
        return Encoding.UTF8.GetString(buffer, 0, total);
    }

    private static bool TryParseChecksumFile(string content, string expectedFileName, out string sha256)
    {
        sha256 = string.Empty;
        var trimmed = content.TrimStart('\uFEFF').Trim();
        if (trimmed.Length <= 65 || trimmed.IndexOfAny(['\r', '\n']) >= 0)
            return false;

        var hashSpan = trimmed.AsSpan(0, 64);
        if (hashSpan.IndexOfAnyExcept("0123456789abcdefABCDEF") >= 0)
            return false;

        var rest = trimmed.AsSpan(64);
        var whitespaceCount = 0;
        while (whitespaceCount < rest.Length && (rest[whitespaceCount] == ' ' || rest[whitespaceCount] == '\t'))
            whitespaceCount++;
        if (whitespaceCount == 0)
            return false;

        var fileSpan = rest[whitespaceCount..];
        if (fileSpan.Length > 0 && fileSpan[0] == '*')
            fileSpan = fileSpan[1..];
        if (!fileSpan.Equals(expectedFileName.AsSpan(), StringComparison.Ordinal))
            return false;

        sha256 = hashSpan.ToString().ToLowerInvariant();
        return true;
    }

    private (UpdatePatch Patch, string Path) GetPatch(UpdateCheckResult release)
    {
        if (!release.HasUpdate || release.CurrentVersion != CurrentVersion || release.LatestVersion is not { } version ||
            !Version.TryParse(version, out var parsed) || parsed.ToString() != version || !IsNewerVersion(version, CurrentVersion) ||
            release.Patch is not { Size: > 0 and <= MaxPatchSize, Sha256.Length: 64 } patch)
            throw new InvalidDataException("Incompatible update.");

        if (patch.Url == UniversalPatchUrl(version))
            return (patch, Path.Combine(_patchDirectory, UniversalPatchName(version)));
        if (patch.Url == LegacyPatchUrl(version))
            return (patch, Path.Combine(_patchDirectory, LegacyPatchName(version)));

        throw new InvalidDataException("Incompatible update.");
    }

    public async Task PrepareAsync(UpdateCheckResult release, IProgress<int> progress, CancellationToken token)
    {
        var (patch, path) = GetPatch(release);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        token = timeout.Token;
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_patchDirectory);
        if (File.Exists(path))
        {
            await using var existing = File.OpenRead(path);
            if (await MatchesAsync(existing, patch, token).ConfigureAwait(false)) return;
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, patch.Url);
        request.Headers.UserAgent.ParseAdd($"PrismWave/{CurrentVersion}");
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != patch.Size)
            throw new InvalidDataException("Wrong update size.");
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var temp = path + $".{Guid.NewGuid():N}.part";
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                long written = 0;
                int read, last = -1;
                while ((read = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
                {
                    written += read;
                    if (written > patch.Size) throw new InvalidDataException("Oversized update.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    var percent = (int)(written * 100 / patch.Size);
                    if (percent != last) progress.Report(last = percent);
                }
                if (written != patch.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(patch.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Update verification failed.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<bool> MatchesAsync(FileStream stream, UpdatePatch patch, CancellationToken token) =>
        stream.Length == patch.Size && Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false))
            .Equals(patch.Sha256, StringComparison.OrdinalIgnoreCase);

    public async Task StartInstallerAsync(UpdateCheckResult release, CancellationToken token)
    {
        var (patch, path) = GetPatch(release);
        // Deny writers and deletion between the last verification and process creation.
        await using var file = File.OpenRead(path);
        if (!await MatchesAsync(file, patch, token).ConfigureAwait(false)) throw new InvalidDataException("Update changed.");
        var info = new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = _patchDirectory };
        info.ArgumentList.Add("/UPDATE");
        info.ArgumentList.Add("/SILENT");
        info.ArgumentList.Add("/NORESTART");
        info.ArgumentList.Add("/SP-");
        if (_installation is not null) info.ArgumentList.Add(_installation.Value ?? throw new InvalidOperationException("Installation not found."));
        info.ArgumentList.Add("/DIR=" + Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        info.ArgumentList.Add($"/WAITPID={Environment.ProcessId}");
        await Task.Run(() => _launch(info), token).ConfigureAwait(false);
    }
}
