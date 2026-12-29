#requires -Version 7.0
# 在同步桌面强化表后运行。可用 -Items 指定本机 Data Dragon 中文版 item.json。
param([string]$Items)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '../..'
$source = Join-Path $root 'LOL-GameAssistant/Resources'
$target = Join-Path $root 'LOL-Mobile/features/mayhem'
New-Item -Path $target -ItemType Directory -Force | Out-Null

function Write-MobileTable([string]$File, [string[]]$Rows) {
    $text = "[`n" + ($Rows -join ",`n") + "`n]`n"
    Set-Content -LiteralPath (Join-Path $target $File) -Value $text -Encoding utf8NoBOM -NoNewline
}

$names = Get-Content (Join-Path $source 'augment-names.json') -Raw | ConvertFrom-Json -AsHashtable
$details = Get-Content (Join-Path $source 'augment-descriptions.json') -Raw | ConvertFrom-Json -AsHashtable
$augments = foreach ($key in $names.Keys) {
    if ([int]$key -lt 1000) { continue }
    $entry = $names[$key]
    # 去掉游戏富文本和运行时变量，不虚构可变数值。
    $detail = $details[$key] -replace '<[^>]+>|%i:[^%]+%', '' -replace '【\?】技能', '指定技能'
    $detail = $detail -replace '每\?秒', '定期' -replace '1\+\?个', '多个' -replace '\?([个次只])', '若干$1'
    $detail = $detail -replace '获得\s*\?。|，至多至\?|至\?秒?', ''
    $detail = $detail -replace '治疗你\?已损失生命值', '回复部分已损失生命值' -replace '所受的\?伤害', '所受的部分伤害'
    $detail = $detail -replace '\s*\?%?', '' -replace '\s+', ' '
    $detail = $detail.Trim()
    ConvertTo-Json -Compress -InputObject @([int]$key, $entry.name, $entry.rarity, $detail)
}
Write-MobileTable 'augments.json' $augments
if (!$Items) { return }

$dragon = Get-Content -LiteralPath $Items -Raw | ConvertFrom-Json -AsHashtable
$gear = foreach ($key in $dragon.data.Keys) {
    $row = $dragon.data[$key]
    if (!$row.maps['12'] -or [int]$key -ge 770000 -or !$row.gold.total) { continue }
    $parts = @($row.from | Where-Object { $_ } | ForEach-Object { [int]$_ })
    ConvertTo-Json -Compress -InputObject @([int]$key, $row.name, $row.gold.total, $parts)
}
Write-MobileTable 'items.json' $gear
