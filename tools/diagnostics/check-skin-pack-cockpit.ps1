<#
.SYNOPSIS
    检查文件换肤包是否携带"座舱类"特效（相机绑定 VFX）与 R 技能 HUD 资源。

.DESCRIPTION
    针对源计划薇恩 R 座舱缺失一类的反馈，离线核对包内容而不是靠实机肉眼：
      1. 解包 overlay WAD；
      2. 核对槽位 0 皮肤定义（skins/skin0.bin）的路径键是否改写正确；
      3. 核对特效银行 map[hash,link] 中的相机特效映射：
           键 = Fnv1a32("<英雄>_r_cameraboundvfx")
           值 = Fnv1a32("characters/<英雄>/skins/skin<槽位>/particles/<英雄>_skin<槽位>_r_cameraboundvfx")
      4. 核对 R 技能 HUD 贴图与动画定义；
      5. 薄包（定义 link 到游戏 skin<N>.bin）额外回查游戏原始 WAD。

    PASS 只说明"资源在包里且键正确"，不说明实机画面对；画面结论仍要靠对局录像。

.EXAMPLE
    ./tools/check-skin-pack-cockpit.ps1 -PackPath "$env:LOCALAPPDATA\LOL-GameAssistant\Cslol\verified-packs\20261212-231115-915\Vayne\67011\Vayne.wad.client"

.EXAMPLE
    ./tools/check-skin-pack-cockpit.ps1 -Slot 67011 -LibraryRun 20261212-225627-043
#>
[CmdletBinding()]
param(
    [string]$PackPath,
    [string]$Champion = 'Vayne',
    [int]$SkinSlot = 11,
    [int]$SkinId = 0,
    [string]$LibraryRun,
    [string]$GamePath = 'C:\Riot Games\League of Legends\Game',
    [string]$ToolsPath,
    [switch]$KeepExtract,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'
$issues = [System.Collections.Generic.List[string]]::new()
$checks = [System.Collections.Generic.List[object]]::new()

function Add-Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    $checks.Add([pscustomobject]@{ Check = $Name; Result = if ($Ok) { 'PASS' } else { 'FAIL' }; Detail = $Detail })
    if (-not $Ok) { $issues.Add("$Name — $Detail") }
}

function Get-Fnv1a32 {
    param([string]$Text)
    [uint64]$hash = 2166136261
    foreach ($b in [System.Text.Encoding]::UTF8.GetBytes($Text)) {
        $hash = $hash -bxor [uint64]$b
        $hash = ($hash * 16777619) % 4294967296
    }
    return [uint32]$hash
}

function Get-DwordBytes {
    param([uint32]$Value)
    return [BitConverter]::GetBytes($Value)
}

function Test-Bytes {
    param([byte[]]$Haystack, [byte[]]$Needle)
    if ($Haystack.Length -lt $Needle.Length) { return 0 }
    $count = 0
    $i = 0
    while ($i -le $Haystack.Length - $Needle.Length) {
        $j = 0
        while ($j -lt $Needle.Length -and $Haystack[$i + $j] -eq $Needle[$j]) { $j++ }
        if ($j -eq $Needle.Length) { $count++; $i += $Needle.Length } else { $i++ }
    }
    return $count
}

function ConvertTo-LowerAscii {
    param([byte[]]$Data)
    $copy = [byte[]]::new($Data.Length)
    for ($i = 0; $i -lt $Data.Length; $i++) {
        $value = $Data[$i]
        $copy[$i] = if ($value -ge 65 -and $value -le 90) { [byte]($value + 32) } else { $value }
    }
    return $copy
}

function Test-Text {
    param([byte[]]$Haystack, [string]$Ascii)
    $needle = [System.Text.Encoding]::ASCII.GetBytes($Ascii.ToLowerInvariant())
    return (Test-Bytes (ConvertTo-LowerAscii $Haystack) $needle) -gt 0
}

# ---- 资源与工具定位 -------------------------------------------------------
$resourceRoot = Join-Path $env:LOCALAPPDATA 'LOL-GameAssistant\FileSkinResources'
$libraryRoot = Join-Path $env:LOCALAPPDATA 'LOL-GameAssistant\Cslol\verified-packs'

# 允许直接写皮肤 ID（如 67011）：目录名用 ID，资源槽位用 ID % 1000。
if ($SkinSlot -ge 1000) { $SkinId = $SkinSlot; $SkinSlot = $SkinSlot % 1000 }
if ($SkinId -eq 0) { $SkinId = $SkinSlot }

