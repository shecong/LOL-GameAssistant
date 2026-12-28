[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-x86')][string]$Runtime = 'win-x64',
    [string]$CompilerPath,
    [string]$ChineseMessagesPath,
    [string]$OutputDirectory,
    [string]$UpdaterPath,
    [string]$UpdateSourcePath,
    [ref]$PayloadInfo,
    [switch]$CheckOnly
)

& (Join-Path $PSScriptRoot 'publishing/build-installer.ps1') @PSBoundParameters
