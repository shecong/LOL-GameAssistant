#requires -Version 7.0
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'UpdatePublishing.ps1')
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('server-release-' + [Guid]::NewGuid().ToString('N'))
$assets = Join-Path $testRoot 'assets'
New-Item -ItemType Directory -Path $assets -Force | Out-Null
function Assert-Fails([scriptblock]$Action) {
    $failed = $false
    try { & $Action | Out-Null } catch { $failed = $true }
    if (-not $failed) { throw 'Invalid release was accepted.' }
}
try {
    $version = '1.2.3'
    $runtimes = @('win-x64', 'win-x86')
    [IO.File]::WriteAllText((Join-Path $assets 'update.json'), (New-UpdateIndexJson -Version $version))
    foreach ($runtime in $runtimes) {
        $zipName = "LOL-GameAssistant-$runtime.zip"
        $zipPath = Join-Path $assets $zipName
        [IO.File]::WriteAllText($zipPath, "original-zip-bytes-$runtime")
        $manifest = @{ schemaVersion=1; version=$version; runtime=$runtime; package=$zipName;
            size=(Get-Item $zipPath).Length; sha256=(Get-FileHash $zipPath).Hash.ToLowerInvariant(); entryExecutable='sc助手.exe' }
        [IO.File]::WriteAllText((Join-Path $assets "update-$runtime.json"), ($manifest | ConvertTo-Json))
        $setupName = "sc-assistant-setup-$version-$runtime.exe"
        $setup = Join-Path $assets $setupName
        [IO.File]::WriteAllText($setup, "original-installer-bytes-$runtime")
        [IO.File]::WriteAllText("$setup.sha256", "$((Get-FileHash $setup).Hash.ToLowerInvariant())  $setupName`n")
    }
    $server = Export-UpdateServerLayout -AssetDirectory $assets
    foreach ($runtime in $runtimes) {
        $folder = Join-Path $server "v$version/$runtime"
        foreach ($name in @("LOL-GameAssistant-$runtime.zip", "sc-assistant-setup-$version-$runtime.exe",
            "sc-assistant-setup-$version-$runtime.exe.sha256")) {
            if ((Get-FileHash (Join-Path $folder $name)).Hash -ne (Get-FileHash (Join-Path $assets $name)).Hash) {
                throw "Export changed the original bytes: $name"
            }
        }
        if ((Get-FileHash (Join-Path $folder 'update.json')).Hash -ne
            (Get-FileHash (Join-Path $assets "update-$runtime.json")).Hash) { throw 'Manifest was not copied correctly.' }
    }
    if (@(Get-ChildItem $server -Recurse -File).Count -ne 9) { throw 'Unexpected server layout.' }
    if ((Get-FileHash (Join-Path $server 'update.json')).Hash -ne (Get-FileHash (Join-Path $assets 'update.json')).Hash) {
        throw 'Root index differs.'
    }
    Export-UpdateServerLayout -AssetDirectory $assets | Out-Null
    Write-Host 'PASS: both architectures, installers, manifests and repeated export preserve original bytes.'

    # Preparing an IIS layout from an old, already-built release must not roll back the root index.
    $newer = Join-Path $testRoot 'newer-server'
    New-Item -ItemType Directory -Path $newer | Out-Null
    $existingIndex = Join-Path $newer 'update.json'
    [IO.File]::WriteAllText($existingIndex, (New-UpdateIndexJson -Version '1.10.0'))
    $before = (Get-FileHash -LiteralPath $existingIndex).Hash
    Assert-Fails { Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory $newer }
    if ((Get-FileHash -LiteralPath $existingIndex).Hash -ne $before -or (Test-Path -LiteralPath (Join-Path $newer "v$version"))) {
        throw 'A rejected downgrade changed the existing output.'
    }
    Write-Host 'PASS: older prebuilt releases cannot overwrite a newer server index.'

    $multi = Join-Path $testRoot 'dual-server'
    $dualIndex = Join-Path $multi 'update.json'
    foreach ($arch in $runtimes) {
        $previous = Join-Path $multi "v1.2.2/$arch"
        New-Item -ItemType Directory -Force -Path $previous | Out-Null
        [IO.File]::WriteAllText((Join-Path $previous 'update.json'), '{}')
    }
    [IO.File]::WriteAllText($dualIndex, (New-UpdateIndexJson -Version '1.2.2'))
    Assert-Fails { Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory $multi -Runtime win-x64 }
    if ((Get-Content -LiteralPath $dualIndex -Raw | ConvertFrom-Json).version -ne '1.2.2') { throw 'Lost x86 channel.' }
    Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory $multi | Out-Null
    if ((Get-Content -LiteralPath $dualIndex -Raw | ConvertFrom-Json).version -ne $version) { throw 'Dual update blocked.' }
    Write-Host 'PASS: existing dual-architecture targets require both architectures before advancing.'

    # When the installer is skipped there must be just one self-contained ZIP per architecture.
    $portableRelease = Join-Path $testRoot 'portable-release'
    $portableServer = Join-Path $portableRelease 'server'
    Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory $portableServer -SkipInstaller | Out-Null
    $portableIndex = Get-Content -LiteralPath (Join-Path $portableServer 'update.json') -Raw
    Complete-UpdateRelease -Directory $portableRelease -IndexJson $portableIndex -Runtime $runtimes -SkipInstaller
    foreach ($runtime in $runtimes) {
        $folder = Join-Path $portableServer "v$version/$runtime"
        $name = "LOL-GameAssistant-$runtime.zip"
        $expected = (Get-FileHash -LiteralPath (Join-Path $assets $name)).Hash
        if (@(Get-ChildItem -LiteralPath $folder -File).Count -ne 2) { throw "Unexpected portable files for $runtime." }
        foreach ($manifestPath in @((Join-Path $folder 'update.json'), (Join-Path $portableRelease "update-$runtime.json"))) {
            $data = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
            if ($data.package -cne $name -or $data.sha256 -ine $expected -or $data.Contains('portableUpdate') -or
                $data.Contains('frameworkDependent') -or $data.Contains('ocr')) {
                throw "Portable-only manifest must reference exactly the full package: $manifestPath"
            }
            $zip = Join-Path (Split-Path $manifestPath -Parent) $name
            if ((Get-FileHash -LiteralPath $zip).Hash -ine $expected) { throw "Incorrect portable package: $zip" }
        }
    }
    if (@(Get-ChildItem -LiteralPath $portableRelease -File -Filter '*.zip').Count -ne $runtimes.Count) {
        throw 'Public downloads should contain exactly one ZIP per architecture.'
    }
    Write-Host 'PASS: the portable-only release references one identical complete ZIP on GitHub and IIS per architecture.'

    # Only the installer channel adds an FDD package and a separate OCR archive.
    $release = Join-Path $testRoot 'release'
    $staged = Join-Path $release 'server'
    Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory $staged | Out-Null
    $indexJson = Get-Content -LiteralPath (Join-Path $staged 'update.json') -Raw
    foreach ($runtime in $runtimes) {
        $folder = Join-Path $staged "v$version/$runtime"
        $manifestPath = Join-Path $folder 'update.json'
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
        $suffixes = @{ ocr = 'ocr-1.0.0'; frameworkDependent = 'fdd' }
        foreach ($kind in $suffixes.Keys) {
            $name = "LOL-GameAssistant-$runtime-$($suffixes[$kind]).zip"
            $path = Join-Path $folder $name
            [IO.File]::WriteAllText($path, "internal-$kind-$runtime")
            $manifest[$kind] = @{ package = $name; size = (Get-Item -LiteralPath $path).Length; sha256 = (Get-FileHash -LiteralPath $path).Hash }
        }
        $manifest.ocr.version = '1.0.0'
        $manifest.frameworkDependent.minDesktopRuntime = '11.0.0'
        [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 4))
    }
    Complete-UpdateRelease -Directory $release -IndexJson $indexJson -Runtime $runtimes -ServerOnly
    if (@(Get-ChildItem -LiteralPath $release -Force).Count -ne 1) { throw 'Server-only mode exposed public downloads.' }
    Complete-UpdateRelease -Directory $release -IndexJson $indexJson -Runtime $runtimes
    if (@(Get-ChildItem -LiteralPath $release -File).Count -ne 10) { throw 'Unexpected number of release files.' }
    if ((Get-Content -LiteralPath (Join-Path $release 'update.json') -Raw) -cne $indexJson) { throw 'Missing release index.' }
    if (-not (Test-Path -LiteralPath (Join-Path $release '发布结果.txt'))) { throw 'Missing release summary.' }
    foreach ($runtime in $runtimes) {
        $folder = Join-Path $staged "v$version/$runtime"
        $setupName = "sc-assistant-setup-$version-$runtime.exe"
        $zipName = "LOL-GameAssistant-$runtime.zip"
        foreach ($name in @($zipName, $setupName, "$setupName.sha256")) {
            if ((Get-FileHash -LiteralPath (Join-Path $release $name)).Hash -ne
                (Get-FileHash -LiteralPath (Join-Path $folder $name)).Hash) { throw "Wrong public file: $name" }
        }
        $github = Get-Content -LiteralPath (Join-Path $release "update-$runtime.json") -Raw | ConvertFrom-Json
        if ($github.package -cne $zipName -or $github.runtime -cne $runtime -or $github.version -ne $version -or
            $github.sha256 -ine (Get-FileHash -LiteralPath (Join-Path $release $zipName)).Hash -or
            $github.ocr -or $github.portableUpdate -or $github.frameworkDependent) {
            throw "GitHub manifest should only reference the complete ZIP for $runtime."
        }
    }
    if ((Export-UpdateServerLayout -AssetDirectory $release) -ne $staged) { throw 'Already staged server output was duplicated.' }
    $copy = Export-UpdateServerLayout -AssetDirectory $release -OutputDirectory (Join-Path $testRoot 'staged-copy')
    if (@(Get-ChildItem -LiteralPath $copy -Recurse -File).Count -ne 13) { throw 'Unexpected number of staged files.' }
    foreach ($runtime in $runtimes) {
        $folder = Join-Path $copy "v$version/$runtime"
        $manifest = Get-Content -LiteralPath (Join-Path $folder 'update.json') -Raw | ConvertFrom-Json -AsHashtable
        if ($manifest.Contains('portableUpdate') -or !$manifest.ocr -or !$manifest.frameworkDependent) {
            throw "Only installer-specific split assets are allowed for $runtime."
        }
        foreach ($asset in @($manifest, $manifest.ocr, $manifest.frameworkDependent)) {
            $file = Join-Path $folder $asset.package
            if ((Get-FileHash -LiteralPath $file).Hash -ine $asset.sha256) { throw "Invalid staged payload: $file" }
        }
    }
    Assert-Fails { Complete-UpdateRelease -Directory $release -IndexJson $indexJson -Runtime $runtimes }
    Write-Host 'PASS: GitHub gets full ZIPs, installers, hashes and manifests. Only IIS also keeps FDD and OCR ZIPs.'

    $x86Manifest = Join-Path $staged "v$version/win-x86/update.json"
    $before = (Get-FileHash -LiteralPath $x86Manifest).Hash
    Assert-Fails { Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory $staged }
    if ((Get-FileHash -LiteralPath $x86Manifest).Hash -ne $before) {
        throw 'A flat manifest replaced an existing server manifest with split packages.'
    }
    $original = Get-Content -LiteralPath $x86Manifest -Raw
    try {
        foreach ($missing in 'ocr', 'frameworkDependent') {
            $unpaired = $original | ConvertFrom-Json -AsHashtable
            $unpaired.Remove($missing)
            [IO.File]::WriteAllText($x86Manifest, ($unpaired | ConvertTo-Json -Depth 4))
            Assert-Fails { Export-UpdateServerLayout -AssetDirectory $release }
        }
        $legacy = $original | ConvertFrom-Json -AsHashtable
        $legacyName = 'LOL-GameAssistant-win-x86-portable.zip'
        $legacyPath = Join-Path (Split-Path $x86Manifest -Parent) $legacyName
        [IO.File]::WriteAllText($legacyPath, 'legacy split package')
        $legacy.portableUpdate = @{ package = $legacyName; size = (Get-Item -LiteralPath $legacyPath).Length;
            sha256 = (Get-FileHash -LiteralPath $legacyPath).Hash }
        [IO.File]::WriteAllText($x86Manifest, ($legacy | ConvertTo-Json -Depth 4))
        Assert-Fails { Export-UpdateServerLayout -AssetDirectory $release }
        Remove-Item -LiteralPath $legacyPath
        $bad = $original | ConvertFrom-Json
        $bad.frameworkDependent.minDesktopRuntime = '11.0.01'
        [IO.File]::WriteAllText($x86Manifest, ($bad | ConvertTo-Json -Depth 4))
        Assert-Fails { Export-UpdateServerLayout -AssetDirectory $release }
    } finally { [IO.File]::WriteAllText($x86Manifest, $original) }
    Write-Host 'PASS: split manifests survive flat exports. Legacy portable splits, unpaired FDD/OCR and malformed runtimes fail validation.'

    $setup = Join-Path $assets "sc-assistant-setup-$version-win-x86.exe"
    [IO.File]::WriteAllText($setup, 'tampered installer')
    $invalidOutput = Join-Path $testRoot 'invalid-output'
    Assert-Fails { Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory $invalidOutput }
    if (Test-Path $invalidOutput) { throw 'Failed validation created partial server output.' }
    $zipOnly = Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory (Join-Path $testRoot 'zip-only') -SkipInstaller
    if (@(Get-ChildItem $zipOnly -Recurse -File).Count -ne 5) { throw 'ZIP-only export contains unexpected files.' }
    [IO.File]::WriteAllText((Join-Path $assets 'LOL-GameAssistant-win-x64.zip'), 'tampered zip')
    Assert-Fails { Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory $invalidOutput -SkipInstaller }
    Assert-Fails { Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory $assets }
    Write-Host 'PASS: corrupted ZIP/installer and identical source/destination rejected; ZIP-only export supported.'
} finally {
    $resolvedTestRoot = [IO.Path]::GetFullPath($testRoot)
    $expectedPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    if (-not $resolvedTestRoot.StartsWith($expectedPrefix, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($resolvedTestRoot) -notmatch '^server-release-[0-9a-f]{32}$') { throw 'Unexpected cleanup path.' }
    Remove-Item -LiteralPath $resolvedTestRoot -Recurse -Force
}
