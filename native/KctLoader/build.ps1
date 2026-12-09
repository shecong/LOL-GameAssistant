param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$relayVsWhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$relayVs = & $relayVsWhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $relayVs) { throw 'Visual Studio C++ Build Tools missing.' }
$relayVc = (Get-ChildItem -LiteralPath "$relayVs\VC\Tools\MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
$sdk = 'C:\Program Files (x86)\Windows Kits\10'
$version = (Get-ChildItem "$sdk\Include" -Directory | Where-Object { $_.Name -match '^10\.' } |
    Sort-Object { [Version]$_.Name } -Descending | Select-Object -First 1).Name
if (-not $version) { throw 'Windows SDK missing.' }
$out = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$includes = @("$relayVc\include", "$sdk\Include\$version\ucrt", "$sdk\Include\$version\um", "$sdk\Include\$version\shared") | ForEach-Object { "/I$_" }
& "$relayVc\bin\Hostx64\x64\cl.exe" /nologo /LD /O2 /MT /W4 /WX /GS /utf-8 /D_AMD64_ /D_WIN32_WINNT=0x0A00 @includes `
    "$PSScriptRoot\loader.c" "/Fo$out\loader.obj" "/Fe$out\KctLoader.dll" `
    "/link" "/MACHINE:X64" "/NXCOMPAT" "/DYNAMICBASE" "/LIBPATH:$relayVc\lib\x64" "/LIBPATH:$sdk\Lib\$version\ucrt\x64" "/LIBPATH:$sdk\Lib\$version\um\x64" `
    kernel32.lib user32.lib
if ($LASTEXITCODE -ne 0) { throw 'KctLoader build failed.' }
$runtime = Join-Path $PSScriptRoot '..\..\LOL-GameAssistant\Tools\SkinCoreHybrid'
New-Item -ItemType Directory -Path $runtime -Force | Out-Null
Copy-Item -LiteralPath "$out\KctLoader.dll" -Destination $runtime -Force
Write-Output "Built $out\KctLoader.dll and copied to $runtime"
