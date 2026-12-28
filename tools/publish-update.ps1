[CmdletBinding()]
param(
    [string]$Version,
    [string]$Tag,
    [string]$OutputDirectory,
    [string]$PublishDirectory,
    [ValidateSet('win-x64', 'win-x86')][string]$Runtime = 'win-x64',
    [string]$ServerBaseUrl,
    [string]$ReleaseNotesFile,
    [switch]$AllowHttpServer,
    [switch]$RebuildUpdater,
    [string]$UpdaterPath,
    [switch]$BuildInstaller,
    [string]$InstallerCompilerPath,
    [switch]$FlatOutput,
    [switch]$StageRuntime,
    [switch]$SkipUpdaterBuild
)

& (Join-Path $PSScriptRoot 'publishing/publish-update.ps1') @PSBoundParameters
