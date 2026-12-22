using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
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
    [InlineData("2.6.0", "2.6.1")]
    [InlineData("2.6.0", "2.7.0")]
    [InlineData("2.5.4", "2.10.0")]
    [InlineData("2.6.0", "3.0.0")]
    [InlineData("2.99.0", "3.0.0")]
    public async Task SingleUniversalPatchAppliesToAnyInstalledVersionAndIsPreferred(string current, string target)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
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
        Assert.Contains("/UPDATE", invocation.ArgumentList);
        Assert.Contains("/SILENT", invocation.ArgumentList);
        Assert.Contains("/WAITPID=" + Environment.ProcessId, invocation.ArgumentList);
    }

    [Theory]
    [InlineData("2.6.0", "2.6.0")]
    [InlineData("2.7.0", "2.6.0")]
    [InlineData("3.0.0", "2.9.9")]
    public async Task UpToDateOrNewerInstallationDoesNotExposePatch(string current, string target)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var root = $"https://github.com/shanbei2033/PrismWave/releases/download/v{target}/";
        var universalName = $"PrismWave-Patch-{target}.exe";
        var assets = new object[]
        {
            new { name = universalName, browser_download_url = root + universalName, size = _data.Length, digest = "sha256:" + Hash }
        };
        var json = JsonSerializer.Serialize(new { tag_name = "v" + target, assets });
        using var client = new HttpClient(new Handler(_ => new StringContent(json)));
        var release = await new UpdateService(client, current).CheckForUpdatesAsync();
        Assert.Equal(UpdateCheckStatus.UpToDate, release.Status);
        Assert.False(release.HasUpdate);
        Assert.Null(release.Patch);
    }

    [Theory]
    [InlineData("2.6.0", "2.6.0", true, "/ALLUSERS")]
    [InlineData(" v2.6.0+abc123 ", "2.6.0", true, "/ALLUSERS")]
    [InlineData("2.6.0.0", "2.6.0", false, "/CURRENTUSER")]
    [InlineData("2.5.4", "2.6.0", true, null)]
    public void InstallationScopeMatchingNormalizesVersionAndPaths(
        string registeredVersion, string currentVersion, bool inLocalMachine, string? expectedScope)
    {
        if (!OperatingSystem.IsWindows()) return;
        var installDir = Path.Combine(Path.GetTempPath(), "PrismWaveScopeTest");
        var quotedDir = $" \"{installDir}\\\" ";
        var actual = UpdateService.MatchInstallationScope(hive =>
        {
            if (inLocalMachine && hive == RegistryHive.LocalMachine)
                return (registeredVersion, quotedDir);
            if (!inLocalMachine && hive == RegistryHive.CurrentUser)
                return (registeredVersion, installDir + Path.DirectorySeparatorChar);
            return null;
        }, currentVersion, installDir);

        Assert.Equal(expectedScope, actual);
    }

    [Theory]
    [InlineData("2.5.0", "2.5.3")]
    [InlineData("2.5.1", "2.10.0")]
    [InlineData("2.5.2", "4.0.0")]
    public async Task SkippedReleasesUseOnlyTheDirectPatchForThisInstallation(string current, string target)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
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
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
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

    [Fact]
    public async Task UniversalPatchSupportsDualModeAddModifyDeleteAndAtomicRollbackWithInnoSetup()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        var isccPath = FindIscc();
        var repoRoot = FindRepoRoot();
        if (isccPath is null || repoRoot is null) return;

        var sandbox = Path.Combine(_directory, "inno-drill");
        var artifactsDir = Path.Combine(sandbox, "artifacts");
        var testAppId = "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}";
        var uninstallSubKey = $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{testAppId}_is1";
        var installDirManual = Path.Combine(sandbox, "install-manual");
        var installDirInApp = Path.Combine(sandbox, "install-inapp");
        var installDirRollback = Path.Combine(sandbox, "install-rollback");
        var installDirTooOld = Path.Combine(sandbox, "install-too-old");

        Directory.CreateDirectory(artifactsDir);

        try
        {
            // Build tiny real Windows x64 stub executables with exact FileVersion resources so
            // Get-PayloadIndex and ExecAsOriginalUser exercise genuine binaries without touching real artifacts.
            var stubProjectDir = Path.Combine(sandbox, "stub-app");
            Directory.CreateDirectory(stubProjectDir);
            await File.WriteAllTextAsync(Path.Combine(stubProjectDir, "Program.cs"), "return 0;");
            await File.WriteAllTextAsync(Path.Combine(stubProjectDir, "PrismWave.Avalonia.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                    <UseAppHost>true</UseAppHost>
                  </PropertyGroup>
                </Project>
                """);

            async Task<string> CreatePayloadAsync(string version, Action<string> customize)
            {
                var releaseDir = Path.Combine(artifactsDir, $"release-v{version}");
                var payloadDir = Path.Combine(releaseDir, "payload-win-x64");
                Directory.CreateDirectory(payloadDir);
                Directory.CreateDirectory(Path.Combine(payloadDir, "Native"));

                var stubOut = Path.Combine(sandbox, $"stub-out-{version}");
                var buildExit = await RunProcessAsync("dotnet",
                    $"build \"{Path.Combine(stubProjectDir, "PrismWave.Avalonia.csproj")}\" -c Release -o \"{stubOut}\" -p:Version={version} -p:FileVersion={version}.0 -p:AssemblyVersion={version}.0 -v quiet --nologo");
                Assert.Equal(0, buildExit.ExitCode);

                File.Copy(Path.Combine(stubOut, "PrismWave.Avalonia.exe"), Path.Combine(payloadDir, "PrismWave.Avalonia.exe"), true);
                await File.WriteAllTextAsync(Path.Combine(payloadDir, "PrismWave.Avalonia.dll"), $"avalonia-dll-{version}");
                await File.WriteAllTextAsync(Path.Combine(payloadDir, "PrismWave.Core.dll"), $"core-dll-{version}");
                await File.WriteAllTextAsync(Path.Combine(payloadDir, "Native", "libmpv-2.dll"), "shared-libmpv-binary");
                await File.WriteAllTextAsync(Path.Combine(payloadDir, "coreclr.dll"), "shared-coreclr-binary");
                await File.WriteAllTextAsync(Path.Combine(payloadDir, "hostfxr.dll"), "shared-hostfxr-binary");
                await File.WriteAllTextAsync(Path.Combine(payloadDir, "SkiaSharp.dll"), "shared-skiasharp-binary");
                await File.WriteAllTextAsync(Path.Combine(payloadDir, "libSkiaSharp.dll"), "shared-libskiasharp-binary");
                await File.WriteAllTextAsync(Path.Combine(payloadDir, "shared-runtime.bin"), "constant-runtime-content");
                customize(payloadDir);
                return payloadDir;
            }

            var payload240 = await CreatePayloadAsync("2.4.0", dir =>
            {
                File.WriteAllText(Path.Combine(dir, "changed-asset.dat"), "asset-v2.4.0");
            });
            var payload250 = await CreatePayloadAsync("2.5.0", dir =>
            {
                File.WriteAllText(Path.Combine(dir, "changed-asset.dat"), "asset-v2.5.0");
                File.WriteAllText(Path.Combine(dir, "legacy-250.dll"), "obsolete-from-2.5.0");
                Directory.CreateDirectory(Path.Combine(dir, "old-dir", "sub"));
                File.WriteAllText(Path.Combine(dir, "old-dir", "sub", "deprecated.dat"), "deprecated-payload");
            });
            var payload260 = await CreatePayloadAsync("2.6.0", dir =>
            {
                File.WriteAllText(Path.Combine(dir, "changed-asset.dat"), "asset-v2.6.0");
                File.WriteAllText(Path.Combine(dir, "only-in-260.dll"), "obsolete-from-2.6.0");
                Directory.CreateDirectory(Path.Combine(dir, "old-dir", "sub"));
                File.WriteAllText(Path.Combine(dir, "old-dir", "sub", "deprecated.dat"), "deprecated-payload");
            });
            _ = await CreatePayloadAsync("3.0.0", dir =>
            {
                File.WriteAllText(Path.Combine(dir, "changed-asset.dat"), "asset-v3.0.0");
                Directory.CreateDirectory(Path.Combine(dir, "new-dir"));
                File.WriteAllText(Path.Combine(dir, "new-dir", "added-feature.dat"), "added-in-3.0.0");
            });

            var setupIss = Path.Combine(repoRoot, "tools", "setup.iss");
            var buildPatchPs1 = Path.Combine(repoRoot, "tools", "build_patch.ps1");

            async Task<string> CompileFullInstallerAsync(string version, string payloadDir)
            {
                var outDir = Path.Combine(artifactsDir, $"release-v{version}");
                var compile = await RunProcessAsync(isccPath,
                    $"/Q \"/DMyAppVersion={version}\" \"/DMyAppId={testAppId}\" \"/DPayloadDir={payloadDir}\" \"/DInstallerOutputDir={outDir}\" \"{setupIss}\"");
                Assert.True(compile.ExitCode == 0, $"Full ISCC failed ({compile.ExitCode}): {compile.Output}");
                var setupExe = Path.Combine(outDir, $"PrismWave-Setup-{version}.exe");
                Assert.True(File.Exists(setupExe));
                return setupExe;
            }

            var setup240 = await CompileFullInstallerAsync("2.4.0", payload240);
            var setup250 = await CompileFullInstallerAsync("2.5.0", payload250);
            var setup260 = await CompileFullInstallerAsync("2.6.0", payload260);

            // Compile the real single universal patch (>= 2.5.0 -> 3.0.0) using production tools/build_patch.ps1.
            var buildScript = $$"""
                $ErrorActionPreference = 'Stop'
                $IsccPath = '{{EscapePs(isccPath)}}'
                $artifactsRoot = '{{EscapePs(artifactsDir)}}'
                $requiredFiles = @('PrismWave.Avalonia.exe', 'PrismWave.Avalonia.dll', 'PrismWave.Core.dll',
                    'Native\libmpv-2.dll', 'coreclr.dll', 'hostfxr.dll', 'SkiaSharp.dll', 'libSkiaSharp.dll')
                function Write-InstallerChecksum([string]$installerPath) {
                    $hash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
                    [IO.File]::WriteAllText($installerPath + '.sha256', $hash + '  ' + (Split-Path $installerPath -Leaf) + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
                }
                . '{{EscapePs(buildPatchPs1)}}'
                New-PrismWaveUniversalPatch -To '3.0.0' -BaseVersion '2.5.0' -AppId '{{EscapePs(testAppId)}}'
                """;
            var patchBuild = await RunPowerShellAsync(buildScript);
            Assert.True(patchBuild.ExitCode == 0, $"Universal patch build failed ({patchBuild.ExitCode}): {patchBuild.Output}");
            var universalPatch300 = Path.Combine(artifactsDir, "release-v3.0.0", "PrismWave-Patch-3.0.0.exe");
            Assert.True(File.Exists(universalPatch300));
            Assert.True(File.Exists(universalPatch300 + ".sha256"));

            var userStartMenuDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Start Menu", "Programs", "PrismWave");
            var userStartMenuExistedBefore = Directory.Exists(userStartMenuDir);

            // Guardrail 1: Manual double-click when PrismWave is NOT installed must be rejected cleanly.
            CleanupTestInstallation(uninstallSubKey, installDirManual);
            var notInstalled = await RunProcessAsync(universalPatch300, "/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-");
            Assert.NotEqual(0, notInstalled.ExitCode);

            // Guardrail 2: Manual double-click on version below PatchMinVersion (2.4.0 < 2.5.0) must be rejected cleanly.
            var install240 = await RunProcessAsync(setup240, $"/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOICONS \"/DIR={installDirTooOld}\"");
            Assert.Equal(0, install240.ExitCode);
            var tooOld = await RunProcessAsync(universalPatch300, "/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-");
            Assert.NotEqual(0, tooOld.ExitCode);
            Assert.Equal("2.4.0", ReadDisplayVersion(uninstallSubKey));
            CleanupTestInstallation(uninstallSubKey, installDirTooOld);

            // Mode A: Manual double-click mode (NO /UPDATE, NO /DIR, NO /WAITPID) upgrading 2.5.0 -> 3.0.0.
            var install250 = await RunProcessAsync(setup250, $"/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOICONS \"/DIR={installDirManual}\"");
            Assert.Equal(0, install250.ExitCode);
            Assert.Equal("2.5.0", ReadDisplayVersion(uninstallSubKey));
            Assert.True(File.Exists(Path.Combine(installDirManual, "legacy-250.dll")));
            Assert.True(File.Exists(Path.Combine(installDirManual, "old-dir", "sub", "deprecated.dat")));

            var manualUpgrade = await RunProcessAsync(universalPatch300, "/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-");
            Assert.True(manualUpgrade.ExitCode == 0, $"Manual universal patch failed ({manualUpgrade.ExitCode}): {manualUpgrade.Output}");
            Assert.Equal("3.0.0", ReadDisplayVersion(uninstallSubKey));
            Assert.Equal("asset-v3.0.0", await File.ReadAllTextAsync(Path.Combine(installDirManual, "changed-asset.dat")));
            Assert.Equal("added-in-3.0.0", await File.ReadAllTextAsync(Path.Combine(installDirManual, "new-dir", "added-feature.dat")));
            Assert.Equal("constant-runtime-content", await File.ReadAllTextAsync(Path.Combine(installDirManual, "shared-runtime.bin")));
            Assert.False(File.Exists(Path.Combine(installDirManual, "legacy-250.dll")));
            Assert.False(File.Exists(Path.Combine(installDirManual, "old-dir", "sub", "deprecated.dat")));
            Assert.False(Directory.Exists(Path.Combine(installDirManual, "old-dir")));

            // Guardrail 3: Re-running manual double-click when already on 3.0.0 (>= target) must be rejected cleanly.
            var alreadyLatest = await RunProcessAsync(universalPatch300, "/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-");
            Assert.NotEqual(0, alreadyLatest.ExitCode);
            CleanupTestInstallation(uninstallSubKey, installDirManual);

            // Mode B: In-app silent /UPDATE mode upgrading 2.6.0 -> 3.0.0 (removes 2.6.0-only obsolete file too).
            var install260 = await RunProcessAsync(setup260, $"/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOICONS \"/DIR={installDirInApp}\"");
            Assert.Equal(0, install260.ExitCode);
            Assert.True(File.Exists(Path.Combine(installDirInApp, "only-in-260.dll")));

            // Spawn a short-lived dummy process so /WAITPID waits on a real exiting PID just like PrismWave does.
            using var shortClient = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 1 127.0.0.1 >nul")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            })!;
            var inAppUpgrade = await RunProcessAsync(universalPatch300,
                $"/UPDATE /SILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CURRENTUSER \"/DIR={installDirInApp}\" /WAITPID={shortClient.Id}");
            shortClient.WaitForExit(5000);
            Assert.True(inAppUpgrade.ExitCode == 0, $"In-app /UPDATE universal patch failed ({inAppUpgrade.ExitCode}): {inAppUpgrade.Output}");
            Assert.Equal("3.0.0", ReadDisplayVersion(uninstallSubKey));
            Assert.Equal("asset-v3.0.0", await File.ReadAllTextAsync(Path.Combine(installDirInApp, "changed-asset.dat")));
            Assert.Equal("added-in-3.0.0", await File.ReadAllTextAsync(Path.Combine(installDirInApp, "new-dir", "added-feature.dat")));
            Assert.False(File.Exists(Path.Combine(installDirInApp, "only-in-260.dll")));
            Assert.False(File.Exists(Path.Combine(installDirInApp, "old-dir", "sub", "deprecated.dat")));
            Assert.False(Directory.Exists(Path.Combine(installDirInApp, "old-dir")));
            CleanupTestInstallation(uninstallSubKey, installDirInApp);

            // Atomic Rollback Drill: Trigger VerifyPatch(True) failure after files are modified, added, and deleted.
            var installRollback = await RunProcessAsync(setup260, $"/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOICONS \"/DIR={installDirRollback}\"");
            Assert.Equal(0, installRollback.ExitCode);

            var badStage = Path.Combine(sandbox, "bad-patch-stage");
            var badPayload = Path.Combine(badStage, "payload");
            Directory.CreateDirectory(Path.Combine(badPayload, "new-dir"));
            await File.WriteAllTextAsync(Path.Combine(badPayload, "changed-asset.dat"), "asset-v3.0.0-corrupt-drill");
            await File.WriteAllTextAsync(Path.Combine(badPayload, "new-dir", "added-feature.dat"), "added-should-rollback");

            var utf8Bom = new UTF8Encoding(true);
            await File.WriteAllLinesAsync(Path.Combine(badStage, "files.iss"),
            [
                @"Source: ""{#PayloadDir}\payload\changed-asset.dat""; DestDir: ""{app}""; Flags: ignoreversion",
                @"Source: ""{#PayloadDir}\payload\new-dir\added-feature.dat""; DestDir: ""{app}\new-dir""; Flags: ignoreversion"
            ], utf8Bom);
            var sharedHash = Convert.ToHexString(SHA256.HashData("constant-runtime-content"u8.ToArray()));
            var addedHash = Convert.ToHexString(SHA256.HashData("added-should-rollback"u8.ToArray()));
            var bogusExpectedHash = new string('0', 64);
            await File.WriteAllLinesAsync(Path.Combine(badStage, "checks.iss"),
            [
                $"  CheckRuntimeFile('shared-runtime.bin', '{sharedHash}');",
                $"  CheckOverlayFile('changed-asset.dat', '{bogusExpectedHash}');",
                $"  CheckOverlayFile('new-dir\\added-feature.dat', '{addedHash}');",
                "  CheckObsoleteFile('only-in-260.dll');",
                "  CheckObsoleteFile('old-dir\\sub\\deprecated.dat');"
            ], utf8Bom);

            var badCompile = await RunProcessAsync(isccPath,
                $"/Q \"/DMyAppVersion=3.0.0\" /DUniversalPatch=1 \"/DPatchMinVersion=2.5.0\" \"/DMyAppId={testAppId}\" \"/DPayloadDir={badStage}\" \"/DInstallerOutputDir={badStage}\" \"{setupIss}\"");
            Assert.True(badCompile.ExitCode == 0, $"Bad rollback drill ISCC failed ({badCompile.ExitCode}): {badCompile.Output}");
            var badPatchExe = Path.Combine(badStage, "PrismWave-Patch-3.0.0.exe");

            var rollbackRun = await RunProcessAsync(badPatchExe, "/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-");
            Assert.Equal(10, rollbackRun.ExitCode);
            Assert.Equal("asset-v2.6.0", await File.ReadAllTextAsync(Path.Combine(installDirRollback, "changed-asset.dat")));
            Assert.Equal("obsolete-from-2.6.0", await File.ReadAllTextAsync(Path.Combine(installDirRollback, "only-in-260.dll")));
            Assert.Equal("deprecated-payload", await File.ReadAllTextAsync(Path.Combine(installDirRollback, "old-dir", "sub", "deprecated.dat")));
            Assert.False(File.Exists(Path.Combine(installDirRollback, "new-dir", "added-feature.dat")));
            Assert.False(Directory.Exists(Path.Combine(installDirRollback, "new-dir")));
            Assert.Equal("2.6.0", ReadDisplayVersion(uninstallSubKey));

            // Verify /NOICONS prevented creating any user Start Menu shortcuts pointing to the sandbox.
            if (!userStartMenuExistedBefore)
                Assert.False(Directory.Exists(userStartMenuDir), $"Unexpected user Start Menu directory created despite /NOICONS: {userStartMenuDir}");
            else
            {
                foreach (var lnk in Directory.EnumerateFiles(userStartMenuDir, "*.lnk", SearchOption.AllDirectories))
                {
                    var bytes = await File.ReadAllBytesAsync(lnk);
                    var utf16 = Encoding.Unicode.GetString(bytes);
                    var ascii = Encoding.ASCII.GetString(bytes);
                    Assert.DoesNotContain(sandbox, utf16, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain(sandbox, ascii, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
        finally
        {
            CleanupTestInstallation(uninstallSubKey, installDirManual);
            CleanupTestInstallation(uninstallSubKey, installDirInApp);
            CleanupTestInstallation(uninstallSubKey, installDirRollback);
            CleanupTestInstallation(uninstallSubKey, installDirTooOld);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            try { Directory.Delete(_directory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string? FindIscc()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Inno Setup 6", "ISCC.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Inno Setup 6", "ISCC.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Inno Setup 6", "ISCC.exe")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "tools", "setup.iss")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return null;
    }

    private static string EscapePs(string value) => value.Replace("'", "''");

    private static string? ReadDisplayVersion(string uninstallSubKey)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = root.OpenSubKey(uninstallSubKey);
        return key?.GetValue("DisplayVersion") as string;
    }

    private static void CleanupTestInstallation(string uninstallSubKey, string installDir)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
                root.DeleteSubKeyTree(uninstallSubKey, false);
            }
            catch (Exception) { }
        }
        if (Directory.Exists(installDir))
        {
            try { Directory.Delete(installDir, true); } catch (Exception) { }
        }
    }

    private static Task<(int ExitCode, string Output)> RunPowerShellAsync(string script)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return RunProcessAsync("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}");
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(string fileName, string arguments, int timeoutMs = 60_000)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start {fileName}");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeoutCts = new CancellationTokenSource(timeoutMs);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception) { }
            throw new TimeoutException($"Process timed out after {timeoutMs}ms: \"{fileName}\" {arguments}");
        }
        var output = (await stdoutTask) + Environment.NewLine + (await stderrTask);
        return (process.ExitCode, output.Trim());
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpContent> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = respond(request) });
    }
}
