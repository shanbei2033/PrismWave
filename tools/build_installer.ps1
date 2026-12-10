# Build the Windows x64 self-contained installer. Requires .NET 10 and Inno Setup 6.
[CmdletBinding()]
param(
    [string]$Version,
    [string]$IsccPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
$projectPath = Join-Path $repoRoot 'src\PrismWave.Avalonia\PrismWave.Avalonia.csproj'
[xml]$projectXml = Get-Content -LiteralPath $projectPath -Raw
$projectVersion = [string]$projectXml.Project.PropertyGroup.Version
if (-not $Version) { $Version = $projectVersion }
if ($Version -notmatch '^\d+\.\d+\.\d+$' -or $Version -ne $projectVersion) {
    throw 'Installer version must match the stable version in the application project.'
}

if (-not $IsccPath) {
    $compilerCommand = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($compilerCommand) { $IsccPath = $compilerCommand.Source }
    foreach ($candidate in @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
    )) {
        if (-not $IsccPath -and (Test-Path -LiteralPath $candidate)) { $IsccPath = $candidate }
    }
}
if (-not $IsccPath -or -not (Test-Path -LiteralPath $IsccPath)) {
    throw 'Inno Setup 6 compiler not found. Install it or supply -IsccPath.'
}

$artifactsRoot = [IO.Path]::GetFullPath((Join-Path $repoRoot 'artifacts'))
$releaseDir = Join-Path $artifactsRoot ('release-v' + $Version)
$payloadDir = [IO.Path]::GetFullPath((Join-Path $releaseDir 'payload-win-x64'))
if (-not $payloadDir.StartsWith($artifactsRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
    (Split-Path $payloadDir -Leaf) -ne 'payload-win-x64') {
    throw 'Payload path is outside the release artifacts directory.'
}
if (Test-Path -LiteralPath $payloadDir) { Remove-Item -LiteralPath $payloadDir -Recurse -Force }
New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

dotnet publish $projectPath -c Release -r win-x64 --self-contained true `
    -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -o $payloadDir
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $payloadDir 'LICENSE')
foreach ($required in @('PrismWave.Avalonia.exe', 'PrismWave.Avalonia.dll', 'PrismWave.Core.dll',
    'Native\libmpv-2.dll', 'coreclr.dll', 'hostfxr.dll', 'SkiaSharp.dll', 'libSkiaSharp.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $payloadDir $required))) { throw ('Missing payload file: ' + $required) }
}

Write-Output 'Compiling the Windows x64 installer...'
& $IsccPath '/Q' `
    ('/DMyAppVersion=' + $Version) ('/DPayloadDir=' + $payloadDir) `
    ('/DInstallerOutputDir=' + $releaseDir) (Join-Path $PSScriptRoot 'setup.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
$installerPath = Join-Path $releaseDir ('PrismWave-Setup-' + $Version + '.exe')
if (-not (Test-Path -LiteralPath $installerPath)) { throw 'Installer output was not generated.' }
$installerHash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
$checksumPath = $installerPath + '.sha256'
$checksumTemp = $checksumPath + '.tmp'
[IO.File]::WriteAllText($checksumTemp, $installerHash + '  ' + (Split-Path $installerPath -Leaf) + [Environment]::NewLine,
    [Text.UTF8Encoding]::new($false))
Move-Item -LiteralPath $checksumTemp -Destination $checksumPath -Force
Get-Item -LiteralPath $installerPath | Select-Object FullName, Length
Write-Output ('SHA-256: ' + $installerHash)
