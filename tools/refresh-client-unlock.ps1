# 一键刷新客户端解锁状态：清 CEF 缓存 → 确认两个 WAD 补丁 → 直接启动客户端。
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File tools\refresh-client-unlock.ps1
# 客户端运行期间文件被占用，必须先完全退出客户端。
param(
    [string]$GameClient = 'E:\WeGameApps\英雄联盟（含经典模式）\LeagueClient',
    [string]$CacheRoot = "$env:LOCALAPPDATA\Riot Games\League of Legends\Cache"
)

$ErrorActionPreference = 'Stop'

if (Get-Process -Name 'LeagueClient' -ErrorAction SilentlyContinue) {
    throw '客户端仍在运行，请完全退出 LeagueClient / LeagueClientUx / LeagueClientUxRender 后重试。'
}

if (Test-Path $CacheRoot) {
    foreach ($name in 'Cache', 'Code Cache') {
        $path = Join-Path $CacheRoot $name
        if (-not (Test-Path $path)) { continue }
        try {
            Remove-Item $path -Recurse -Force -ErrorAction Stop
            Write-Host ("已清理 CEF 缓存：" + $name)
        } catch {
            Write-Host ("缓存清理失败（可忽略）：" + $name + " - " + $_.Exception.Message)
        }
    }
} else {
    Write-Host ("未找到客户端缓存目录：" + $CacheRoot)
}

& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'apply-client-unlock.ps1') -GameClient $GameClient

$tcls = Join-Path $GameClient '..\TCLS\client.exe'
if (Test-Path $tcls) {
    Write-Host '通过 TCLS 启动客户端…'
    Start-Process -FilePath (Resolve-Path $tcls)
} else {
    Write-Host ("找不到 TCLS 启动器：" + $tcls + "，请手动启动。")
}
