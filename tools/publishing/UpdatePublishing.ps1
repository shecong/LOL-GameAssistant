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

function Assert-UpdateReleaseVersion {
    param([Parameter(Mandatory)][string]$Repository, [Parameter(Mandatory)][version]$Version)
    # 发行说明可能先于正式发布写入，允许当前版本同时构建 x86、x64 和安装包。
    $notes = Join-Path $Repository 'build/release-notes'
    if (Test-Path -LiteralPath $notes -PathType Container) {
        foreach ($file in Get-ChildItem -LiteralPath $notes -File -Filter '*.txt') {
            if ($file.BaseName -match '^\d+\.\d+\.\d+$' -and [version]$file.BaseName -gt $Version) {
                throw "构建版本 $Version 低于已有更新说明 $($file.BaseName)，请检查 build/Version.props。"
            }
        }
    }
    # 只读本地正式版标签，不拉取远端。历史二段版本和预发布标签不参与比较。
    if ((Test-Path -LiteralPath (Join-Path $Repository '.git')) -and (Get-Command git -ErrorAction SilentlyContinue)) {
        $tags = @(git -C $Repository tag --list)
        if ($LASTEXITCODE -ne 0) { throw '无法读取本地发行标签，未生成更新包。' }
        foreach ($tag in $tags) {
            if ($tag -match '^v?(\d+\.\d+\.\d+)$' -and [version]$Matches[1] -ge $Version) {
                throw "版本 $Version 必须高于已存在的发行标签 $tag。请先提升 build/Version.props 中的版本号。"
            }
        }
    }
}

function Test-UpdateOcrVersion {
    param([string]$Value)
    $version = $Value -as [version]
    return $null -ne $version -and $version.Build -ge 0 -and $version.Revision -eq -1 -and $version.ToString() -ceq $Value
}

function Get-UpdateOcrVersion {
    param([Parameter(Mandatory)][string]$Repository)
    [xml]$props = Get-Content -LiteralPath (Join-Path $Repository 'build/OcrDependencies.props') -Raw
    $modelVersion = [string]$props.Project.PropertyGroup.SimdPaddleOcrModelsVersion
    if (-not (Test-UpdateOcrVersion $modelVersion)) {
        throw 'build/OcrDependencies.props 中的 SimdPaddleOcrModelsVersion 必须是三段数字版本号。'
    }
    return $modelVersion
}

