#requires -Version 5.1
<#
.SYNOPSIS
将现有游戏 API 与已编译的手机 H5 合并成服务器目录和 ZIP。
.DESCRIPTION
先在 HBuilderX 发行 LOL-Mobile 的 H5，再从仓库根目录执行此脚本。
每次在 .artifacts/companion 下新建独立目录。server 目录内容与 ZIP 根目录一致。
服务器需安装 ASP.NET Core 11 运行时。部署时保留原有 appsettings、环境变量及 data 目录。
脚本只编译并打包，不启动服务、不上传、不运行测试。
.PARAMETER Runtime
可指定 linux-x64、win-x64 等运行时标识。省略时生成跨平台框架依赖包。
.PARAMETER NoRestore
当前目标的 NuGet 依赖已还原时可跳过还原。
.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\publish-companion.ps1
.EXAMPLE
.\tools\publish-companion.ps1 -Runtime linux-x64
#>
[CmdletBinding()]
param(
    [ValidatePattern('^[a-zA-Z0-9]+(?:[.-][a-zA-Z0-9]+)*$')]
    [string]$Runtime,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$h5 = Join-Path $root 'LOL-Mobile/unpackage/dist/build/h5'
$project = Join-Path $root 'LOL-GameApi/LOL-GameApi.csproj'
foreach ($required in @('index.html', 'assets', 'static')) {
    if (!(Test-Path -LiteralPath (Join-Path $h5 $required))) {
        throw "缺少 H5 发行资源 $required。请先将手机端发行到 $h5"
    }
}

$stamp = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$releases = Join-Path $root '.artifacts/companion'
$null = [IO.Directory]::CreateDirectory($releases)
$output = Join-Path $releases $stamp
$null = New-Item -ItemType Directory -Path $output
$compiled = Join-Path $output 'compiled-api'
$server = Join-Path $output 'server'
$zip = Join-Path $output 'SC-Companion-Server.zip'
$publishArgs = @(
    'publish', $project, '-c', 'Release', '--self-contained', 'false', '-o', $compiled,
    '-p:UseAppHost=false', '-p:EnableDefaultContentItems=false', '-p:IsTransformWebConfigDisabled=true'
)
if ($Runtime) { $publishArgs += @('-r', $Runtime) }
if ($NoRestore) { $publishArgs += '--no-restore' }
Push-Location -LiteralPath $root
try {
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "服务端编译失败，退出码 $LASTEXITCODE" }
} finally {
    Pop-Location
}

# 仅收集运行文件和 H5 静态资源。配置、数据、调试文件和其他目录不进入部署包。
function Copy-CompanionAssets([string]$Source, [string]$Destination, [string]$Pattern) {
    foreach ($file in Get-ChildItem -LiteralPath $Source -File -Recurse) {
        $relative = $file.FullName.Substring($Source.Length + 1).Replace('\', '/')
        if ($relative -notmatch $Pattern) { continue }
        $target = Join-Path $Destination $relative
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy($file.FullName, $target, $false)
    }
}

$apiFiles = '^(?:LOL-GameApi\.(?:deps|runtimeconfig|staticwebassets\.endpoints)\.json|(?:runtimes/[\w.-]+/(?:[\w.-]+/)*)?[\w.-]+\.(?:dll|so|dylib|a))$'
$webFiles = '^(?:index\.html|(?:assets|static)/(?:[\w-]+/)*[\w.-]+\.(?:css|js|png|jpe?g|svg|webp|ico|woff2?|ttf))$'
Copy-CompanionAssets $compiled $server $apiFiles
Copy-CompanionAssets $h5 (Join-Path $server 'wwwroot/companion') $webFiles
foreach ($doc in @('LOL-GameApi/COMPANION.md', 'tools/companion-nginx.conf.example')) {
    [IO.File]::Copy((Join-Path $root $doc), (Join-Path $server ([IO.Path]::GetFileName($doc))), $false)
}
foreach ($required in @('LOL-GameApi.dll', 'LOL-GameApi.deps.json', 'LOL-GameApi.runtimeconfig.json', 'wwwroot/companion/index.html', 'wwwroot/companion/assets', 'wwwroot/companion/static')) {
    if (!(Test-Path -LiteralPath (Join-Path $server $required))) { throw "发布内容不完整，缺少 $required" }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($server, $zip)
Write-Host "服务器目录  $server"
Write-Host "部署包      $zip"
Write-Host "SHA256      $((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash)"