if ($LibraryRun) {
    $PackPath = Join-Path $libraryRoot "$LibraryRun\$Champion\$SkinId\$Champion.wad.client"
}
if (-not $PackPath) {
    $current = Get-Content (Join-Path $libraryRoot 'selection.json') -Raw | ConvertFrom-Json
    $PackPath = Join-Path $libraryRoot "$($current.Current)\$Champion\$SkinId\$Champion.wad.client"
}
if (-not (Test-Path $PackPath)) { throw "找不到皮肤包：$PackPath" }

if (-not $ToolsPath) {
    $pointer = Join-Path $resourceRoot 'current.txt'
    $active = if (Test-Path $pointer) { Join-Path $resourceRoot (Get-Content $pointer -Raw).Trim() } else { $null }
    $candidates = @()
    if ($active) { $candidates += (Join-Path $active 'Tools\Cslol') }
    $candidates += (Get-ChildItem $resourceRoot -Directory -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | ForEach-Object { Join-Path $_.FullName 'Tools\Cslol' })
    $ToolsPath = $candidates | Where-Object { Test-Path (Join-Path $_ 'wad-extract.exe') } | Select-Object -First 1
}
if (-not $ToolsPath) { throw '找不到 Tools\Cslol\wad-extract.exe，无法解包' }
$extractExe = Join-Path $ToolsPath 'wad-extract.exe'
$hashList = Join-Path $ToolsPath 'hashes.game.txt'

$champ = $Champion.ToLowerInvariant()
$work = Join-Path ([System.IO.Path]::GetTempPath()) ('cockpit-audit-' + [guid]::NewGuid().ToString('N'))

