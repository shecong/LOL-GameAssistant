[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-x86')][string]$Runtime = 'win-x64',
    [string]$CompilerPath,
    [string]$ChineseMessagesPath,
    [string]$OutputDirectory,
    [string]$UpdaterPath,
    [string]$UpdateSourcePath,
    [ref]$PayloadInfo,
    [switch]$CheckOnly
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $PSScriptRoot 'UpdatePublishing.ps1')
$tools = Join-Path $repo '.artifacts/installer-tools'
$project = Join-Path $repo 'LOL-GameAssistant/LOL-GameGUI.csproj'
$runtimeArch = $Runtime.ToLowerInvariant().Substring(4)
$Runtime = "win-$runtimeArch"
$entryName = Get-UpdateEntryExecutable -Repository $repo
[xml]$versionConfig = Get-Content -LiteralPath (Join-Path $repo 'build/Version.props') -Raw
$version = [string]$versionConfig.Project.PropertyGroup.SoftwareVersion
if ($version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
    throw 'Invalid SoftwareVersion in build/Version.props.'
}

if (-not $CheckOnly) { Assert-UpdateReleaseVersion -Repository $repo -Version $version }

if ($CompilerPath) {
    if (-not (Test-Path -LiteralPath $CompilerPath -PathType Leaf)) {
        throw "指定的 Inno Setup 编译器不存在，请指定 ISCC.exe 的完整路径：$CompilerPath"
    }
} else {
    # 仅为当前用户安装时，ISCC.exe 位于用户的 Programs 目录，通常不在 PATH 中。
    $candidates = @(
        Join-Path $tools 'inno-portable/tools/ISCC.exe'
        foreach ($root in @(${env:ProgramFiles(x86)}, $env:ProgramFiles, "$env:LOCALAPPDATA/Programs", "$env:USERPROFILE/AppData/Local/Programs")) {
            if ($root) {
                Join-Path $root 'Inno Setup 6/ISCC.exe'
                Join-Path $root 'Inno Setup 7/ISCC.exe'
            }
        }
    )
    $CompilerPath = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $CompilerPath) {
        $CompilerPath = (Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue).Source
    }
    if (-not $CompilerPath) {
        throw '找不到 Inno Setup 编译器 ISCC.exe。请安装 Inno Setup 6.7 或兼容版本，或通过 publish-update.bat -InstallerCompilerPath 指定完整路径（单独运行 build-installer.ps1 时用 -CompilerPath）。只生成更新包可在 BAT 后加 -SkipInstaller。'
    }
}
$CompilerPath = (Resolve-Path -LiteralPath $CompilerPath).Path
if (-not $CheckOnly) { Write-Host "Inno Setup 编译器：$CompilerPath" }
$runtimeConfig = Join-Path $repo "installer/runtime-$runtimeArch.json"
$runtimePackage = Get-Content -LiteralPath $runtimeConfig -Raw | ConvertFrom-Json
$runtimeUri = [Uri]$runtimePackage.url
if ($runtimePackage.version -notmatch '^11\.0\.(0|[1-9][0-9]*)$' -or !($runtimePackage.version -as [version]) -or
    $runtimePackage.sha256 -notmatch '^[0-9a-f]{64}$' -or
    -not $runtimeUri.IsAbsoluteUri -or $runtimeUri.Scheme -ne 'https' -or
    $runtimeUri.Host -notin @('download.microsoft.com', 'builds.dotnet.microsoft.com', 'dotnetcli.blob.core.windows.net')) {
    throw "Invalid Microsoft Desktop Runtime configuration in $runtimeConfig."
}
$runtimeInstaller = "windowsdesktop-runtime-$($runtimePackage.version)-$Runtime.exe"
if ([IO.Path]::GetFileName($runtimeUri.AbsolutePath) -ne $runtimeInstaller) {
    throw "Desktop Runtime URL does not match the configured $Runtime version."
}
if ($CheckOnly) {
    Assert-UpdatePayloadDependencies -Repository $repo -PublishDirectory (Join-Path $repo 'LOL-GameAssistant')
    return
}

