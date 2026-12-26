#requires -Version 5.1
[CmdletBinding()]
param([switch]$SkipRelayPublish)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$base = Join-Path $repo '.artifacts/companion-https'
$h5 = Join-Path $repo 'LOL-Mobile/unpackage/dist/build/h5'
$relay = Join-Path $base 'relay'
$vendor = Join-Path $base 'vendor'
$batch = Join-Path $base ((Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
$app = Join-Path $batch 'payload'
$outputDir = Join-Path $batch 'installer'
foreach ($dir in @($vendor, $outputDir, "$app/https", "$app/relay/wwwroot/companion")) {
    $null = [IO.Directory]::CreateDirectory($dir)
}
if (!(Test-Path -LiteralPath "$h5/index.html")) { throw "Build the H5 app first." }
if (!$SkipRelayPublish) {
    dotnet publish "$PSScriptRoot/RelayHost/SCCompanionRelay.csproj" -c Release -r win-x64 -o $relay -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw "Relay publish failed." }
}

# Pinned SHA512 from https://github.com/caddyserver/caddy/releases/download/v2.11.9/caddy_2.11.9_checksums.txt
$name = "caddy_2.11.9_windows_amd64.zip"
$zip = Join-Path $vendor $name
if (!(Test-Path -LiteralPath $zip)) {
    Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/caddyserver/caddy/releases/download/v2.11.9/$name" -OutFile $zip
}
$sha512 = '98753d5d42650383d00619ac70917a217141f9e92314185bf6c1b8b439cfcfdf8393da0ebb4675c8cb3b23d29a19aabe99dc5aca64fa1bfc3a1ba22509b06871'
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA512).Hash -ne $sha512) { throw "Caddy SHA512 mismatch." }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($zip, "$app/https")
Copy-Item -LiteralPath "$PSScriptRoot/Caddyfile" -Destination "$app/https"
Copy-Item -LiteralPath "$relay/SCCompanionRelay.exe","$relay/SCCompanionRelay.staticwebassets.endpoints.json" -Destination "$app/relay"
foreach ($item in @('assets','static','index.html')) {
    Copy-Item -LiteralPath "$h5/$item" -Destination "$app/relay/wwwroot/companion/$item" -Recurse
}
$bundle = Join-Path $batch 'bundle.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($app, $bundle, [IO.Compression.CompressionLevel]::Fastest, $false)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$setup = Join-Path $outputDir 'SC-Companion-HTTPS-Setup.exe'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /utf8output "/out:$setup" "/win32manifest:$PSScriptRoot\setup.manifest" "/resource:$bundle,bundle" /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.ServiceProcess.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "$PSScriptRoot\Services.cs" "$PSScriptRoot\Setup.cs"
if ($LASTEXITCODE) { throw "Setup compilation failed." }
Write-Host $setup
Write-Host (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
