# Verify a draft or published release. -Upload only adds missing assets, never replaces them.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('\A[0-9]+\.[0-9]+\.[0-9]+\z')]
    [string]$Version,
    [switch]$Upload,
    [switch]$LegacyPatches
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'release_assets.ps1')
$repo = 'shanbei2033/PrismWave'
$dir = Join-Path (Split-Path $PSScriptRoot -Parent) "artifacts/release-v$Version"

# Do not rely on local tags, a shallow clone or just the most recent page of releases.
$releases = gh api "repos/$repo/releases?per_page=100" --paginate --jq '.[] | {id,tag_name,draft,prerelease}' |
    ForEach-Object { $_ | ConvertFrom-Json }
if ($LASTEXITCODE -ne 0 -or !$releases) { throw 'Cannot enumerate official releases.' }
$target = @($releases | Where-Object { $_.tag_name -ceq "v$Version" -and !$_.prerelease })
if ($target.Count -ne 1) { throw "Expected one stable release or draft v$Version." }
$names = @("PrismWave-Setup-$Version.exe")
if ($LegacyPatches) {
    $universalName = "PrismWave-Patch-$Version.exe"
    if (Test-Path -LiteralPath (Join-Path $dir $universalName)) {
        $names += $universalName
    }
    $tags = $releases | Where-Object { !$_.draft -and !$_.prerelease } | Select-Object -ExpandProperty tag_name
    $sources = @(Get-PatchSources -Tags $tags -To $Version | Sort-Object { [version]$_ } -Unique)
    foreach ($from in $sources) { $names += "PrismWave-Patch-$from-$Version.exe" }
    $summary = "Direct upgrades from: $($sources -join ', ')"
} else {
    $names += "PrismWave-Patch-$Version.exe"
    $summary = "Single universal patch (>= 2.5.0 -> $Version)"
}
$expected = @{}
foreach ($name in $names) {
    $path = Join-Path $dir $name
    if (!(Test-Path -LiteralPath $path)) {
        $hint = if ($LegacyPatches) { "build_installer.ps1 -Version $Version -LegacyPatches" } else { "build_installer.ps1 -Version $Version -UniversalPatch" }
        throw "Missing $name. Restore the original payload and run $hint."
    }
    Assert-ReleaseAsset $path
    foreach ($file in @($path, "$path.sha256")) {
        $expected[(Split-Path $file -Leaf)] = 'sha256:' + (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

function Get-MissingAssets {
    $remote = @{}
    gh api "repos/$repo/releases/$($target[0].id)/assets?per_page=100" --paginate --jq '.[] | {name,state,digest}' |
        ForEach-Object {
            $asset = $_ | ConvertFrom-Json
            $remote[$asset.name] = $asset
        }
    if ($LASTEXITCODE -ne 0) { throw "Cannot enumerate assets for v$Version." }
    foreach ($name in $expected.Keys) {
        $asset = $remote[$name]
        if (!$asset) { Join-Path $dir $name }
        elseif ($asset.name -cne $name -or $asset.state -ne 'uploaded' -or $asset.digest -ne $expected[$name]) {
            throw "Remote asset differs: $name. Refusing to replace it."
        }
    }
}

$missing = @(Get-MissingAssets)
if ($Upload -and $missing.Count) {
    foreach ($file in $missing) {
        gh release upload "v$Version" --repo $repo $file
        if ($LASTEXITCODE -ne 0) { throw "Upload failed: $file" }
    }
    $missing = @(Get-MissingAssets)
}
if ($missing.Count) { throw "Missing release assets: $($missing -join ', ')" }
Write-Output "Verified $($expected.Count) assets for v$Version. $summary"
