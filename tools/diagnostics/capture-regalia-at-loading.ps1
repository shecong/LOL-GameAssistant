#Requires -Version 5.1
<#
Capture the Regalia (rank border) evidence while the loading screen exists.

The loading cards and the per-player Regalia components only exist for a short
window when a match starts; after loading they are gone, so the card vtables and
the local player slot cannot be recovered from an in-game process.

Run this from an administrator PowerShell (the game process is High integrity):
    powershell -NoProfile -ExecutionPolicy Bypass -File tools\capture-regalia-at-loading.ps1
Start a match; the script polls the read-only probe and saves the first snapshot
that contains a live Regalia component (and the card vtables found in the same
moment). Everything it calls is read-only.
#>
param(
    [int]$WaitMinutes = 90,
    [int]$IntervalSeconds = 3,
    [string]$CoreDir = '',
    [string]$Output = ''
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $CoreDir) { $CoreDir = Join-Path $root 'LOL-GameAssistant\Tools\SkinCore' }
$hostExe = Join-Path $CoreDir 'league-skin-core-host.exe'
if (-not (Test-Path -LiteralPath $hostExe)) { throw "缺少核心宿主：$hostExe" }
if (-not $Output) {
    $Output = Join-Path $root ('.artifacts\regalia-loading-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
New-Item -ItemType Directory -Path $Output -Force | Out-Null
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$elevated = (New-Object Security.Principal.WindowsPrincipal($identity)).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $elevated) { throw '必须以管理员身份运行：游戏进程是 High 完整性，普通令牌会被 UIPI 拒绝。' }

$deadline = (Get-Date).AddMinutes($WaitMinutes)
$attempt = 0
while ((Get-Date) -lt $deadline) {
    $attempt++
    if (-not (Get-Process -Name 'League of Legends' -ErrorAction SilentlyContinue)) {
        Start-Sleep -Seconds $IntervalSeconds
        continue
    }
    $entities = & $hostExe regalia-probe entities 2>&1 | Out-String
    $entities | Set-Content -LiteralPath (Join-Path $Output 'entities-last.json') -Encoding utf8
    $parsed = $null
    try { $parsed = $entities.Substring(0, $entities.LastIndexOf('}') + 1) | ConvertFrom-Json } catch { }
    $live = $parsed -and $parsed.entities -and @($parsed.entities | Where-Object { $_.component_vtable_rva -and $_.component_vtable_rva -gt 0 }).Count -gt 0
    if (-not $live) { Start-Sleep -Seconds $IntervalSeconds; continue }
    Write-Host "loading window detected (attempt $attempt)"
    $cards = & $hostExe regalia-probe cards 2>&1 | Out-String
    $stamp = Get-Date -Format 'HHmmss'
    Set-Content -LiteralPath (Join-Path $Output "entities-$stamp.json") -Value $entities -Encoding utf8
    Set-Content -LiteralPath (Join-Path $Output "cards-$stamp.json") -Value $cards -Encoding utf8
    Write-Host "saved to $Output"
    Write-Host ($parsed.entities | Where-Object { $_.component_vtable_rva } | ConvertTo-Json -Depth 4)
    return
}
throw "在 $WaitMinutes 分钟内没有等到加载阶段。请在开下一局时重新运行。"
