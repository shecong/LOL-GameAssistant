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

    # Simulate the new server-first build with a full ZIP and distinct per-purpose update archives.
    $release = Join-Path $testRoot 'release'
    $staged = Join-Path $release '服务器更新'
    Export-UpdateServerLayout -AssetDirectory $assets -OutputDirectory $staged | Out-Null
    $indexJson = Get-Content -LiteralPath (Join-Path $staged 'update.json') -Raw
    foreach ($runtime in $runtimes) {
        $folder = Join-Path $staged "v$version/$runtime"
        $manifestPath = Join-Path $folder 'update.json'
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
        $suffixes = @{ portableUpdate = 'portable'; ocr = 'ocr-1.0.0'; frameworkDependent = 'fdd' }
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
    $downloads = Join-Path $release '用户下载'
    Complete-UpdateRelease -Directory $release -IndexJson $indexJson -Runtime $runtimes -ServerOnly
    if (Test-Path -LiteralPath $downloads) { throw 'Server-only mode exposed public downloads.' }
    Complete-UpdateRelease -Directory $release -IndexJson $indexJson -Runtime $runtimes
    if (@(Get-ChildItem -LiteralPath $downloads -Force).Count -ne 4) { throw 'Expected exactly four downloads.' }
    foreach ($runtime in $runtimes) {
        $arch = $runtime.Substring(4)
        $folder = Join-Path $staged "v$version/$runtime"
        $expected = @{
            "sc助手-$arch-便携版.zip" = "LOL-GameAssistant-$runtime.zip"
            "sc助手-$arch-安装版.exe" = "sc-assistant-setup-$version-$runtime.exe"
        }
        foreach ($pair in $expected.GetEnumerator()) {
            if ((Get-FileHash -LiteralPath (Join-Path $downloads $pair.Key)).Hash -ne
                (Get-FileHash -LiteralPath (Join-Path $folder $pair.Value)).Hash) { throw "Wrong public file: $($pair.Key)" }
        }
    }
    if ((Export-UpdateServerLayout -AssetDirectory $release) -ne $staged) { throw 'Already staged server output was duplicated.' }
    $copy = Export-UpdateServerLayout -AssetDirectory $release -OutputDirectory (Join-Path $testRoot 'staged-copy')
    if (@(Get-ChildItem -LiteralPath $copy -Recurse -File).Count -ne 15) { throw 'Staged export lost internal archives.' }
    Assert-Fails { Complete-UpdateRelease -Directory $release -IndexJson $indexJson -Runtime $runtimes }
    Write-Host 'PASS: only the validated full ZIP and setup EXE per architecture are exposed. IIS keeps every update archive.'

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
