#Requires -Version 5.1
<#
.SYNOPSIS
  Signs SkinCoreRelay.sys and the user-mode skin binaries.

.DESCRIPTION
  Two modes:

    Dev    Creates (or reuses) a self-signed code-signing certificate in the current user's
           store, signs the driver, and prints the administrator steps that make Windows
           accept it (certificate trust + testsigning). A self-signed driver loads only
           with testsigning enabled; it never loads under default Driver Signature
           Enforcement, and it is not distributable.

    Product
           Signs with a real code-signing certificate (PFX). New kernel drivers additionally
           require Microsoft attestation: submit the signed .sys to the Partner Center
           hardware dashboard and ship the copy Microsoft returns.

.EXAMPLE
  powershell -NoProfile -File sign.ps1 -Mode Dev
  powershell -NoProfile -File sign.ps1 -Mode Product -Pfx C:\certs\ev.pfx -Password $env:PFX_PASSWORD
#>
param(
    [ValidateSet('Dev', 'Product')][string]$Mode = 'Dev',
    [string]$DriverPath = (Join-Path $PSScriptRoot 'bin\SkinCoreRelay.sys'),
    [string]$SigningDirectory = (Join-Path $PSScriptRoot 'signing'),
    [string]$Pfx,
    [string]$Password,
    [string]$Subject = 'CN=sc Assistant SkinCoreRelay Dev, O=sc Assistant, C=CN',
    [switch]$SkipUserMode
)
$ErrorActionPreference = 'Stop'

function Resolve-SignTool {
    $candidates = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin' -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
        Where-Object { Test-Path -LiteralPath $_ }
    if (-not $candidates) { throw 'signtool.exe not found. Install the Windows SDK.' }
    return ($candidates | Select-Object -First 1)
}

$signTool = Resolve-SignTool
New-Item -ItemType Directory -Path $SigningDirectory -Force | Out-Null

$targets = @($DriverPath)
if (-not $SkipUserMode) {
    $runtime = Join-Path $PSScriptRoot '..\..\LOL-GameAssistant\Tools\SkinCoreHybrid'
    $targets += @(
        (Join-Path $runtime 'league-skin-core.dll'),
        (Join-Path $runtime 'league-skin-hybrid-host.exe'),
        (Join-Path $runtime 'KctLoader.dll'),
        (Join-Path $PSScriptRoot '..\..\LOL-GameAssistant\Tools\SkinCore\league-skin-core.dll'),
        (Join-Path $PSScriptRoot '..\..\LOL-GameAssistant\Tools\SkinCore\league-skin-core-host.exe')
    ) | Where-Object { Test-Path -LiteralPath $_ }
}
foreach ($target in $targets) {
    if (-not (Test-Path -LiteralPath $target)) { throw "Missing signing target: $target" }
}

if ($Mode -eq 'Dev') {
    $pfxPath = Join-Path $SigningDirectory 'dev-skin-core.pfx'
    $cerPath = Join-Path $SigningDirectory 'dev-skin-core.cer'
    if (-not $Password) { $Password = 'SkinCoreRelayDev!' }
    $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $Subject -and $_.HasPrivateKey } |
        Sort-Object NotAfter -Descending | Select-Object -First 1
    if (-not $cert) {
        Write-Output "Creating self-signed code-signing certificate: $Subject"
        $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Subject `
            -CertStoreLocation Cert:\CurrentUser\My -KeyUsage DigitalSignature `
            -KeyExportPolicy Exportable -NotAfter (Get-Date).AddYears(2)
    }
    $secure = ConvertTo-SecureString -String $Password -Force -AsPlainText
    Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $secure | Out-Null
    Export-Certificate -Cert $cert -FilePath $cerPath | Out-Null
    Write-Output "Certificate: $($cert.Thumbprint)"
    Write-Output "PFX: $pfxPath"
    Write-Output "CER: $cerPath (import to LocalMachine Root + Trusted Publishers)"

    foreach ($target in $targets) {
        & $signTool sign /fd SHA256 /f $pfxPath /p $Password $target | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Signing failed: $target" }
        Write-Output "signed: $target"
    }

    Write-Output ''
    Write-Output 'Administrator steps (required: a self-signed kernel driver only loads in testsigning mode):'
    Write-Output ('  Import-Certificate -FilePath "{0}" -CertStoreLocation Cert:\LocalMachine\Root' -f $cerPath)
    Write-Output ('  Import-Certificate -FilePath "{0}" -CertStoreLocation Cert:\LocalMachine\TrustedPublisher' -f $cerPath)
    Write-Output '  bcdedit /set testsigning on'
    Write-Output '  Restart Windows, then: .\manage.ps1 -Action Install -DriverPath ".\bin\SkinCoreRelay.sys"'
    Write-Output ''
    Write-Output 'This signature is for local testing only. It is not accepted by default Driver Signature Enforcement.'
}
else {
    if (-not $Pfx) { throw 'Product mode requires -Pfx <path to code-signing .pfx>.' }
    if (-not (Test-Path -LiteralPath $Pfx)) { throw "PFX not found: $Pfx" }
    foreach ($target in $targets) {
        # RFC 3161 timestamp keeps the signature valid after the certificate expires.
        & $signTool sign /fd SHA256 /f $Pfx /p $Password /tr 'http://timestamp.digicert.com' /td SHA256 $target | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Signing failed: $target" }
        Write-Output "signed: $target"
    }
    Write-Output ''
    Write-Output 'Kernel driver: the signature still needs Microsoft attestation before default DSE accepts it.'
    Write-Output '  1. Sign with an EV code-signing certificate (above).'
    Write-Output '  2. Submit bin\SkinCoreRelay.sys at https://partner.microsoft.com/dashboard/hardware (Attestation signing).'
    Write-Output '  3. Replace bin\SkinCoreRelay.sys with the copy Microsoft returns, then rebuild the package.'
    Write-Output '  4. Only that returned file loads on customer machines with default Driver Signature Enforcement.'
}

Write-Output ''
Write-Output 'Signature verification:'
foreach ($target in $targets) {
    $signature = Get-AuthenticodeSignature -LiteralPath $target
    Write-Output ('  {0,-52} {1}' -f (Split-Path -Leaf $target), $signature.Status)
}
