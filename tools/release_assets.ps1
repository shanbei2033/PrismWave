# The first Windows x64 release that can consume in-app patches was 2.5.0.
function Get-PatchSources([string[]]$Tags, [string]$To) {
    if ($To -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') { throw 'Expected a stable x.y.z version.' }
    foreach ($tag in $Tags) {
        if ($tag -cmatch '\Av([0-9]+\.[0-9]+\.[0-9]+)\z') {
            $version = [version]$Matches[1]
            if ($version -ge [version]'2.5.0' -and $version -lt [version]$To) {
                $version.ToString()
            }
        }
    }
}

function Assert-ReleaseAsset([string]$Path) {
    $checksum = (Get-Content -LiteralPath "$Path.sha256" -Raw).Trim()
    $expected = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash + '  ' + (Split-Path $Path -Leaf)
    if ($checksum -ne $expected) { throw "Invalid checksum: $Path" }
}
