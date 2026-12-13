# 应用「选人界面皮肤 + 炫彩解锁」补丁：champ-select 与 jade 两个插件包一起处理。
# 用法：
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\apply-client-unlock.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\apply-client-unlock.ps1 -Restore
# 客户端运行期间文件被占用，必须先完全退出客户端。
#
# 已知问题（2026-12-12 实测）：国服启动器会校验客户端目录，补丁版 assets.wad 会被判定为
# 文件异常（1400015）并拒绝拉起客户端，用 TCLS 直接启动也绕不过去。产品里「下载中心 →
# 选人页解锁」开关走的就是这条通道：开=写入，关=还原官方；遇到拦截时用 -Restore。
param(
    [switch]$Restore,
    [string]$GameClient = 'E:\WeGameApps\英雄联盟（含经典模式）\LeagueClient'
)

$ErrorActionPreference = 'Stop'
$work = Join-Path $PSScriptRoot '..\tmp\plugin-wad'

$items = @(
    @{ Name = 'champ-select'; Wad = Join-Path $GameClient 'Plugins\rcp-fe-lol-champ-select\assets.wad';
       Patched = Join-Path $work 'assets.patched5.wad'; Original = Join-Path $work 'assets.wad.original' },
    @{ Name = 'jade'; Wad = Join-Path $GameClient 'Plugins\rcp-fe-lol-jade\assets.wad';
       Patched = Join-Path $work 'jade.patched.wad'; Original = Join-Path $work 'jade.original.wad' }
)

$client = Get-Process -Name 'LeagueClient' -ErrorAction SilentlyContinue
if ($client) { throw '客户端仍在运行，请完全退出 LeagueClient / LeagueClientUx / LeagueClientUxRender 后重试。' }

foreach ($item in $items) {
    if (-not (Test-Path $item.Wad)) { Write-Host ("跳过（找不到）：" + $item.Wad); continue }
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    if ($Restore) {
        if (-not (Test-Path $item.Original)) { Write-Host ("缺少原版备份，跳过：" + $item.Name); continue }
        Copy-Item $item.Original $item.Wad -Force
        Write-Host ("已还原 " + $item.Name + "：" + (Get-FileHash $item.Wad -Algorithm SHA256).Hash.Substring(0, 16))
        continue
    }
    if (-not (Test-Path $item.Patched)) { Write-Host ("缺少补丁包，跳过：" + $item.Patched); continue }
    $backup = Join-Path $work ("{0}.current-{1}.wad" -f $item.Name, $stamp)
    Copy-Item $item.Wad $backup -Force
    $before = (Get-FileHash $item.Wad -Algorithm SHA256).Hash.Substring(0, 16)
    Copy-Item $item.Patched $item.Wad -Force
    $after = (Get-FileHash $item.Wad -Algorithm SHA256).Hash.Substring(0, 16)
    $expected = (Get-FileHash $item.Patched -Algorithm SHA256).Hash.Substring(0, 16)
    if ($after -ne $expected) { throw ("写入校验失败：" + $item.Name + " " + $after + " != " + $expected) }
    Write-Host ("已应用 " + $item.Name + "：" + $before + " -> " + $after + "（" + (Get-Item $item.Wad).Length + " 字节）")
}

if (-not $Restore) {
    Write-Host '补丁已就位。启动器校验可能拦下补丁版客户端（1400015）；遇到时用 -Restore 还原，'
    Write-Host '或关闭下载中心「选人页解锁」开关（同一个写入/还原动作）。'
}
