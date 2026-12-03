# 恢复/应用「选人界面皮肤与炫彩解锁」的客户端 WAD 补丁。
# 用法：
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\apply-champ-select-unlock.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\apply-champ-select-unlock.ps1 -Restore
# 客户端运行期间插件包被占用，必须先完全退出客户端（LeagueClient / LeagueClientUx / UxRender）。
param(
    [switch]$Restore,
    [string]$GameClient = 'E:\WeGameApps\英雄联盟（含经典模式）\LeagueClient'
)

$ErrorActionPreference = 'Stop'
$pluginDir = Join-Path $GameClient 'Plugins\rcp-fe-lol-champ-select'
$wad = Join-Path $pluginDir 'assets.wad'
$work = Join-Path $PSScriptRoot '..\tmp\plugin-wad'
$patched = Join-Path $work 'assets.patched5.wad'
$original = Join-Path $work 'assets.wad.original'
$backup = Join-Path $work ('assets.wad.current-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))

if (-not (Test-Path $wad)) { throw "找不到插件包：$wad" }

$running = Get-Process -Name 'LeagueClient' -ErrorAction SilentlyContinue
if ($running) { throw '客户端仍在运行，请完全退出 LeagueClient / LeagueClientUx / LeagueClientUxRender 后重试。' }

if ($Restore) {
    if (-not (Test-Path $original)) { throw "缺少原版备份：$original" }
    Copy-Item $original $wad -Force
    Write-Host ('已还原原版插件包：' + (Get-FileHash $wad -Algorithm SHA256).Hash.Substring(0, 16))
    return
}

if (-not (Test-Path $patched)) { throw "缺少解锁补丁包：$patched" }

# 备份当前文件（仅在需要时才覆盖旧备份）
Copy-Item $wad $backup -Force
$before = (Get-FileHash $wad -Algorithm SHA256).Hash
Copy-Item $patched $wad -Force
$after = (Get-FileHash $wad -Algorithm SHA256).Hash
$expected = (Get-FileHash $patched -Algorithm SHA256).Hash

if ($after -ne $expected) { throw "写入后校验不一致：$after != $expected" }
Write-Host ('已应用选人界面解锁补丁')
Write-Host ('  原文件：' + $before.Substring(0, 16) + '（备份到 ' + $backup + '）')
Write-Host ('  现文件：' + $after.Substring(0, 16) + '  大小 ' + (Get-Item $wad).Length)
Write-Host '重启客户端后生效：选人页皮肤与炫彩不再显示锁。'
