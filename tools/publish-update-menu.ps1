#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Position = 0)][ValidateSet('x64', 'x86', 'all')][string]$Architecture,
    [ValidateSet('Existing', 'Build')][string]$Mode = 'Existing',
    [string]$PublishDirectory,
    [string]$PublishRoot = 'E:\releases',
    [string]$OutputRoot = 'E:\release-assets',
    [string]$ReleaseNotesFile,
    [switch]$RebuildUpdater,
    [string]$UpdaterPath,
    [Alias('CompilerPath')][string]$InstallerCompilerPath,
    [switch]$SkipInstaller,
    [switch]$ServerOnly,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'

try {
    $releaseRepository = Split-Path $PSScriptRoot -Parent
    . (Join-Path $PSScriptRoot 'publishing/UpdatePublishing.ps1')
    # 没有 E 盘时，使用仓库的 VS 发布配置和本地成品目录，显式路径始终优先。
    $hasReleaseDrive = [IO.Directory]::Exists('E:\')
    if (-not $hasReleaseDrive -and -not $PSBoundParameters.ContainsKey('OutputRoot')) {
        $OutputRoot = Join-Path $releaseRepository 'artifacts/release'
    }
    $releaseEntryName = Get-UpdateEntryExecutable -Repository $releaseRepository
    [xml]$releaseVersionConfig = Get-Content -LiteralPath (Join-Path $releaseRepository 'build\Version.props') -Raw
    $releaseVersion = [string]$releaseVersionConfig.Project.PropertyGroup.SoftwareVersion
    if ($releaseVersion -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
        throw '请先在 build/Version.props 设置正确的 SoftwareVersion，例如 1.0.2。'
    }
    if (-not $CheckOnly) { Assert-UpdateReleaseVersion -Repository $releaseRepository -Version $releaseVersion }
    $releaseInteractive = -not $Architecture
    if ($releaseInteractive) {
        Write-Host "助手发布    v$releaseVersion"
        Write-Host '1=x64，2=x86（32 位），3=x64 和 x86，0=退出'
        $releaseChoice = (Read-Host '请选择架构').Trim()
        if ($releaseChoice -eq '0') { exit 0 }
        $Architecture = @{ '1'='x64'; '2'='x86'; '3'='all' }[$releaseChoice]
        if (-not $Architecture) { throw '选择无效，请输入 0 到 3。' }
        if (-not $PSBoundParameters.ContainsKey('Mode') -and -not $PublishDirectory) {
            Write-Host '1=打包 VS 已发布的文件夹（默认），2=自动构建主程序并打包，0=退出'
            $releaseMode = (Read-Host '请选择发布方式').Trim()
            if ($releaseMode -eq '0') { exit 0 }
            if ($releaseMode -eq '2') { $Mode = 'Build' }
            elseif ($releaseMode -and $releaseMode -ne '1') { throw '发布方式无效。' }
        }
    }
    $Architecture = $Architecture.ToLowerInvariant()
    $releaseIndex = New-UpdateIndexJson -Version $releaseVersion -ReleaseNotesFile $ReleaseNotesFile
    $releaseModelVersion = Get-UpdateOcrVersion -Repository $releaseRepository
    $releaseSettings = Get-Content -LiteralPath (Join-Path $releaseRepository 'LOL-GameAssistant\update-source.json') -Raw | ConvertFrom-Json
    $releaseArchitectures = if ($Architecture -eq 'all') { @('x64','x86') } else { @($Architecture) }
    if ($PublishDirectory -and ($Architecture -eq 'all' -or $Mode -eq 'Build')) {
        throw '-PublishDirectory 仅用于单个架构的 Existing 模式；全部架构请设置 -PublishRoot。'
    }
    if ($UpdaterPath -and ($Architecture -eq 'all' -or $RebuildUpdater)) {
        throw '-UpdaterPath 仅用于单个架构的复用模式，不能与 -RebuildUpdater 同时使用。'
    }
    if ($RebuildUpdater) {
        foreach ($releaseArch in $releaseArchitectures) {
            & (Join-Path $releaseRepository 'native\Updater\build.ps1') -Runtime ('win-' + $releaseArch) -CheckOnly
        }
    }
    $releaseTasks = @()
    foreach ($releaseArch in $releaseArchitectures) {
        $releaseRuntime = 'win-' + $releaseArch
        $releaseSource = $null
        if ($Mode -eq 'Existing') {
            $releaseCandidates = @()
            if ($PublishDirectory) { $releaseCandidates += $PublishDirectory }
            elseif (-not $hasReleaseDrive -and -not $PSBoundParameters.ContainsKey('PublishRoot')) {
                $releaseCandidates += Join-Path $releaseRepository "LOL-GameAssistant/bin/publish/$releaseRuntime"
            }
            else {
                $releaseCandidates += Join-Path $PublishRoot "$releaseVersion\$releaseRuntime\publish"
                $releaseCandidates += Join-Path $PublishRoot "$releaseVersion\$releaseRuntime"
                # 兼容目前已发布在 E:\releases\1.0.1 根部的 x64 完整包。
                if ($releaseArch -eq 'x64') { $releaseCandidates += Join-Path $PublishRoot $releaseVersion }
            }
            $releaseSource = $releaseCandidates | Where-Object { Test-Path -LiteralPath (Join-Path $_ $releaseEntryName) -PathType Leaf } | Select-Object -First 1
            if (-not $releaseSource -and $releaseInteractive) {
                $releaseSource = (Read-Host "找不到 $releaseRuntime 发布包，请输入 VS 实际发布目录").Trim().Trim('"')
            }
            if (-not $releaseSource -or -not (Test-Path -LiteralPath (Join-Path $releaseSource $releaseEntryName) -PathType Leaf)) {
                throw "找不到 $releaseRuntime 主程序。先用 VS 发布到 $($releaseCandidates[0])，或通过 -PublishDirectory 指定实际目录；自动构建请使用 -Mode Build。"
            }
            $releaseSource = [IO.Path]::GetFullPath($releaseSource)
            Assert-UpdatePayloadDependencies -Repository $releaseRepository -PublishDirectory $releaseSource
            Get-UpdateOcrPaths -Directory $releaseSource -ModelVersion $releaseModelVersion | Out-Null
            Assert-UpdatePortableRuntime -Directory $releaseSource -EntryExecutable $releaseEntryName
            foreach ($releaseUserPath in @('.update','logs','cache','userdata','settings.json')) {
                if (Test-Path -LiteralPath (Join-Path $releaseSource $releaseUserPath)) {
                    throw "发布目录包含运行数据 $releaseUserPath，不能直接打包。请用 VS 发布到干净目录，或改用 -Mode Build 自动构建；不要删除正在使用的更新事务或个人配置。"
                }
            }
            $releaseEntry = Join-Path $releaseSource $releaseEntryName
            $releaseInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($releaseEntry)
            if ($releaseInfo.FileVersion -ne "$releaseVersion.0") {
                throw "$releaseEntry 版本是 $($releaseInfo.FileVersion)，配置要求 $releaseVersion.0，请重新发布。"
            }
            if ((Get-UpdateExecutableRuntime -Path $releaseEntry) -ne $releaseRuntime) {
                throw "$releaseEntry 实际架构与 $releaseRuntime 不同，不能共用其他架构的发布包。"
            }
        }
        else {
            # Build 模式的原生依赖由仓库复制；预检也必须发现缺失文件。
            Assert-UpdatePayloadDependencies -Repository $releaseRepository -PublishDirectory (Join-Path $releaseRepository 'LOL-GameAssistant')
        }
        $releaseExistingUpdater = if (-not $RebuildUpdater) {
            Resolve-UpdateUpdater -Repository $releaseRepository -Runtime $releaseRuntime -PublishDirectory $releaseSource -UpdaterPath $UpdaterPath
        } else { $null }
        if (-not $SkipInstaller) {
            & (Join-Path $PSScriptRoot 'publishing/build-installer.ps1') -Runtime $releaseRuntime -CompilerPath $InstallerCompilerPath -CheckOnly
        }
        $releaseTasks += [pscustomobject]@{ Runtime=$releaseRuntime; Source=$releaseSource; Updater=$releaseExistingUpdater; ModelVersion=$releaseModelVersion }
    }

    $releaseRunRoot = [IO.Path]::GetFullPath((Join-Path $OutputRoot $releaseVersion))
    # 双击 BAT 重打同版本时保留旧产物，使用独立目录；显式指定输出根目录仍严格禁止覆盖。
    if ($releaseInteractive -and -not $PSBoundParameters.ContainsKey('OutputRoot') -and (Test-Path -LiteralPath $releaseRunRoot)) {
        $releaseRunRoot = [IO.Path]::GetFullPath((Join-Path $OutputRoot (
            $releaseVersion + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))))
        Write-Host "本版本已有输出，将保留原文件并改用新目录：$releaseRunRoot"
    }
    $releaseRuntimes = @($releaseTasks | ForEach-Object { $_.Runtime })
    foreach ($releaseTask in $releaseTasks) {
        if ($releaseTask.Source -and ($releaseRunRoot.Equals($releaseTask.Source, [StringComparison]::OrdinalIgnoreCase) -or $releaseRunRoot.StartsWith($releaseTask.Source.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase))) {
            throw '打包输出不能位于输入发布目录内部，请修改 -OutputRoot。'
        }
    }
    Assert-UpdateReleaseAvailable -Directory $releaseRunRoot -Version $releaseVersion -Runtime $releaseRuntimes `
        -ServerOnly:$ServerOnly -SkipInstaller:$SkipInstaller
    Write-Host "版本：$releaseVersion；入口：$releaseEntryName；方式：$Mode；服务器：$($releaseSettings.serverBaseUrl)"
    Write-Host '便携版每个架构只生成一个完整 ZIP，含主程序、运行时和 OCR 模型。'
    if (-not $SkipInstaller) { Write-Host '同时生成安装器和安装版专用的程序、OCR 更新包。' }
    Write-Host '改名前仍运行 LOL-GameGUI.exe 的旧客户端需先下载一次完整包，无法直接自动更新到新入口。'
    $releaseTasks | Format-Table Runtime,Source,Updater,ModelVersion -AutoSize | Out-Host
    Write-Host "本次输出目录：$releaseRunRoot"
    if ($Architecture -eq 'all') { Write-Host '默认复用对应架构的现成更新器，无需 C++ 编译器；各架构的 OCR、SkinCore、GameOverlay 依赖仍需兼容性验收。' }
    if ($CheckOnly) { Write-Host '发布配置检查完成。'; exit 0 }

    foreach ($releaseTask in $releaseTasks) {
        $releaseArguments = @{ Runtime=$releaseTask.Runtime; OutputDirectory=(Join-Path $releaseRunRoot 'server'); StageRuntime=$true }
        if ($ReleaseNotesFile) { $releaseArguments.ReleaseNotesFile = $ReleaseNotesFile }
        if ($RebuildUpdater) { $releaseArguments.RebuildUpdater = $true }
        else { $releaseArguments.UpdaterPath = $releaseTask.Updater }
        if ($releaseTask.Source) { $releaseArguments.PublishDirectory = $releaseTask.Source }
        if ($releaseSettings.serverBaseUrl) {
            $releaseArguments.ServerBaseUrl = [string]$releaseSettings.serverBaseUrl
            $releaseArguments.AllowHttpServer = ($releaseSettings.allowHttp -eq $true)
        }
        if (-not $SkipInstaller) {
            $releaseArguments.BuildInstaller = $true
            $releaseArguments.InstallerCompilerPath = $InstallerCompilerPath
        }
        & (Join-Path $PSScriptRoot 'publishing/publish-update.ps1') @releaseArguments
    }
    Complete-UpdateRelease -Directory $releaseRunRoot -IndexJson $releaseIndex -Runtime $releaseRuntimes `
        -SkipInstaller:$SkipInstaller -ServerOnly:$ServerOnly
} catch {
    [Console]::Error.WriteLine('发布未完成：' + $_.Exception.Message)
    exit 1
}
