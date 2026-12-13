# 直接启动 LOL 客户端（绕开 WeGame 的完整性校验），并在启动前确保选人页解锁补丁在位。
# 用法：
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\launch-client-direct.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\launch-client-direct.ps1 -SkipPatch
#
# 已知问题（2026-12-12 实测）：TCLS 仍然会走启动器的文件校验，补丁版 assets.wad 可能报
# 1400015 并拒绝启动，本脚本绕不开。遇到时用 apply-client-unlock.ps1 -Restore 还原，
# 或关闭下载中心的「选人页解锁」开关。
param(
    [switch]$SkipPatch,
    [string]$Tcls = 'E:\WeGameApps\英雄联盟（含经典模式）\TCLS\client.exe',
    [string]$Wad = 'E:\WeGameApps\英雄联盟（含经典模式）\LeagueClient\Plugins\rcp-fe-lol-champ-select\assets.wad'
)

$ErrorActionPreference = 'Stop'
$patchedHash = '7C80B7C967F7E859'
$applyScript = Join-Path $PSScriptRoot 'apply-champ-select-unlock.ps1'

if (-not (Test-Path $Tcls)) { throw "找不到 TCLS 启动器：$Tcls" }

$client = Get-Process -Name 'LeagueClient' -ErrorAction SilentlyContinue
if ($client) {
    Write-Host '客户端已在运行。请先退出客户端再使用本脚本（避免校验把补丁还原）。'
    return
}

if (-not $SkipPatch) {
    $current = (Get-FileHash $Wad -Algorithm SHA256).Hash.Substring(0, 16)
    if ($current -ne $patchedHash) {
        Write-Host "当前插件包未打补丁（$current），正在写入…"
        & powershell -NoProfile -ExecutionPolicy Bypass -File $applyScript
    } else {
        Write-Host "插件包已是补丁版（$current）"
    }
}

Write-Host '通过 TCLS 启动客户端（不经过 WeGame 主程序的修复校验）…'
Start-Process -FilePath $Tcls
Write-Host '已发出启动请求。'
Write-Host '注意：如果之后手动点过 WeGame 的「修复」，插件包会被还原，需要重新运行本脚本。'
