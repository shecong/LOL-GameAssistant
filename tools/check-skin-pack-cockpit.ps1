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

& (Join-Path $PSScriptRoot 'diagnostics/check-skin-pack-cockpit.ps1') @PSBoundParameters
exit $LASTEXITCODE
