#requires -Version 7.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../publishing/UpdatePublishing.ps1')
$repository = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$model = Get-UpdateOcrVersion -Repository $repository
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('update-archives-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null

function Read-ArchiveInventory([string]$Path) {
    $files = @{}
    $archive = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        foreach ($file in $archive.Entries) {
            $stream = $file.Open()
            try { $files.Add($file.FullName, (Get-FileHash -InputStream $stream).Hash) }
            finally { $stream.Dispose() }
        }
    } finally { $archive.Dispose() }
    return $files
}

function Read-VerifiedInventory([string]$Directory, $Asset, [string]$ExpectedName) {
    if ($Asset.package -cne $ExpectedName) { throw "Unexpected archive name: $($Asset.package)" }
    $path = Join-Path $Directory $ExpectedName
    if ($Asset.size -ne (Get-Item -LiteralPath $path).Length -or
        $Asset.sha256 -ine (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash) {
        throw "Invalid archive metadata for $ExpectedName."
    }
    return Read-ArchiveInventory $path
}

function Assert-CompleteInventory([string]$Directory, [hashtable]$Files) {
    $manifest = Join-Path $Directory 'update-files.txt'
    if ($Files['update-files.txt'] -ine (Get-FileHash -LiteralPath $manifest).Hash) { throw 'Missing or altered manifest.' }
    $lines = @(Get-Content -LiteralPath $manifest)
    if ($lines.Count -ne $Files.Count - 1) { throw 'Incorrect installed file count.' }
    foreach ($line in $lines) {
        $hash, $name = $line -split '\t', 2
        if ($Files[$name] -ine $hash) { throw "Incorrect installed file: $name" }
    }
}

function Assert-InvalidModels([string]$Directory, [string]$Version, [string]$Case) {
    try { Get-UpdateOcrPaths -Directory $Directory -ModelVersion $Version | Out-Null }
    catch {
        if ($_.Exception.Message -notmatch 'OCR|模型') { throw }
        return
    }
    throw "Accepted invalid OCR payload: $Case"
}

try {
    $probe = Join-Path $testRoot 'ocr-probe'
    $nextVersion = '10.12.31'
    $modelDir = Join-Path $probe "Resources/OCR/$nextVersion"
    New-Item -ItemType Directory -Path $modelDir -Force | Out-Null
    foreach ($file in 'cls.onnx','rec.onnx','det.onnx','dict.txt') {
        [IO.File]::WriteAllText((Join-Path $modelDir $file), "fixture $file")
    }
    $paths = @(Get-UpdateOcrPaths -Directory $probe -ModelVersion $nextVersion)
    if ($paths.Count -ne 4) { throw 'Expected four models for the new version.' }
    foreach ($bad in '1.2','1.2.3.4','1.02.3','2147483648.0.0','1.2.3-beta') {
        if (Test-UpdateOcrVersion $bad) { throw "Accepted malformed model version $bad" }
    }
    Assert-InvalidModels $probe '1.0.0' 'version does not match configuration'
    Write-Host 'PASS: OCR accepts a new canonical three-part version and rejects invalid or mismatched versions.'

    foreach ($relative in $paths) {
        $file = Join-Path $probe $relative
        Remove-Item -LiteralPath $file
        Assert-InvalidModels $probe $nextVersion "missing $relative"
        [IO.File]::WriteAllText($file, '')
        Assert-InvalidModels $probe $nextVersion "empty $relative"
        [IO.File]::WriteAllText($file, 'fixture')
    }
    Write-Host 'PASS: each missing or empty OCR model is rejected.'

    $legacy = Join-Path $probe 'Sdcb.SimdPaddleOCR.Models.ChineseV6Small.dll'
    [IO.File]::WriteAllText($legacy, 'fixture')
    Assert-InvalidModels $probe $nextVersion 'mixed legacy and external models'
    Remove-Item -LiteralPath $legacy
    $extra = Join-Path $modelDir 'extra'
    New-Item -ItemType Directory -Path $extra | Out-Null
    Assert-InvalidModels $probe $nextVersion 'unexpected subdirectory'
    Remove-Item -LiteralPath $extra
    $stale = Join-Path $probe 'Resources/OCR/1.0.0'
    New-Item -ItemType Directory -Path $stale | Out-Null
    Assert-InvalidModels $probe $nextVersion 'empty previous version'
    [IO.File]::WriteAllText((Join-Path $stale 'rec.onnx'), 'old')
    Assert-InvalidModels $probe $nextVersion 'stale previous version'
    Write-Host 'PASS: legacy DLLs, extra directories and multiple OCR versions are rejected.'

    foreach ($arch in 'win-x86','win-x64') {
        foreach ($channel in 'portable','fdd') {
            $payload = Join-Path $testRoot "$arch-$channel"
            $modelDir = Join-Path $payload "Resources/OCR/$model"
            New-Item -ItemType Directory -Path $modelDir -Force | Out-Null
            foreach ($file in 'cls.onnx','rec.onnx','det.onnx','dict.txt') {
                [IO.File]::WriteAllText((Join-Path $modelDir $file), "fixture $model $file")
            }
            [IO.File]::WriteAllText((Join-Path $payload 'sc助手.exe'), "fixture $arch $channel")
            [IO.File]::WriteAllText((Join-Path $payload 'Updater.exe'), "fixture $arch")
            if ($channel -eq 'portable') { [IO.File]::WriteAllText((Join-Path $payload 'coreclr.dll'), $arch) }
            Write-UpdateFileList -Directory $payload
        }
        $portable = Join-Path $testRoot "$arch-portable"
        $fdd = Join-Path $testRoot "$arch-fdd"
        $paths = @(Get-UpdateOcrPaths -Directory $portable -ModelVersion $model)
        $baseName = "LOL-GameAssistant-$arch"
        $options = @{
            Directory = $portable; Runtime = $arch; Version = '1.2.3'; EntryExecutable = 'sc助手.exe'; ModelVersion = $model
        }
        foreach ($mode in 'portable-only', 'with-installer') {
            $output = Join-Path $testRoot "$arch-$mode"
            New-Item -ItemType Directory -Path $output | Out-Null
            if ($mode -eq 'with-installer') {
                $options.InstallerPayload = [pscustomobject]@{ Directory = $fdd; MinDesktopRuntime = '11.0.0' }
            }
            $manifest = New-UpdateReleaseManifest @options -OutputDirectory $output
            if ($manifest.Contains('portableUpdate')) { throw 'The portable channel must never advertise a separate update.' }
            $full = Read-VerifiedInventory $output $manifest "$baseName.zip"
            if (!$full.ContainsKey('coreclr.dll') -or ($paths | Where-Object { !$full.ContainsKey($_) })) {
                throw "Missing runtime or OCR resources in $arch portable ZIP."
            }
            Assert-CompleteInventory $portable $full
            $archives = @(Get-ChildItem -LiteralPath $output -File -Filter '*.zip')
            if ($mode -eq 'portable-only') {
                if ($archives.Count -ne 1 -or $manifest.Contains('ocr') -or $manifest.Contains('frameworkDependent')) {
                    throw 'Portable-only publishing must emit just one complete ZIP.'
                }
                Write-Host "PASS: $arch portable-only publishing creates a single ZIP with runtime and OCR models."
                continue
            }
            if ($archives.Count -ne 3 -or $manifest.ocr.version -cne $model -or
                $manifest.frameworkDependent.minDesktopRuntime -cne '11.0.0') { throw 'Incorrect installer package metadata.' }
            $models = Read-VerifiedInventory $output $manifest.ocr "$baseName-ocr-$model.zip"
            $app = Read-VerifiedInventory $output $manifest.frameworkDependent "$baseName-fdd.zip"
            if ($models.Count -ne 4 -or $app.ContainsKey('coreclr.dll') -or
                ($paths | Where-Object { $app.ContainsKey($_) -or $full[$_] -ine $models[$_] })) {
                throw 'Incorrect installer payload or mismatched OCR resources.'
            }
            Assert-CompleteInventory $fdd ($app + $models)
            Write-Host "PASS: $arch mixed publishing adds only installer FDD and OCR ZIPs and keeps the portable ZIP complete."
        }

        # A mismatched installer model must fail before even the public full ZIP is written.
        [IO.File]::WriteAllText((Join-Path $fdd $paths[0]), 'different installer model')
        Write-UpdateFileList -Directory $fdd
        $output = Join-Path $testRoot "$arch-mismatch"
        New-Item -ItemType Directory -Path $output | Out-Null
        $rejected = $false
        try { New-UpdateReleaseManifest @options -OutputDirectory $output | Out-Null }
        catch {
            if ($_.Exception.Message -notmatch 'OCR 模型不一致') { throw }
            $rejected = $true
        }
        if (!$rejected -or (Get-ChildItem -LiteralPath $output -Force)) { throw 'Mismatched models produced partial output.' }
        Write-Host "PASS: $arch mismatched portable and installer models prevent publication."
    }
} finally {
    $resolved = (Resolve-Path -LiteralPath $testRoot).Path
    if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath())) -or
        [IO.Path]::GetFileName($resolved) -notmatch '^update-archives-[0-9a-f]{32}$') { throw 'Unexpected archive fixture path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