try {
    # ---- 期望的键 ---------------------------------------------------------
    $slotPath = "characters/$champ/skins/skin0"
    $slotKey = Get-Fnv1a32 $slotPath
    $bankKey = Get-Fnv1a32 ("${champ}_r_cameraboundvfx")
    $vfxPath = "characters/$champ/skins/skin$SkinSlot/particles/${champ}_skin${SkinSlot}_r_cameraboundvfx"
    $vfxKey = Get-Fnv1a32 $vfxPath
    $pair = (Get-DwordBytes $bankKey) + (Get-DwordBytes $vfxKey)
    $hudNeedles = @(
        "_skin${SkinSlot}_r_hudelementstop",
        "_skin${SkinSlot}_r_hudelementsbottom",
        "_skin${SkinSlot}_r_screensides",
        "_skin${SkinSlot}_r_weaponhud"
    )
    $cameraName = "${champ}_skin${SkinSlot}_r_cameraboundvfx"
    $hudName = "${champ}_skin${SkinSlot}_r_weaponhud"

    # ---- 解包 -------------------------------------------------------------
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    & $extractExe $PackPath $work $hashList *> $null
    if ($LASTEXITCODE -ne 0) { throw "解包失败（exit $LASTEXITCODE）：$PackPath" }

    $slotFile = Join-Path $work "data\characters\$champ\skins\skin0.bin"
    Add-Check "槽位 0 皮肤定义存在" (Test-Path $slotFile) "data/characters/$champ/skins/skin0.bin"

    if (Test-Path $slotFile) {
        $definition = [System.IO.File]::ReadAllBytes($slotFile)
        $slotHits = Test-Bytes $definition (Get-DwordBytes $slotKey)
        Add-Check "定义路径键已改写为槽位 0" ($slotHits -ge 2) "0x$($slotKey.ToString('X8')) 出现 $slotHits 次（期望 2：条目键 + 自身 hash 字段）"

        $pairHits = Test-Bytes $definition $pair
        if ($pairHits -ge 1) {
            Add-Check "相机特效映射在包内" $true "0x$($bankKey.ToString('X8')) -> 0x$($vfxKey.ToString('X8'))"
        }
        else {
            # 薄包会 link 到游戏原版 skin<N>.bin，映射从那边解析。
            $linked = Test-Text $definition "data/characters/$champ/skins/skin$SkinSlot.bin"
            $gameWad = Join-Path $GamePath "DATA\FINAL\Champions\$Champion.wad.client"
            $gameHit = 0
            if ($linked -and (Test-Path $gameWad)) {
                $gameWork = Join-Path $work '_game'
                New-Item -ItemType Directory -Force -Path $gameWork | Out-Null
                & $extractExe $gameWad $gameWork $hashList *> $null
                $gameSlot = Join-Path $gameWork "data\characters\$champ\skins\skin$SkinSlot.bin"
                if (Test-Path $gameSlot) {
                    $gameHit = Test-Bytes ([System.IO.File]::ReadAllBytes($gameSlot)) $pair
                }
            }
            Add-Check "相机特效映射可解析（薄包回查游戏原版）" ($gameHit -ge 1) `
                $(if ($gameHit -ge 1) { "包 link 到 skin$SkinSlot.bin，游戏原版含该映射" } else { "包内与游戏原版都找不到 0x$($bankKey.ToString('X8')) -> 0x$($vfxKey.ToString('X8'))" })
        }

        $missingHud = @($hudNeedles | Where-Object { -not (Test-Text $definition $_) })
        Add-Check "R 座舱 HUD 资源引用完整" ($missingHud.Count -eq 0) `
            $(if ($missingHud.Count -eq 0) { '上下边框/两侧/武器 HUD 四类引用齐全' } else { '缺少：' + ($missingHud -join ', ') })

        Add-Check "相机绑定特效对象名存在" (Test-Text $definition $cameraName) $cameraName

        # 0x87B1D303 = SkinCharacterDataProperties 上的技能特效绑定表：
        # { spellObject -> [effectNameHash] }。原生皮肤靠引擎按槽位触发，槽位 0 覆盖必须自带这张表，
        # 否则特效对象在包里也没人请求（PLskin 2.2.3 的 PROJECT Vayne 就是靠它出座舱）。
        $bindHits = Test-Bytes $definition (Get-DwordBytes ([uint32]::Parse('87B1D303', [System.Globalization.NumberStyles]::HexNumber)))
        Add-Check "技能特效绑定表（0x87B1D303）存在" ($bindHits -ge 1) `
            $(if ($bindHits -ge 1) { "含 0x87B1D303 绑定，请求方可指向对应 SpellObject" } else { '缺少 0x87B1D303：相机特效没有请求方，实机不会出画（对照 PLskin 2.2.3）' })
    }

    $animationFile = Join-Path $work "data\characters\$champ\animations\skin0.bin"
    $animationLinked = $definition -and (Test-Text $definition "animations/skin$SkinSlot.bin")
    Add-Check "动画定义可解析（包内或 link 到原版）" ((Test-Path $animationFile) -or $animationLinked) `
        $(if (Test-Path $animationFile) { '包内 data/characters/' + $champ + '/animations/skin0.bin' } elseif ($animationLinked) { "定义 link 到 animations/skin$SkinSlot.bin（游戏原版）" } else { '包内没有动画定义，定义也没有 link 到 animations/skin' + $SkinSlot + '.bin' })

    $jadeFile = Join-Path $work "data\characters\jade_$champ\skins\skin0.bin"
    if (Test-Path $jadeFile) {
        $jade = [System.IO.File]::ReadAllBytes($jadeFile)
        $jadeHits = Test-Bytes $jade (Get-DwordBytes (Get-Fnv1a32 "characters/jade_$champ/skins/skin0"))
        Add-Check "jade 英雄定义键一致" ($jadeHits -ge 2) "0x$((Get-Fnv1a32 "characters/jade_$champ/skins/skin0").ToString('X8')) 出现 $jadeHits 次"
    }

    $result = [ordered]@{
        pack            = (Resolve-Path $PackPath).Path
        packBytes       = (Get-Item $PackPath).Length
        packSha256      = (Get-FileHash $PackPath -Algorithm SHA256).Hash
        champion        = $Champion
        skinSlot        = $SkinSlot
        slotPathKey     = ('0x{0:X8}' -f $slotKey)
        bankKey         = ('0x{0:X8}' -f $bankKey)
        cameraVfxKey    = ('0x{0:X8}' -f $vfxKey)
        cameraVfxPath   = $vfxPath
        checks          = $checks
        verdict         = if ($issues.Count -eq 0) { 'PASS' } else { 'FAIL' }
        issues          = $issues
    }

    if ($Json) {
        $result | ConvertTo-Json -Depth 5
    }
    else {
        Write-Host ''
        Write-Host "包：$($result.pack)  ($([math]::Round($result.packBytes/1KB,1)) KB)"
        Write-Host "SHA256：$($result.packSha256)"
        Write-Host ''
        $checks | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
        Write-Host "座舱链路：$($champ)_r_cameraboundvfx (0x$($bankKey.ToString('X8'))) -> 0x$($vfxKey.ToString('X8'))"
        Write-Host "          -> $vfxPath"
        Write-Host ''
        if ($issues.Count -eq 0) {
            Write-Host '结论 PASS：座舱特效与 R HUD 资源都在包里，生成端没丢东西。'
            Write-Host '实机仍无画面 → 触发条件在引擎侧（皮肤槽位/角色数据绑定），不是包内容问题。'
        }
        else {
            Write-Host '结论 FAIL：'
            $issues | ForEach-Object { Write-Host "  - $_" }
        }
    }

    if ($issues.Count -gt 0) { exit 1 } else { exit 0 }
}
finally {
    if (-not $KeepExtract -and (Test-Path $work)) {
        try { Remove-Item $work -Recurse -Force } catch { }
    }
    elseif ($KeepExtract) { Write-Host "解包目录保留：$work" }
}
