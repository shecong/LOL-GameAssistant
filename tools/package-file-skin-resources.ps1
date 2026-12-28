[CmdletBinding()]
param(
    [string]$SourceDirectory,
    [string]$OutputDirectory,
    [string]$ServerBaseUrl = 'http://159.75.148.241/',
    [string]$Tag,
    [string]$ResourceVersion = (Get-Date -Format 'yy.MMdd'),
    [string]$GamePatch = '',
    [string]$ReleaseNotes = '更新游戏外换肤资源。',
    [switch]$IncludeServerMirror
)

& (Join-Path $PSScriptRoot 'publishing/package-file-skin-resources.ps1') @PSBoundParameters
