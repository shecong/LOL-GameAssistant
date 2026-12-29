function Get-UpdateEntryExecutable {
    param([Parameter(Mandatory)][string]$Repository)
    [xml]$project = Get-Content -LiteralPath (Join-Path $Repository 'LOL-GameAssistant\LOL-GameGUI.csproj') -Raw
    $assemblyName = [string]($project.Project.PropertyGroup.AssemblyName | Where-Object { $_ } | Select-Object -First 1)
    $entry = $assemblyName + '.exe'
    # 客户端和原生更新器都限定入口名称，不能只改发布脚本或 AssemblyName。
    if ($entry -cne 'sc助手.exe') {
        throw "主程序入口为 $entry，但当前自动更新协议要求 sc助手.exe。改名时必须同步客户端、原生更新器并重新构建。"
    }
    return $entry
}

function Get-UpdateOcrVersion {
    param([Parameter(Mandatory)][string]$Repository)
    [xml]$props = Get-Content -LiteralPath (Join-Path $Repository 'build/OcrDependencies.props') -Raw
    $modelVersion = [string]$props.Project.PropertyGroup.SimdPaddleOcrModelsVersion
    if ($modelVersion -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
        throw 'build/OcrDependencies.props 中的 SimdPaddleOcrModelsVersion 必须是三段数字版本号。'
    }
    return $modelVersion
}

function Get-UpdateOcrPaths {
    param(
        [Parameter(Mandatory)][string]$Directory,
        [Parameter(Mandatory)][string]$ModelVersion,
        [switch]$AllowLegacy
    )
    $root = Join-Path $Directory 'Resources/OCR'
    if (Test-Path -LiteralPath (Join-Path $Directory 'Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny.dll')) {
        throw "发布目录混入完整 Tiny 模型库，请重新发布到干净目录：$Directory"
    }
    $legacyNames = @('Sdcb.SimdPaddleOCR.Models.ChineseV6Small.dll', 'Sdcb.SimdPaddleOCR.Models.TextLineOrientation.dll')
    $legacyFiles = @($legacyNames | Where-Object { Test-Path -LiteralPath (Join-Path $Directory $_) -PathType Leaf })
    # 旧 VS 发布目录的模型内嵌在程序中。发现外置目录后，禁止将缺失或混版的模型作为旧版发布。
    if ($AllowLegacy -and -not (Test-Path -LiteralPath $root)) {
        $app = Join-Path $Directory 'sc助手.dll'
        if (Test-Path -LiteralPath $app -PathType Leaf) {
            if ($legacyFiles.Count -eq 2 -and
                -not [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($app)).Contains('OcrModelsVersion')) { return }
        } else {
            # 旧单文件的 bundle 清单位于文件末尾，仅检查模型 DLL 名，不执行程序。
            $reader = [IO.BinaryReader]::new([IO.File]::OpenRead((Join-Path $Directory 'sc助手.exe')))
            try {
                $reader.BaseStream.Position = [Math]::Max(0L, $reader.BaseStream.Length - 1MB)
                $table = [Text.Encoding]::Latin1.GetString($reader.ReadBytes(1MB))
                if ($table.Contains($legacyNames[0]) -and $table.Contains($legacyNames[1])) { return }
            } finally { $reader.Dispose() }
        }
        throw "发布目录缺少 Resources/OCR，且无法确认旧版模型完整：$Directory"
    }
    if ($legacyFiles.Count) { throw "外置模型与旧版模型 DLL 混放，请重新发布到干净目录：$Directory" }
    $expected = @('det.onnx','rec.onnx','cls.onnx','dict.txt') | ForEach-Object { "Resources/OCR/$ModelVersion/$_" }
    $files = @(Get-ChildItem -LiteralPath $root -File -Recurse -Force)
    if ($files.Count -ne $expected.Count) { throw "OCR 目录必须仅包含 $ModelVersion 的四个模型文件：$root" }
    foreach ($file in $files) {
        $relative = [IO.Path]::GetRelativePath($Directory, $file.FullName).Replace('\', '/')
        if ($relative -cnotin $expected -or $file.Length -eq 0 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "OCR 模型文件名、版本或内容无效：$relative"
        }
    }
    return $expected
}

function Assert-UpdateOutputAvailable {
    param(
        [string]$Directory, [string]$Runtime, [string]$Version, [string]$ModelVersion,
        [switch]$IncludeInstaller
    )
    $baseName = "LOL-GameAssistant-$Runtime"
    $assets = @("$baseName.zip", "update-$Runtime.json")
    if ($ModelVersion) {
        $assets += @("$baseName-portable.zip", "$baseName-ocr-$ModelVersion.zip")
        if ($IncludeInstaller) { $assets += "$baseName-fdd.zip" }
    }
    if ($IncludeInstaller) {
        $setup = "sc-assistant-setup-$Version-$Runtime.exe"
        $assets += @($setup, "$setup.sha256")
    }
    foreach ($asset in $assets) {
        if (Test-Path -LiteralPath (Join-Path $Directory $asset)) {
            throw "已有本版本的 $asset，请升级版本号或更换输出目录。"
        }
    }
}

function Assert-UpdateReleaseAvailable {
    param(
        [Parameter(Mandatory)][string]$Directory,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][ValidateSet('win-x64', 'win-x86')][string[]]$Runtime,
        [switch]$ServerOnly,
        [switch]$SkipInstaller
    )
    foreach ($path in @('服务器更新', '用户下载', "v$Version")) {
        if (Test-Path -LiteralPath (Join-Path $Directory $path)) {
            throw "目标目录包含其他发布格式的 $path，请选择新的输出目录。"
        }
    }
    foreach ($path in @('update.json', 'server/update.json')) {
        $index = Join-Path $Directory $path
        if ((Test-Path -LiteralPath $index) -and (Get-Content -LiteralPath $index -Raw | ConvertFrom-Json).version -ne $Version) {
            throw "目标目录中的 $path 属于其他版本，请选择新的输出目录。"
        }
    }
    foreach ($target in $Runtime) {
        if (Test-Path -LiteralPath (Join-Path $Directory "server/v$Version/$target")) {
            throw "此版本的 $target 已存在，请更换输出目录或更新版本号。"
        }
        if (-not $ServerOnly) {
            Assert-UpdateOutputAvailable -Directory $Directory -Runtime $target -Version $Version -IncludeInstaller:(-not $SkipInstaller)
        }
    }
}

