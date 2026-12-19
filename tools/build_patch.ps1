# Loaded by build_installer.ps1. Keep the patch path independent of dotnet publish.
. (Join-Path $PSScriptRoot 'release_assets.ps1')

function New-PrismWavePatches([string]$To) {
    $tags = Get-ChildItem -LiteralPath $artifactsRoot -Directory -Filter 'release-v*' |
        ForEach-Object { $_.Name.Substring('release-'.Length) }
    $sources = @(Get-PatchSources -Tags $tags -To $To | Sort-Object { [version]$_ } -Unique)
    $destination = Join-Path $artifactsRoot "release-v$To"
    Assert-ReleaseAsset (Join-Path $destination "PrismWave-Setup-$To.exe")
    $target = Get-PayloadIndex (Join-Path $destination 'payload-win-x64') $To
    foreach ($from in $sources) {
        $output = Join-Path $destination "PrismWave-Patch-$from-$To.exe"
        if (Test-Path -LiteralPath $output) {
            Assert-ReleaseAsset $output
            Write-Output "Keeping verified patch $from -> $To"
            continue
        }
        Write-Output "Building direct patch $from -> $To"
        New-PrismWavePatch -From $from -To $To -Destination $destination -TargetIndex $target
    }
}

function Get-PayloadIndex([string]$Root, [string]$Release) {
    $index = @{}
    foreach ($entry in Get-ChildItem -LiteralPath $Root -Force -Recurse) {
        $name = $entry.FullName.Substring($Root.Length + 1)
        # Only emit literal paths into the generated Inno and Pascal source.
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $entry.Name -notmatch '\A[\p{L}\p{N}._+() -]+\z' -or $entry.Name -match '[ .]$|^ ' -or
            $name -match '^unins[0-9]+\.') { throw "Unsupported payload path: $name" }
        if ($entry.PSIsContainer -or $entry.Extension -eq '.pdb') { continue }
        $index.Add($name, (Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash)
    }
    foreach ($required in $requiredFiles) {
        if (-not $index.ContainsKey($required)) { throw "Missing $Release payload file: $required" }
    }
    $exe = Get-Item -LiteralPath (Join-Path $Root 'PrismWave.Avalonia.exe')
    if ($exe.VersionInfo.FileVersion -ne "$Release.0") {
        throw "Expected $Release.0, found $($exe.VersionInfo.FileVersion) in $exe"
    }
    return $index
}

function New-PrismWavePatch([string]$From, [string]$To, [string]$Destination, [hashtable]$TargetIndex) {
    foreach ($release in $From, $To) {
        if ($release -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') { throw 'Expected a stable x.y.z version.' }
    }
    if ([version]$From -ge [version]$To) { throw 'Patch target must be newer than the baseline.' }
    $oldRoot = Join-Path $artifactsRoot "release-v$From\payload-win-x64"
    $newRoot = Join-Path $artifactsRoot "release-v$To\payload-win-x64"
    $old = Get-PayloadIndex $oldRoot $From
    $new = $TargetIndex
    if ($null -eq $new) { $new = Get-PayloadIndex $newRoot $To }
    $removed = @($old.Keys | Where-Object { -not $new.ContainsKey($_) })
    if ($removed.Count) { throw "Patch cannot safely remove files. Use a full installer. Removed: $($removed -join ', ')" }

    $changed = @($new.Keys | Where-Object { $new[$_] -ne $old[$_] } | Sort-Object)
    if (-not $changed.Count) { throw 'No payload changes.' }
    Write-Output ("Baseline: {0} files. Patch: {1} files." -f $old.Count, $changed.Count)
    Write-Output $changed
    if (-not $Destination) { $Destination = Join-Path $artifactsRoot "release-v$To" }
    $Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
    foreach ($root in $oldRoot, $newRoot) {
        if (($Destination + '\').StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Output must be outside both payloads.'
        }
    }
    $fileName = "PrismWave-Patch-$From-$To.exe"
    $output = Join-Path $Destination $fileName
    if ((Test-Path -LiteralPath $output) -or (Test-Path -LiteralPath "$output.sha256")) {
        throw "Patch output already exists. Choose a fresh -OutputDir: $Destination"
    }
    $stage = Join-Path $Destination ([guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    try {
        $files = foreach ($name in $changed) {
            $copy = Join-Path $stage "payload\$name"
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($copy)) | Out-Null
            [IO.File]::Copy((Join-Path $newRoot $name), $copy)
            if ((Get-FileHash -LiteralPath $copy).Hash -ne $new[$name]) { throw "Payload changed during build: $name" }
            $dir = [IO.Path]::GetDirectoryName($name)
            if ($dir) { $dir = '\' + $dir }
            'Source: "{#PayloadDir}\payload\' + $name + '"; DestDir: "{app}' + $dir + '"; Flags: ignoreversion'
        }
        $checks = foreach ($name in ($new.Keys | Sort-Object)) {
            "  CheckPatchFile('$name', '$($old[$name])', '$($new[$name])');"
        }
        $encoding = [Text.UTF8Encoding]::new($true)
        [IO.File]::WriteAllLines((Join-Path $stage 'files.iss'), [string[]]$files, $encoding)
        [IO.File]::WriteAllLines((Join-Path $stage 'checks.iss'), [string[]]$checks, $encoding)
        & $IsccPath '/Q' ("/DMyAppVersion=$To") ("/DPatchFrom=$From") ("/DPayloadDir=$stage") `
            ("/DInstallerOutputDir=$stage") (Join-Path $PSScriptRoot 'setup.iss')
        if ($LASTEXITCODE -ne 0) { throw 'Inno Setup patch compilation failed.' }
        $compiled = Join-Path $stage $fileName
        if ((Get-Item -LiteralPath $compiled).Length -gt 128MB) { throw 'Patch exceeds the client limit of 128 MiB. Use a full installer.' }
        Write-InstallerChecksum $compiled | Out-Null
        [IO.File]::Move($compiled, $output)
        [IO.File]::Move("$compiled.sha256", "$output.sha256")
        Get-Item -LiteralPath $output, "$output.sha256" | Select-Object FullName, Length
        Get-Content -LiteralPath "$output.sha256"
    } finally {
        if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($stage)) -eq $Destination.TrimEnd('\')) {
            Remove-Item -LiteralPath $stage -Recurse -Force
        }
    }
}