function Get-UpdateOcrPaths {
    param(
        [Parameter(Mandatory)][string]$Directory,
        [Parameter(Mandatory)][string]$ModelVersion
    )
    if (-not (Test-UpdateOcrVersion $ModelVersion)) { throw "OCR 模型版本必须是规范三段版本号：$ModelVersion" }
    # 完整包和安装器必须包含同一套外置模型，程序分包在校验完成后才剔除它们。
    $root = $Directory
    foreach ($name in 'Resources', 'OCR') {
        $folder = @(Get-ChildItem -LiteralPath $root -Filter $name -Directory -Force -ErrorAction Stop)
        if ($folder.Count -ne 1 -or $folder[0].Name -cne $name -or ($folder[0].Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "发布目录缺少有效的 Resources/OCR 目录：$Directory"
        }
        $root = $folder[0].FullName
    }
    if (Test-Path -LiteralPath (Join-Path $Directory 'Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny.dll')) {
        throw "发布目录混入完整 Tiny 模型库，请重新发布到干净目录：$Directory"
    }
    $legacyNames = @('Sdcb.SimdPaddleOCR.Models.ChineseV6Small.dll', 'Sdcb.SimdPaddleOCR.Models.TextLineOrientation.dll')
    $legacyFiles = @($legacyNames | Where-Object { Test-Path -LiteralPath (Join-Path $Directory $_) -PathType Leaf })
    if ($legacyFiles.Count) { throw "外置模型与旧版模型 DLL 混放，请重新发布到干净目录：$Directory" }
    $versions = @(Get-ChildItem -LiteralPath $root -Force -ErrorAction Stop)
    if ($versions.Count -ne 1 -or -not $versions[0].PSIsContainer -or $versions[0].Name -cne $ModelVersion -or
        ($versions[0].Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Resources/OCR 下必须仅有 $ModelVersion 一个版本目录：$root"
    }
    $expected = @('det.onnx','rec.onnx','cls.onnx','dict.txt') | ForEach-Object { "Resources/OCR/$ModelVersion/$_" }
    $files = @(Get-ChildItem -LiteralPath $versions[0].FullName -Force -ErrorAction Stop)
    if ($files.Count -ne $expected.Count) { throw "OCR 目录必须仅包含 $ModelVersion 的四个模型文件：$root" }
    foreach ($file in $files) {
        $relative = [IO.Path]::GetRelativePath($Directory, $file.FullName).Replace('\', '/')
        if ($file.PSIsContainer -or $relative -cnotin $expected -or $file.Length -eq 0 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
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
    if ($IncludeInstaller) {
        $setup = "sc-assistant-setup-$Version-$Runtime.exe"
        $assets += @($setup, "$setup.sha256")
        if ($ModelVersion) { $assets += @("$baseName-fdd.zip", "$baseName-ocr-$ModelVersion.zip") }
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

function New-UpdateReleaseManifest {
    param(
        [Parameter(Mandatory)][string]$Directory,
        [Parameter(Mandatory)][string]$OutputDirectory,
        [Parameter(Mandatory)][ValidateSet('win-x64','win-x86')][string]$Runtime,
        [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][string]$EntryExecutable,
        [Parameter(Mandatory)][string]$ModelVersion,
        [object]$InstallerPayload
    )
    $modelPaths = @(Get-UpdateOcrPaths -Directory $Directory -ModelVersion $ModelVersion)
    if ($InstallerPayload) {
        Get-UpdateOcrPaths -Directory $InstallerPayload.Directory -ModelVersion $ModelVersion | Out-Null
        foreach ($relative in $modelPaths) {
            $portableHash = Get-FileHash -LiteralPath (Join-Path $Directory $relative) -Algorithm SHA256
            $installerHash = Get-FileHash -LiteralPath (Join-Path $InstallerPayload.Directory $relative) -Algorithm SHA256
            if ($portableHash.Hash -ne $installerHash.Hash) { throw "便携版和安装版 OCR 模型不一致：$relative" }
        }
    }

    # 手动解压和便携版自动更新使用同一个完整 ZIP，包含运行时及全部模型。
    $baseName = "LOL-GameAssistant-$Runtime"
    $full = New-UpdateArchive -Directory $Directory -Path (Join-Path $OutputDirectory "$baseName.zip")
    $manifest = [ordered]@{
        schemaVersion = 1
        version = $Version
        runtime = $Runtime
        package = $full.package
        size = $full.size
        sha256 = $full.sha256
        entryExecutable = $EntryExecutable
    }
    if ($InstallerPayload) {
        # 只有安装版需要拆分程序和 OCR。两份 ZIP 均从安装器的最终文件目录生成。
        $manifest.frameworkDependent = New-UpdateArchive -Directory $InstallerPayload.Directory -Kind Application `
            -ModelPaths $modelPaths -Path (Join-Path $OutputDirectory "$baseName-fdd.zip")
        $manifest.frameworkDependent.minDesktopRuntime = $InstallerPayload.MinDesktopRuntime
        $manifest.ocr = New-UpdateArchive -Directory $InstallerPayload.Directory -Kind Models `
            -ModelPaths $modelPaths -Path (Join-Path $OutputDirectory "$baseName-ocr-$ModelVersion.zip")
        $manifest.ocr.version = $ModelVersion
    }
    return $manifest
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
        if ($null -ne $manifest.PSObject.Properties['portableUpdate']) {
            throw "清单仍包含已停用的便携版分包，请将此版本重新打包到新目录：$manifestPath"
        }
        $hasFramework = $null -ne $manifest.PSObject.Properties['frameworkDependent']
        $hasOcr = $null -ne $manifest.PSObject.Properties['ocr']
        if ($hasOcr -ne $hasFramework) { throw "安装版更新包与 OCR 包必须配套：$manifestPath" }
        if ($hasOcr) {
            # 导出旧版本时使用该版本清单中的模型版本，不能依赖当前工作区的配置。
            $modelVersion = $manifest.ocr.version
            if ($modelVersion -isnot [string] -or $modelVersion -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
                throw "OCR 模型版本无效：$manifestPath"
            }
            $packages["$baseName-ocr-$modelVersion.zip"] = $manifest.ocr
        }
        if ($hasFramework) {
            $minimum = $manifest.frameworkDependent.minDesktopRuntime
            if ($minimum -isnot [string] -or $minimum -notmatch '^11\.0\.(0|[1-9][0-9]*)$' -or !($minimum -as [version])) {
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
            # 仅完整便携 ZIP 作为公开下载，安装版更新用的程序和模型分包留在服务器。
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
    # 已生成的 server 可能含安装版程序和 OCR 分包，不能用 GitHub 完整包清单覆盖。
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
    # 独立导出不经过构建时的版本检查。复制任意一个架构前先检查要覆盖的索引与分包清单。
    $version = [version]($indexJson | ConvertFrom-Json).version
    $destinationIndex = Join-Path $destination 'update.json'
    if (Test-Path -LiteralPath $destinationIndex) {
        $existing = Get-Content -LiteralPath $destinationIndex -Raw | ConvertFrom-Json
        if ($existing.schemaVersion -ne 1 -or $existing.version -isnot [string] -or
            $existing.version -notmatch '^\d+\.\d+\.\d+$' -or ([version]$existing.version) -gt $version) {
            throw "目标服务器索引无效或版本高于 $version，请检查 $destinationIndex 或导出到新目录。"
        }
        if (([version]$existing.version) -lt $version) {
            foreach ($arch in 'win-x64','win-x86') {
                if ($arch -notin $Runtime -and (Test-Path -LiteralPath (Join-Path $destination "v$($existing.version)/$arch/update.json"))) {
                    throw "现有服务器还提供 $arch 更新，请将全部在用架构一起导出或选择新目录。"
                }
            }
        }
    }
    foreach ($copy in $copies) {
        if (!$copy.Manifest) { continue }
        $target = Join-Path $destination $copy.Relative
        if (!(Test-Path -LiteralPath $target -PathType Leaf)) { continue }
        $existing = Get-Content -LiteralPath $target -Raw | ConvertFrom-Json
        foreach ($channel in 'portableUpdate','frameworkDependent','ocr') {
            if ($existing.$channel -and !$copy.Manifest.$channel) {
                throw "待导出的清单缺少已有的 $channel 更新包，请改用完整的服务器目录或导出到新目录。"
            }
        }
    }
    foreach ($copy in $copies) {
        $output = Join-Path $destination $copy.Relative
        New-Item -ItemType Directory -Path (Split-Path $output -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $copy.Source -Destination $output -Force
    }
    # 根索引最后写入，服务器路径严格对应客户端的 v{version}/{runtime}/update.json。
    $temporaryIndex = "$destinationIndex.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::Copy($indexPath, $temporaryIndex)
        [IO.File]::Move($temporaryIndex, $destinationIndex, $true)
    } finally { [IO.File]::Delete($temporaryIndex) }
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
    foreach ($name in @('rollback.sha256', 'install.lock')) {
        $required = [Text.Encoding]::Latin1.GetString([Text.Encoding]::Unicode.GetBytes($name + [char]0))
        if (-not $binary.Contains($required, [StringComparison]::Ordinal)) {
            throw "更新器缺少当前回滚协议所需的 $name。请先用 -RebuildUpdater 重建对应架构，避免打包旧更新器。"
        }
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

function Assert-UpdatePortableRuntime {
    param([Parameter(Mandatory)][string]$Directory, [Parameter(Mandatory)][string]$EntryExecutable)
    # 自动构建的自包含单文件在 EXE 中携带配置和运行时。VS 文件夹发布会生成外置配置。
    $configPath = Join-Path $Directory ([IO.Path]::ChangeExtension($EntryExecutable, 'runtimeconfig.json'))
    if (-not (Test-Path -LiteralPath $configPath -PathType Leaf)) { return }
    $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json -AsHashtable
    $options = $config.runtimeOptions
    if ($options -isnot [Collections.IDictionary]) { throw "运行时配置无效：$configPath" }
    if ($options.Contains('framework') -or $options.Contains('frameworks')) {
        throw "便携版不能使用依赖共享框架的发布目录，请使用自包含发布或 -Mode Build：$configPath"
    }
    foreach ($file in 'coreclr.dll','hostpolicy.dll','hostfxr.dll','System.Private.CoreLib.dll','System.Windows.Forms.dll') {
        $path = Join-Path $Directory $file
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
            throw "便携版缺少自包含运行时文件，请重新发布：$path"
        }
    }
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
