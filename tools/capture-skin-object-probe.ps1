#Requires -Version 5.1
<# Run one read-only object-probe request and store the raw reply. #>
param([string]$CoreDir = '', [string]$Output = '')

& (Join-Path $PSScriptRoot 'diagnostics/capture-skin-object-probe.ps1') @PSBoundParameters
