param([string]$SourceResources = 'C:\app\PLskin\resources')

& (Join-Path $PSScriptRoot 'resources/prepare-cslol-resources.ps1') @PSBoundParameters
