#Requires -RunAsAdministrator
param(
    [ValidateSet('Install', 'Uninstall', 'Status')][string]$Action = 'Status',
    [string]$DriverPath = (Join-Path $PSScriptRoot 'SkinCoreRelay.sys'),
    # Per-install naming: nothing here has to match the sample defaults.
    [string]$ServiceName = '',
    [string]$DeviceName = '',
    [string]$IdentityPath = (Join-Path $env:LOCALAPPDATA 'LOL-GameAssistant\runtime-identity.json')
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $DriverPath) -and $Action -eq 'Install') { throw "Driver not found: $DriverPath" }
if ((Test-Path -LiteralPath $IdentityPath) -and ([string]::IsNullOrWhiteSpace($ServiceName) -or [string]::IsNullOrWhiteSpace($DeviceName))) {
    try {
        $identity = Get-Content -LiteralPath $IdentityPath -Raw | ConvertFrom-Json
        if ([string]::IsNullOrWhiteSpace($ServiceName)) { $ServiceName = [string]$identity.DriverService }
        if ([string]::IsNullOrWhiteSpace($DeviceName)) { $DeviceName = [string]$identity.DriverDevice }
    } catch {
        # A malformed identity file falls back to the legacy defaults below.
    }
}
if ([string]::IsNullOrWhiteSpace($ServiceName)) { $ServiceName = 'SkinCoreRelay' }
$namePattern = '^[A-Za-z0-9_.-]{1,64}$'
if ($ServiceName -notmatch $namePattern) { throw 'ServiceName must be 1-64 chars of [A-Za-z0-9_.-].' }
if ([string]::IsNullOrWhiteSpace($DeviceName)) { $DeviceName = $ServiceName }
if ($DeviceName -notmatch $namePattern) { throw 'DeviceName must be 1-64 chars of [A-Za-z0-9_.-].' }

$relayParameters = "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName\Parameters"
$relayHostDirectory = Split-Path -Parent $PSScriptRoot
$relayDeviceFile = Join-Path $relayHostDirectory 'relay-device.txt'
$relayService = Get-CimInstance Win32_SystemDriver -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue

if ($Action -eq 'Status') {
    if (-not $relayService) { Write-Output "$ServiceName is not installed."; return }
    $relayConfigured = (Get-ItemProperty -Path $relayParameters -Name DeviceName -ErrorAction SilentlyContinue).DeviceName
    $relayService | Select-Object Name, State, StartMode, PathName
    Write-Output ("Device: \\.\{0} ({1})" -f $DeviceName, $(if ($relayConfigured) { 'from registry' } else { 'default' }))
    Write-Output ("Host resolution file: {0}" -f $(if (Test-Path -LiteralPath $relayDeviceFile) { $relayDeviceFile } else { 'absent (host falls back to default)' }))
    return
}

if ($Action -eq 'Uninstall') {
    if ($relayService) {
        & sc.exe stop $ServiceName
        if ($LASTEXITCODE -notin @(0, 1062)) { throw 'Driver stop failed. Close relay clients first; no service was deleted.' }
        & sc.exe delete $ServiceName
        if ($LASTEXITCODE -ne 0) { throw 'Driver service deletion failed.' }
    }
    if (Test-Path -LiteralPath $relayParameters) { Remove-Item -LiteralPath $relayParameters -Recurse -Force }
    if (Test-Path -LiteralPath $relayDeviceFile) { Remove-Item -LiteralPath $relayDeviceFile -Force }
    Write-Output "$ServiceName removed."
    return
}

$relayResolvedPath = (Resolve-Path -LiteralPath $DriverPath).Path
if ([IO.Path]::GetExtension($relayResolvedPath) -ne '.sys') { throw 'Expected a .sys driver file.' }
$relaySignature = Get-AuthenticodeSignature -LiteralPath $relayResolvedPath
if ($relaySignature.Status -ne 'Valid') {
    throw ("Driver signature is not trusted ({0}). Sign it with sign.ps1 first. A self-signed driver also needs its certificate imported into LocalMachine Root + TrustedPublisher and 'bcdedit /set testsigning on' with a reboot; a production driver needs Microsoft attestation signing." -f $relaySignature.Status)
}
if ($relayService) {
    $relayExistingPath = $relayService.PathName.Trim('"')
    if ($relayExistingPath -ne $relayResolvedPath) { throw "A different $ServiceName service path is already registered. Uninstall the old package before installing this version." }
} else {
    & sc.exe create $ServiceName type= kernel start= demand binPath= ('"' + $relayResolvedPath + '"')
    if ($LASTEXITCODE -ne 0) { throw 'Driver service registration failed.' }
}
# License-driven naming: the driver reads this before creating the device object, and the
# host reads relay-device.txt so both sides agree without a rebuild.
New-Item -Path $relayParameters -Force | Out-Null
Set-ItemProperty -Path $relayParameters -Name DeviceName -Value $DeviceName -Type String
New-Item -ItemType Directory -Path $relayHostDirectory -Force | Out-Null
Set-Content -LiteralPath $relayDeviceFile -Value $DeviceName -Encoding utf8 -NoNewline
& sc.exe start $ServiceName
if ($LASTEXITCODE -notin @(0, 1056)) { throw 'Driver start was rejected. Inspect Windows Code Integrity/System events; the application will not bypass this failure.' }
Write-Output ("{0} running; device \\.\{1}" -f $ServiceName, $DeviceName)
