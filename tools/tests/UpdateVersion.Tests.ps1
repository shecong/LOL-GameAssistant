#requires -Version 7.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../publishing/UpdatePublishing.ps1')

$fixture = Join-Path ([IO.Path]::GetTempPath()) ('update-version-' + [Guid]::NewGuid().ToString('N'))
$notes = Join-Path $fixture 'build/release-notes'
New-Item -ItemType Directory -Path $notes -Force | Out-Null
function Assert-ReleaseRejected([string]$Version, [string]$Reason) {
    try { Assert-UpdateReleaseVersion -Repository $fixture -Version $Version }
    catch {
        if (!$_.Exception.Message.Contains($Reason)) { throw }
        return
    }
    throw "Unexpected release accepted: $Version"
}
try {
    $releaseNotes = Join-Path $notes '26.1230.4.txt'
    [IO.File]::WriteAllText($releaseNotes, 'fixture')
    Assert-ReleaseRejected '26.1230.3' '低于已有更新说明'
    Assert-UpdateReleaseVersion -Repository $fixture -Version '26.1230.4'
    Assert-UpdateReleaseVersion -Repository $fixture -Version '26.1230.10'
    Write-Host 'PASS: release history blocks a downgrade and permits equal pending notes and numeric increments.'

    # Use an isolated, entirely local repository. Tags point to one fixture blob, never to user history.
    & git init -q $fixture
    if ($LASTEXITCODE -ne 0) { throw 'Failed to create local fixture repository.' }
    $blob = & git -C $fixture hash-object -w -- $releaseNotes
    if ($LASTEXITCODE -ne 0) { throw 'Failed to create local fixture object.' }
    foreach ($name in 'v261121.1','v27.100.1-preview','v26.1230.9','26.1230.10') {
        & git -C $fixture update-ref "refs/tags/$name" $blob
        if ($LASTEXITCODE -ne 0) { throw "Failed to create fixture tag $name" }
    }
    Assert-ReleaseRejected '26.1230.9' '发行标签'
    Assert-ReleaseRejected '26.1230.10' '发行标签'
    Assert-UpdateReleaseVersion -Repository $fixture -Version '26.1230.11'
    Write-Host 'PASS: tagged builds must increase, with or without v. Old-format and prerelease tags are ignored.'
} finally {
    $resolved = (Resolve-Path -LiteralPath $fixture).Path
    if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath())) -or
        [IO.Path]::GetFileName($resolved) -notmatch '^update-version-[0-9a-f]{32}$') { throw 'Unexpected version fixture path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