if (-not $ChineseMessagesPath) {
    $ChineseMessagesPath = Join-Path (Split-Path $CompilerPath -Parent) 'Languages/ChineseSimplified.isl'
    if (-not (Test-Path -LiteralPath $ChineseMessagesPath -PathType Leaf)) {
        $ChineseMessagesPath = Join-Path $tools 'ChineseSimplified.isl'
        if (-not (Test-Path -LiteralPath $ChineseMessagesPath -PathType Leaf)) {
            New-Item -ItemType Directory -Path $tools -Force | Out-Null
            Invoke-WebRequest 'https://raw.githubusercontent.com/jrsoftware/issrc/refs/heads/main/Files/Languages/ChineseSimplified.isl' -OutFile $ChineseMessagesPath
        }
    }
}
$ChineseMessagesPath = (Resolve-Path -LiteralPath $ChineseMessagesPath).Path

if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo ".artifacts/installers/$version/$Runtime" }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$payload = Join-Path $repo ('.artifacts/installers/work/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $output -Force | Out-Null

$updater = Resolve-UpdateUpdater -Repository $repo -Runtime $Runtime -UpdaterPath $UpdaterPath
& dotnet publish $project -c Release -r $Runtime --self-contained false `
    -p:PublishSingleFile=true -p:PublishReadyToRun=true -o $payload
if ($LASTEXITCODE -ne 0) { throw 'Application publish failed.' }
$entry = Join-Path $payload $entryName
if ((Get-UpdateExecutableRuntime -Path $entry) -ne $Runtime) { throw "Expected a $Runtime application executable." }
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($entry).FileVersion -ne "$version.0") { throw "安装版主程序版本与配置不匹配：$entry" }
Get-UpdateOcrPaths -Directory $payload -ModelVersion (Get-UpdateOcrVersion -Repository $repo) | Out-Null
Assert-UpdatePayloadDependencies -Repository $repo -PublishDirectory $payload
Copy-Item -LiteralPath $updater -Destination (Join-Path $payload 'Updater.exe') -Force
if ($UpdateSourcePath) {
    # 复用便携包已处理过的源配置，在生成文件清单前覆盖，确保两种更新路径使用相同的下载源。
    Copy-Item -LiteralPath $UpdateSourcePath -Destination (Join-Path $payload 'update-source.json') -Force
}

foreach ($relative in @('Data/Skins/skins.plskin', 'Data/Skins/skinlib', 'Tools/Cslol/hashes.game.txt', 'Tools/PenguPlugin', 'settings.json', '.update', 'cache', 'logs', 'userdata')) {
    if (Test-Path -LiteralPath (Join-Path $payload $relative)) { throw "Unexpected installer payload: $relative" }
}
foreach ($relative in @('Tools/SkinCore/licenses/LICENSE', 'Tools/SkinCoreHybrid/licenses/LICENSE')) {
    $source = Join-Path (Join-Path $repo 'LOL-GameAssistant') $relative
    if (Test-Path -LiteralPath $source -PathType Leaf) {
        $destination = Join-Path $payload $relative
        New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $source -Destination $destination -Force
    }
}
Write-UpdateFileList -Directory $payload

$compilerArgs = @(
    "/DAppVersion=$version",
    "/DAppExe=$entryName",
    "/DPayloadDir=$payload",
    "/DOutputDirectory=$output",
    "/DChineseMessages=$ChineseMessagesPath",
    "/DRuntimeArch=$runtimeArch",
    "/DRuntimeUrl=$($runtimePackage.url)",
    "/DRuntimeInstaller=$runtimeInstaller",
    "/DRuntimeSha256=$($runtimePackage.sha256)",
    "/DRuntimeMinimumPatch=$(([Version]$runtimePackage.version).Build)",
    (Join-Path $repo 'installer/sc-assistant.iss')
)
& $CompilerPath @compilerArgs
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
$installer = Join-Path $output "sc-assistant-setup-$version-$Runtime.exe"
$hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$installer.sha256", "$hash  $([IO.Path]::GetFileName($installer))`n", [Text.UTF8Encoding]::new($false))
Write-Host "Installer: $installer"
Write-Host "SHA256: $hash"
if ($PSBoundParameters.ContainsKey('PayloadInfo')) {
    $PayloadInfo.Value = [pscustomobject]@{ Directory = $payload; MinDesktopRuntime = $runtimePackage.version }
}
