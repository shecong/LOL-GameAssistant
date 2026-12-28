#requires -Version 7.0
# Build the standalone Gitee asset locally. Never publish or replace an existing release.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot

function Read-PenguSource([string]$Path) {
    $file = Get-Item -LiteralPath $Path
    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or !$file.Length) {
        throw "Expected a non-empty regular file: $Path"
    }
    return ,([IO.File]::ReadAllBytes($file.FullName))
}

# Keep the release independent of development dependencies, local settings and loader files.
$files = [ordered]@{
    'index.js'  = Read-PenguSource (Join-Path $PSScriptRoot 'index.js')
    'README.md' = Read-PenguSource (Join-Path $PSScriptRoot 'README.md')
    'pengu.yml' = Read-PenguSource (Join-Path $PSScriptRoot 'pengu.yml')
    'LICENSE'   = Read-PenguSource (Join-Path $repository 'LICENSE.txt')
}
$manifest = [Text.Encoding]::UTF8.GetString($files['pengu.yml']).TrimStart([char]0xFEFF)
function Get-PenguField([string]$Key) {
    $lines = @($manifest -split '\r?\n' | Where-Object { $_ -cmatch "^${Key}:" })
    if ($lines.Count -ne 1) { throw "Expected exactly one top-level $Key in pengu.yml." }
    return $lines[0].Substring($Key.Length + 1).Trim()
}
$id = Get-PenguField 'id'
$version = Get-PenguField 'version'
if ($id -cne 'lol-game-assistant-visuals' -or $version -cnotmatch '^[0-9]+\.[0-9]+\.[0-9]+$' -or
    ([version]$version).ToString() -cne $version) {
    throw 'Invalid plugin ID or version in pengu.yml. Expected lol-game-assistant-visuals and a three-part version.'
}
$scriptText = [Text.Encoding]::UTF8.GetString($files['index.js'])
$jsVersions = [regex]::Matches($scriptText, '(?m)^const\s+VERSION\s*=\s*([''"])([^''"]+)\1\s*;')
if ($jsVersions.Count -ne 1 -or $jsVersions[0].Groups[2].Value -cne $version) {
    throw 'index.js VERSION must match pengu.yml.'
}

$output = $repository
foreach ($part in '.artifacts', 'pengu-release') {
    $output = Join-Path $output $part
    $directory = [IO.Directory]::CreateDirectory($output)
    if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing linked output: $output" }
}
$release = Join-Path $output "visuals-v$version"
if (Test-Path -LiteralPath $release) { throw "Release already exists. Archive it or bump the plugin version: $release" }

# Commit the ZIP and its checksum together without replacing any prior SHA256SUMS.txt.
$stage = Join-Path $output ('.staging-' + [guid]::NewGuid().ToString('N'))
$name = "$id-v$version.zip"
$archive = Join-Path $stage $name
$checksum = Join-Path $stage 'SHA256SUMS.txt'
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    $zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files.GetEnumerator()) {
            $entry = $zip.CreateEntry("$id/$($file.Key)")
            $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $stream = $entry.Open()
            try { $stream.Write($file.Value, 0, $file.Value.Length) }
            finally { $stream.Dispose() }
        }
    }
    finally { $zip.Dispose() }
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($checksum, "$hash  $name`n", [Text.Encoding]::ASCII)
    [IO.Directory]::Move($stage, $release)
}
catch {
    # Only remove files created for this invocation, never an existing release or unrelated contents.
    [IO.File]::Delete($archive)
    [IO.File]::Delete($checksum)
    [IO.Directory]::Delete($stage, $false)
    throw
}
Write-Output (Join-Path $release $name)
Write-Output (Join-Path $release 'SHA256SUMS.txt')
