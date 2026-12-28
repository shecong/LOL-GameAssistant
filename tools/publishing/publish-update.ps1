[CmdletBinding()]
param(
    [string]$Version,
    [string]$Tag,
    [string]$OutputDirectory,
    [string]$PublishDirectory,
    [ValidateSet('win-x64', 'win-x86')][string]$Runtime = 'win-x64',
    [string]$ServerBaseUrl,
    [string]$ReleaseNotesFile,
    [switch]$AllowHttpServer,
    [switch]$RebuildUpdater,
    [string]$UpdaterPath,
    [switch]$BuildInstaller,
    [string]$InstallerCompilerPath,
    [switch]$FlatOutput,
    [switch]$StageRuntime,
    [switch]$SkipUpdaterBuild
)
$ErrorActionPreference = 'Stop'
if ($ServerBaseUrl) {
    $updateServerUri = [Uri]$ServerBaseUrl
    if (-not $updateServerUri.IsAbsoluteUri -or ($updateServerUri.Scheme -ne 'https' -and -not ($AllowHttpServer -and $updateServerUri.Scheme -eq 'http')) -or $updateServerUri.UserInfo -or $updateServerUri.Query -or $updateServerUri.Fragment) {
        throw 'ServerBaseUrl must be an absolute HTTPS URL (or HTTP with -AllowHttpServer), without credentials, query or fragment.'
    }
}
$updateRepository = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $PSScriptRoot 'UpdatePublishing.ps1')
$Runtime = $Runtime.ToLowerInvariant()
$updateEntryName = Get-UpdateEntryExecutable -Repository $updateRepository
if ($RebuildUpdater -and ($SkipUpdaterBuild -or $UpdaterPath)) { throw '-RebuildUpdater cannot be combined with -SkipUpdaterBuild or -UpdaterPath.' }
$updateVersionConfigPath = Join-Path $updateRepository 'build\Version.props'
[xml]$updateVersionConfig = Get-Content -LiteralPath $updateVersionConfigPath -Raw
$updateConfiguredVersion = [string]$updateVersionConfig.Project.PropertyGroup.SoftwareVersion
if ($updateConfiguredVersion -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
    throw 'Set SoftwareVersion in build/Version.props to a numeric three-part version.'
}
if ($Version -and $Version -ne $updateConfiguredVersion) {
    throw "Requested Version differs from build/Version.props ($updateConfiguredVersion). Edit the configuration and republish first."
}
$Version = $updateConfiguredVersion
$updateIndex = New-UpdateIndexJson -Version $Version -ReleaseNotesFile $ReleaseNotesFile
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Version must be a numeric three-part version, for example 6.1.0.' }
$updateVersion = [Version]::Parse($Version)
if (-not $Tag) { $Tag = "v$Version" }
$updateTagVersion = [Version]::Parse($Tag.TrimStart('v', 'V'))
if ($updateTagVersion.Major -ne $updateVersion.Major -or $updateTagVersion.Minor -ne $updateVersion.Minor -or [Math]::Max(0, $updateTagVersion.Build) -ne $updateVersion.Build -or [Math]::Max(0, $updateTagVersion.Revision) -ne 0) {
    throw 'Tag and package Version must match.'
}
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $updateRepository ".artifacts\updates\$Version\$Runtime" }
$updateOutput = [IO.Path]::GetFullPath($OutputDirectory)
if ($FlatOutput -and $StageRuntime) { throw '-FlatOutput 和 -StageRuntime 不能同时使用。' }
$updateVersionFolder = if ($FlatOutput) { $updateOutput } else { Join-Path $updateOutput "v$Version/$Runtime" }
if (-not $FlatOutput -and (Test-Path -LiteralPath $updateVersionFolder)) {
    throw "此版本的 $Runtime 已存在，请更换输出目录或更新版本号。"
}
if (-not $FlatOutput -and -not $StageRuntime -and (Test-Path -LiteralPath $updateOutput) -and
    (Get-ChildItem -LiteralPath $updateOutput -Force | Select-Object -First 1)) {
    throw "输出目录已有文件，请更换目录以免覆盖现有发布：$updateOutput"
}
$updateModelVersion = Get-UpdateOcrVersion -Repository $updateRepository
if ($PublishDirectory) {
    $existingModels = @(Get-UpdateOcrPaths -Directory ([IO.Path]::GetFullPath($PublishDirectory)) -ModelVersion $updateModelVersion -AllowLegacy)
    if ($existingModels.Count -eq 0) { $updateModelVersion = $null }
}
if ($FlatOutput) {
    Assert-UpdateOutputAvailable -Directory $updateOutput -Runtime $Runtime -Version $Version `
        -ModelVersion $updateModelVersion -IncludeInstaller:$BuildInstaller
}
if ($RebuildUpdater) {
    & (Join-Path $updateRepository 'native\Updater\build.ps1') -Runtime $Runtime
}
$updateUpdater = Resolve-UpdateUpdater -Repository $updateRepository -Runtime $Runtime -PublishDirectory $PublishDirectory -UpdaterPath $UpdaterPath
Write-Host "复用原生更新器：$updateUpdater"
$updateWork = Join-Path $updateRepository (".artifacts\updates\pack-work\$Version\$Runtime\" + [Guid]::NewGuid().ToString('N'))
if (-not $PublishDirectory) {
    $PublishDirectory = Join-Path $updateWork 'publish'
    & dotnet publish (Join-Path $updateRepository 'LOL-GameAssistant\LOL-GameGUI.csproj') -c Release -r $Runtime --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=false `
        -o $PublishDirectory
    if ($LASTEXITCODE -ne 0) { throw 'Application publish failed.' }
}
$updateSource = [IO.Path]::GetFullPath($PublishDirectory)
$updateEntry = Join-Path $updateSource $updateEntryName
if (-not (Test-Path -LiteralPath $updateEntry)) { throw "Publish folder is missing $updateEntryName. 请重新发布改名后的主程序，不要手动重命名旧版 EXE。" }
if ((Get-UpdateExecutableRuntime -Path $updateEntry) -ne $Runtime) { throw "Executable architecture does not match $Runtime : $updateEntry" }
$updateFileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($updateEntry)
if ($updateFileVersion.FileMajorPart -ne $updateVersion.Major -or $updateFileVersion.FileMinorPart -ne $updateVersion.Minor -or $updateFileVersion.FileBuildPart -ne $updateVersion.Build -or $updateFileVersion.FilePrivatePart -ne 0) {
    throw 'Published executable version does not match build/Version.props. Publish the application again after changing the configuration.'
}
Assert-UpdatePayloadDependencies -Repository $updateRepository -PublishDirectory $updateSource
$updateStage = Join-Path $updateWork 'package'
New-Item -ItemType Directory -Path $updateStage | Out-Null
foreach ($updateItem in Get-ChildItem -LiteralPath $updateSource -Recurse -Force) {
    if ($updateItem.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Publish folders cannot contain reparse points.' }
}
foreach ($updateFile in Get-ChildItem -LiteralPath $updateSource -Recurse -File) {
    if ($updateFile.Extension -eq '.pdb' -or $updateFile.Name -eq 'update-files.txt') { continue }
    $updateRelative = [IO.Path]::GetRelativePath($updateSource, $updateFile.FullName)
    $updateNormalizedRelative = $updateRelative.Replace('\', '/')
    # Pengu 插件与大型换肤资源独立下载，复用旧发布目录时也要从更新包和文件清单中排除。
    if ($updateNormalizedRelative -in @('Data/Skins/skins.plskin', 'Tools/Cslol/hashes.game.txt') -or
        $updateNormalizedRelative.StartsWith('Tools/PenguPlugin/', [StringComparison]::OrdinalIgnoreCase) -or
        $updateNormalizedRelative.StartsWith('Data/Skins/skinlib/', [StringComparison]::OrdinalIgnoreCase) -or
        $updateFile.Extension -eq '.bak') { continue }
    $updateFirst = ($updateRelative -split '[\\/]')[0]
    if ($updateFirst -in @('.update', 'logs', 'cache', 'userdata') -or $updateFile.Name -eq 'settings.json') {
        throw "User data must not be included in publish folder: $updateRelative"
    }
    $updateDestination = Join-Path $updateStage $updateRelative
    New-Item -ItemType Directory -Path (Split-Path $updateDestination -Parent) -Force | Out-Null
    Copy-Item -LiteralPath $updateFile.FullName -Destination $updateDestination
}
Copy-Item -LiteralPath $updateUpdater -Destination (Join-Path $updateStage 'Updater.exe') -Force
if ($ServerBaseUrl) {
    $updateSourceConfigPath = Join-Path $updateStage 'update-source.json'
    $updateSourcesConfig = Get-Content -LiteralPath $updateSourceConfigPath -Raw | ConvertFrom-Json
    $updateSourcesConfig | Add-Member -NotePropertyName serverBaseUrl -NotePropertyValue ($ServerBaseUrl.TrimEnd('/') + '/') -Force
    $updateSourcesConfig | Add-Member -NotePropertyName allowHttp -NotePropertyValue ([bool]$AllowHttpServer) -Force
    $updateSources = $updateSourcesConfig | ConvertTo-Json -Depth 8
    [IO.File]::WriteAllText((Join-Path $updateStage 'update-source.json'), $updateSources, [Text.UTF8Encoding]::new($false))
}
Assert-UpdatePayloadDependencies -Repository $updateRepository -PublishDirectory $updateStage
Write-UpdateFileList -Directory $updateStage
New-Item -ItemType Directory -Path $updateVersionFolder -Force | Out-Null
if ($updateModelVersion) {
    $updateModelPaths = @(Get-UpdateOcrPaths -Directory $updateStage -ModelVersion $updateModelVersion)
}
$installerPayload = $null
if ($BuildInstaller) {
    & (Join-Path $PSScriptRoot 'build-installer.ps1') -Runtime $Runtime -CompilerPath $InstallerCompilerPath `
        -OutputDirectory $updateVersionFolder -UpdaterPath $updateUpdater -UpdateSourcePath (Join-Path $updateStage 'update-source.json') `
        -PayloadInfo ([ref]$installerPayload)
    if ($updateModelVersion) {
        # 便携版和安装版共用一个模型包，两份完整清单中的模型必须完全相同。
        foreach ($relative in $updateModelPaths) {
            $portableHash = Get-FileHash -LiteralPath (Join-Path $updateStage $relative) -Algorithm SHA256
            $installerHash = Get-FileHash -LiteralPath (Join-Path $installerPayload.Directory $relative) -Algorithm SHA256
            if ($portableHash.Hash -ne $installerHash.Hash) { throw "便携版和安装版 OCR 模型不一致：$relative" }
        }
    }
}

# 顶层仍指向带模型的完整自包含 ZIP，兼容旧客户端及手动解压。新版先下载应用包，再复用或补齐模型。
$updateBaseName = "LOL-GameAssistant-$Runtime"
$updateFull = New-UpdateArchive -Directory $updateStage -Path (Join-Path $updateVersionFolder "$updateBaseName.zip")
$updateManifest = [ordered]@{
    schemaVersion = 1
    version = $Version
    runtime = $Runtime
    package = $updateFull.package
    size = $updateFull.size
    sha256 = $updateFull.sha256
    entryExecutable = $updateEntryName
}
if ($updateModelVersion) {
    $updateManifest.portableUpdate = New-UpdateArchive -Directory $updateStage -Kind Application `
        -ModelPaths $updateModelPaths -Path (Join-Path $updateVersionFolder "$updateBaseName-portable.zip")
    $updateManifest.ocr = New-UpdateArchive -Directory $updateStage -Kind Models `
        -ModelPaths $updateModelPaths -Path (Join-Path $updateVersionFolder "$updateBaseName-ocr-$updateModelVersion.zip")
    $updateManifest.ocr.version = $updateModelVersion
    if ($installerPayload) {
        $updateManifest.frameworkDependent = New-UpdateArchive -Directory $installerPayload.Directory -Kind Application `
            -ModelPaths $updateModelPaths -Path (Join-Path $updateVersionFolder "$updateBaseName-fdd.zip")
        $updateManifest.frameworkDependent.minDesktopRuntime = $installerPayload.MinDesktopRuntime
    }
} else {
    Write-Warning '当前 VS 发布目录采用旧版内嵌 OCR，只生成兼容版完整更新 ZIP。'
}
$updateJson = $updateManifest | ConvertTo-Json -Depth 4
$updateVersionManifest = if ($FlatOutput) { Join-Path $updateOutput "update-$Runtime.json" } else { Join-Path $updateVersionFolder 'update.json' }
[IO.File]::WriteAllText($updateVersionManifest, $updateJson, [Text.UTF8Encoding]::new($false))
if ($FlatOutput) {
    # 保留旧命令行的平铺输出，供历史自动化脚本整理 IIS 文件。
    $updateZipNames = @($updateManifest.package, $updateManifest.portableUpdate.package, $updateManifest.ocr.package,
        $updateManifest.frameworkDependent.package) | Where-Object { $_ }
    $updateResultPaths = @($updateZipNames | ForEach-Object { Join-Path $updateVersionFolder $_ })
    Get-Item -LiteralPath ($updateResultPaths + $updateVersionManifest) | Select-Object FullName, Length
} elseif (-not $StageRuntime) {
    # 单架构命令保留原来的 IIS 目录和 GitHub 清单，菜单会在所有架构完成后统一导出。
    $githubJson = ConvertTo-UpdateGithubManifest -Manifest ([pscustomobject]$updateManifest)
    $encoding = [Text.UTF8Encoding]::new($false)
    [IO.File]::WriteAllText((Join-Path $updateOutput "update-$Runtime.json"), $githubJson, $encoding)
    if ($Runtime -eq 'win-x64') {
        $legacy = Join-Path $updateOutput 'github-legacy'
        New-Item -ItemType Directory -Path $legacy -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $legacy 'update.json'), $githubJson, $encoding)
    }
    [IO.File]::WriteAllText((Join-Path $updateOutput 'update.json'), $updateIndex, $encoding)
    Write-Host "IIS：$updateVersionFolder，最后上传根目录的 update.json。"
    Write-Host "GitHub $Tag 附件：$($updateFull.package) 和 update-$Runtime.json。"
}
