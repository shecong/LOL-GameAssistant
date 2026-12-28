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

& (Join-Path $PSScriptRoot 'diagnostics/capture-regalia-at-loading.ps1') @PSBoundParameters