function Write-UpdateFileList {
    param([Parameter(Mandatory)][string]$Directory)
    # 安装器、全量包和分包都用最终安装目录的完整文件清单。
    $lines = foreach ($file in Get-ChildItem -LiteralPath $Directory -Recurse -File -Force | Sort-Object FullName) {
        $relative = [IO.Path]::GetRelativePath($Directory, $file.FullName).Replace('\', '/')
        if ($relative -eq 'update-files.txt') { continue }
        if ($relative.Length -gt 220 -or $relative -match '[\t\r\n]') { throw "Invalid package path: $relative" }
        $digest = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $digest + [char]9 + $relative
    }
    [IO.File]::WriteAllLines((Join-Path $Directory 'update-files.txt'), [string[]]$lines, [Text.UTF8Encoding]::new($false))
}

function New-UpdateArchive {
    param(
        [Parameter(Mandatory)][string]$Directory,
        [Parameter(Mandatory)][string]$Path,
        [ValidateSet('Full','Application','Models')][string]$Kind = 'Full',
        [string[]]$ModelPaths
    )
    if ($Kind -ne 'Full' -and $ModelPaths.Count -ne 4) { throw '分包缺少完整 OCR 路径。' }
    $archive = [IO.Compression.ZipFile]::Open($Path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $modelCount = 0
        foreach ($file in Get-ChildItem -LiteralPath $Directory -Recurse -File -Force | Sort-Object FullName) {
            $relative = [IO.Path]::GetRelativePath($Directory, $file.FullName).Replace('\', '/')
            if ($Kind -ne 'Full') {
                $isModel = $relative -cin $ModelPaths
                if ($isModel) { $modelCount++ }
                if (($Kind -eq 'Models') -ne $isModel) { continue }
            }
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive, $file.FullName, $relative, [IO.Compression.CompressionLevel]::Optimal)
        }
        if ($Kind -ne 'Full' -and $modelCount -ne $ModelPaths.Count) { throw 'OCR 模型分包内容不完整。' }
    } finally { $archive.Dispose() }
    return [ordered]@{
        package = [IO.Path]::GetFileName($Path)
        size = (Get-Item -LiteralPath $Path).Length
        sha256 = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

function Get-UpdateReleaseFiles {
    param(
        [Parameter(Mandatory)][string]$AssetDirectory,
        [Parameter(Mandatory)][string]$IndexJson,
        [Parameter(Mandatory)][ValidateSet('win-x64', 'win-x86')][string[]]$Runtime,
        [switch]$SkipInstaller
    )
    $index = $IndexJson | ConvertFrom-Json
    $version = [string]$index.version
    if ($index.schemaVersion -ne 1 -or $version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
        throw '缺少有效的根更新索引。'
    }
    $copies = [Collections.Generic.List[object]]::new()
    # 新版直接写入 IIS 结构；同时支持从旧版平铺目录整理更新文件。
    $nested = Test-Path -LiteralPath (Join-Path $AssetDirectory "v$version") -PathType Container
    foreach ($target in ($Runtime | Select-Object -Unique)) {
        $folder = "v$version/$target"
        $assets = if ($nested) { Join-Path $AssetDirectory $folder } else { $AssetDirectory }
        $manifestPath = if ($nested) { Join-Path $assets 'update.json' } else { Join-Path $assets "update-$target.json" }
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        if ($manifest.schemaVersion -ne 1 -or $manifest.version -ne $version -or
            $manifest.runtime -cne $target -or $manifest.entryExecutable -cne 'sc助手.exe') {
            throw "更新清单与版本或架构不匹配：$manifestPath"
        }
        $baseName = "LOL-GameAssistant-$target"
        $packages = [ordered]@{ "$baseName.zip" = $manifest }
        $hasPortable = $null -ne $manifest.PSObject.Properties['portableUpdate']
        $hasFramework = $null -ne $manifest.PSObject.Properties['frameworkDependent']
        $hasOcr = $null -ne $manifest.PSObject.Properties['ocr']
        if ($hasOcr -ne ($hasPortable -or $hasFramework)) { throw "更新分包与 OCR 包必须配套：$manifestPath" }
        if ($hasOcr) {
            # 导出旧版本时使用该版本清单中的模型版本，不能依赖当前工作区的配置。
            $modelVersion = $manifest.ocr.version
            if ($modelVersion -isnot [string] -or $modelVersion -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
                throw "OCR 模型版本无效：$manifestPath"
            }
            $packages["$baseName-ocr-$modelVersion.zip"] = $manifest.ocr
        }
        if ($hasPortable) { $packages["$baseName-portable.zip"] = $manifest.portableUpdate }
        if ($hasFramework) {
            $minimum = $manifest.frameworkDependent.minDesktopRuntime
            if ($minimum -isnot [string] -or $minimum -notmatch '^11\.0\.[0-9]+$') {
                throw "桌面运行时版本无效：$manifestPath"
            }
            $packages["$baseName-fdd.zip"] = $manifest.frameworkDependent
        }
        foreach ($item in $packages.GetEnumerator()) {
            $metadata = $item.Value
            if ($metadata.package -isnot [string] -or $metadata.package -cne $item.Key -or
                $metadata.sha256 -isnot [string] -or $metadata.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or
                ($metadata.size -isnot [long] -and $metadata.size -isnot [int]) -or
                $metadata.size -le 0 -or $metadata.size -gt 4GB) {
                throw "更新包名称、长度或 SHA256 格式无效：$($item.Key)"
            }
            $zipPath = Join-Path $assets $item.Key
            if ((Get-Item -LiteralPath $zipPath).Length -ne $metadata.size -or
                (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash -ine $metadata.sha256) {
                throw "ZIP 大小或 SHA256 校验失败：$zipPath"
            }
            # 公开便携版必须使用带运行时和 OCR 的完整包。portableUpdate 仅供应用内更新。
            $copies.Add(@{ Source = $zipPath; Relative = "$folder/$($item.Key)"; Public = ($item.Key -ceq "$baseName.zip"); Sha256 = $metadata.sha256 })
        }
        $copies.Add(@{ Source = $manifestPath; Relative = "$folder/update.json"; Manifest = $manifest })
        if (-not $SkipInstaller) {
            $setupName = "sc-assistant-setup-$version-$target.exe"
            $setupPath = Join-Path $assets $setupName
            $hashPath = "$setupPath.sha256"
            $expectedHash = (Get-Content -LiteralPath $hashPath -Raw).Trim() -split '\s+', 2
            if ($expectedHash.Count -ne 2 -or $expectedHash[0] -notmatch '^[a-fA-F0-9]{64}$' -or
                $expectedHash[1] -cne $setupName -or
                (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash -ine $expectedHash[0]) {
                throw "安装包 SHA256 校验失败：$setupPath"
            }
            $copies.Add(@{ Source = $setupPath; Relative = "$folder/$setupName"; Public = $true; Sha256 = $expectedHash[0] })
            $copies.Add(@{ Source = $hashPath; Relative = "$folder/$setupName.sha256"; Public = $true; Sha256 = (Get-FileHash -LiteralPath $hashPath -Algorithm SHA256).Hash })
        }
    }
    return $copies
}

function ConvertTo-UpdateGithubManifest {
    param([Parameter(Mandatory)]$Manifest)
    # GitHub 只提供完整便携包，不能引用仅在 IIS 上发布的应用和模型分包。
    $Manifest | Select-Object schemaVersion, version, runtime, package, size, sha256, entryExecutable | ConvertTo-Json
}

function Complete-UpdateRelease {
    param(
        [Parameter(Mandatory)][string]$Directory,
        [Parameter(Mandatory)][string]$IndexJson,
        [Parameter(Mandatory)][ValidateSet('win-x64', 'win-x86')][string[]]$Runtime,
        [switch]$SkipInstaller,
        [switch]$ServerOnly
    )
    $server = Join-Path $Directory 'server'
    $encoding = [Text.UTF8Encoding]::new($false)
    # 在任何一个文件对外发布前，校验所有架构及其分包、安装程序。
    $files = Get-UpdateReleaseFiles -AssetDirectory $server -IndexJson $IndexJson -Runtime $Runtime -SkipInstaller:$SkipInstaller
    if (-not $ServerOnly) {
        $summary = @("GitHub Release 附件（保留以下文件的原名）")
        foreach ($file in $files) {
            if ($file.Manifest) {
                $output = Join-Path $Directory "update-$($file.Manifest.runtime).json"
                $json = ConvertTo-UpdateGithubManifest -Manifest $file.Manifest
                [IO.File]::WriteAllText($output, $json, $encoding)
                $summary += $output
                continue
            }
            if (-not $file.Public) { continue }
            $output = Join-Path $Directory ([IO.Path]::GetFileName($file.Source))
            [IO.File]::Copy($file.Source, $output, $false)
            if ((Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash -ine $file.Sha256) {
                throw "下载文件 SHA256 校验失败：$output"
            }
            $summary += $output
        }
        if ($Runtime -contains 'win-x64') {
            $summary += '如需兼容只读 update.json 的旧版 x64，可将 update-win-x64.json 另存为 update.json 上传 GitHub。'
        }
        $summary += @('', "服务器目录：$server", '将 server 下的 v版本号 目录复制到 IIS，确认各架构文件齐全后，最后替换网站根目录的 update.json。',
            '版本目录根部的 update.json 是服务器版本索引，不作为 GitHub 附件。')
        [IO.File]::WriteAllText((Join-Path $Directory 'update.json'), $IndexJson, $encoding)
        $summaryPath = Join-Path $Directory '发布结果.txt'
        [IO.File]::WriteAllLines($summaryPath, [string[]]$summary, $encoding)
        Write-Host "GitHub 附件及上传说明：$summaryPath"
    }
    [IO.File]::WriteAllText((Join-Path $server 'update.json'), $IndexJson, $encoding)
    Write-Host "服务器更新目录：$server"
    Write-Host '请先上传版本目录，确认线上所需架构齐全后，再替换网站根目录的 update.json。'
}

function Export-UpdateServerLayout {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$AssetDirectory,
        [string]$OutputDirectory,
        [ValidateSet('win-x64', 'win-x86')][string[]]$Runtime = @('win-x64', 'win-x86'),
        [switch]$SkipInstaller
    )
    $assets = [IO.Path]::GetFullPath($AssetDirectory)
    # 已生成的 server 含精简包和 OCR 分包，不能用 GitHub 完整包清单覆盖。
    if ((Test-Path -LiteralPath (Join-Path $assets 'server/update.json') -PathType Leaf) -and
        ((Test-Path -LiteralPath (Join-Path $assets '发布结果.txt') -PathType Leaf) -or
         -not (Test-Path -LiteralPath (Join-Path $assets 'update.json') -PathType Leaf))) {
        $assets = Join-Path $assets 'server'
    } elseif (-not (Test-Path -LiteralPath (Join-Path $assets 'update.json') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $assets '服务器更新/update.json') -PathType Leaf)) {
        $assets = Join-Path $assets '服务器更新'
    }
    $indexPath = Join-Path $assets 'update.json'
    $indexJson = Get-Content -LiteralPath $indexPath -Raw
    $copies = Get-UpdateReleaseFiles -AssetDirectory $assets -IndexJson $indexJson -Runtime $Runtime -SkipInstaller:$SkipInstaller
    if (-not $OutputDirectory) {
        if ((Split-Path $assets.TrimEnd('\','/') -Leaf) -in @('server','服务器更新')) { return $assets }
        # 旧版平铺输入继续使用原先的 server 子目录。
        $OutputDirectory = Join-Path $assets 'server'
    }
    $destination = [IO.Path]::GetFullPath($OutputDirectory)
    if ($assets.TrimEnd('\','/').Equals($destination.TrimEnd('\','/'), [StringComparison]::OrdinalIgnoreCase)) {
        throw '服务器输出目录不能与输入目录相同。'
    }
    foreach ($copy in $copies) {
        $output = Join-Path $destination $copy.Relative
        New-Item -ItemType Directory -Path (Split-Path $output -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $copy.Source -Destination $output -Force
    }
    # 根索引最后写入，服务器路径严格对应客户端的 v{version}/{runtime}/update.json。
    Copy-Item -LiteralPath $indexPath -Destination (Join-Path $destination 'update.json') -Force
    return $destination
}

function Assert-UpdateUpdaterEntry {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$EntryExecutable)
    # 原生更新器内嵌允许的 UTF-16 入口名称。按字节检查，避免字符串对齐影响；
    # 这是旧二进制兼容性检查，包完整性仍由 SHA256 和客户端校验负责。
    $binary = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($Path))
    $expected = [Text.Encoding]::Latin1.GetString([Text.Encoding]::Unicode.GetBytes($EntryExecutable + [char]0))
    if (-not $binary.Contains($expected, [StringComparison]::Ordinal)) {
        throw "更新器未包含当前入口 $EntryExecutable，可能仍为改名前的旧版：$Path。请使用 -RebuildUpdater 重新编译对应架构，或通过 -UpdaterPath 指定已同步名称的更新器。"
    }
}

function New-UpdateIndexJson {
    param(
        [Parameter(Mandatory)][string]$Version,
        [string]$ReleaseNotesFile,
        [string]$NotesDirectory = (Join-Path $PSScriptRoot '../../build/release-notes')
    )
    $index = [ordered]@{ schemaVersion = 1; version = $Version }
    $files = @{}
    if (Test-Path -LiteralPath $NotesDirectory -PathType Container) {
        foreach ($file in Get-ChildItem -LiteralPath $NotesDirectory -File -Filter '*.txt') {
            $v = $file.BaseName -as [version]
            if ($v -and $v.Build -ge 0 -and $v.Revision -eq -1 -and
                $v.ToString() -eq $file.BaseName -and $v -le [version]$Version) {
                $files[$file.BaseName] = $file.FullName
            }
        }
    }
    if ($ReleaseNotesFile) {
        $files[$Version] = (Resolve-Path -LiteralPath $ReleaseNotesFile -ErrorAction Stop).Path
    }

    # 旧客户端读取当前版字符串，新客户端读取完整列表。
    if ($files.ContainsKey($Version)) {
        $index.releaseNotes = [IO.File]::ReadAllText($files[$Version], [Text.Encoding]::UTF8).Trim()
    }
    $index.releaseHistory = @()
    $json = $index | ConvertTo-Json -Depth 4
    foreach ($key in $files.Keys | Sort-Object { [version]$_ } -Descending) {
        $notes = if ($key -eq $Version) { $index.releaseNotes }
                 else { [IO.File]::ReadAllText($files[$key], [Text.Encoding]::UTF8).Trim() }
        if (!$notes) { continue }
        $index.releaseHistory += [ordered]@{ version = $key; notes = $notes }
        $candidate = $index | ConvertTo-Json -Depth 4
        if ([Text.Encoding]::UTF8.GetByteCount($candidate) -gt 65536) {
            if ($key -eq $Version) { throw '更新索引超过客户端的 64 KB 限制，请缩短当前版本说明。' }
            Write-Warning "更新索引达到 64 KB 限制，未收录 v$key 及更早的说明。"
            break
        }
        $json = $candidate
    }
    return $json
}

function Get-UpdateExecutableRuntime {
    param([Parameter(Mandatory)][string]$Path)
    $binary = [IO.File]::OpenRead($Path)
    $reader = [IO.BinaryReader]::new($binary)
    try {
        if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Not a Windows executable: $Path" }
        $binary.Position = 0x3c
        $peOffset = $reader.ReadInt32()
        if ($peOffset -lt 0x40 -or $peOffset -gt $binary.Length - 6) { throw "Invalid PE header: $Path" }
        $binary.Position = $peOffset
        if ($reader.ReadUInt32() -ne 0x4550) { throw "Invalid PE signature: $Path" }
        switch ($reader.ReadUInt16()) {
            0x8664 { 'win-x64' }
            0x014c { 'win-x86' }
            default { throw "Unsupported executable architecture: $Path" }
        }
    } finally { $reader.Dispose(); $binary.Dispose() }
}

function Assert-UpdatePayloadDependencies {
    param([Parameter(Mandatory)][string]$Repository, [Parameter(Mandatory)][string]$PublishDirectory)
    # 更新器会删除旧清单中缺失的文件；不能把漏拷贝的换肤依赖当作有意移除。
    $required = @(
        'Tools/SkinCore/league-skin-core-host.exe',
        'Tools/SkinCore/league-skin-core.dll',
        'Tools/SkinCore/SHA256SUMS.json',
        'Tools/GameOverlay/sc-game-overlay-host.exe',
        'Tools/GameOverlay/sc-game-overlay.dll',
        'update-source.json'
    )
    if (Test-Path -LiteralPath (Join-Path $Repository 'LOL-GameAssistant/Tools/SkinCoreHybrid/league-skin-hybrid-host.exe') -PathType Leaf) {
        $required += @(
            'Tools/SkinCoreHybrid/league-skin-hybrid-host.exe',
            'Tools/SkinCoreHybrid/league-skin-core.dll',
            'Tools/SkinCoreHybrid/SHA256SUMS.json',
            'Tools/SkinCoreHybrid/Driver/SkinCoreRelay.sys',
            'Tools/SkinCoreHybrid/Driver/manage.ps1'
        )
    }
    foreach ($relative in $required) {
        $dependency = Join-Path $PublishDirectory $relative
        if (-not (Test-Path -LiteralPath $dependency -PathType Leaf) -or (Get-Item -LiteralPath $dependency).Length -eq 0) {
            throw "更新包缺少或包含空的运行依赖：$relative。请重新发布完整目录，不能只打包主程序；否则更新可能移除旧依赖。"
        }
    }
}

function Resolve-UpdateUpdater {
    param(
        [Parameter(Mandatory)][string]$Repository,
        [Parameter(Mandatory)][ValidateSet('win-x64', 'win-x86')][string]$Runtime,
        [string]$PublishDirectory,
        [string]$UpdaterPath
    )
    $candidates = @()
    if ($UpdaterPath) { $candidates += [IO.Path]::GetFullPath($UpdaterPath) }
    else {
        $candidates += Join-Path $Repository "LOL-GameAssistant\Tools\Updater\$Runtime\Updater.exe"
        if ($PublishDirectory) { $candidates += Join-Path $PublishDirectory 'Updater.exe' }
    }
    foreach ($candidate in $candidates) {
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
        $actualRuntime = Get-UpdateExecutableRuntime -Path $candidate
        if ($actualRuntime -ne $Runtime) { throw "更新器实际架构为 $actualRuntime，与目标 $Runtime 不匹配：$candidate" }
        Assert-UpdateUpdaterEntry -Path $candidate -EntryExecutable (Get-UpdateEntryExecutable -Repository $Repository)
        return [IO.Path]::GetFullPath($candidate)
    }
    throw "未找到现成的 $Runtime Updater.exe。请放入 LOL-GameAssistant\Tools\Updater\$Runtime\，或使用 -UpdaterPath 指定文件。仅首次构建或更新器代码变更时才需使用 -RebuildUpdater。"
}
