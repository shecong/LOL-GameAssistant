#requires -Version 7.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../UpdatePublishing.ps1')
$dir = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))
try {
    function Index([string]$override) {
        New-UpdateIndexJson -Version 1.10.0 -NotesDirectory $dir.FullName -ReleaseNotesFile $override | ConvertFrom-Json
    }
    if ((Index).releaseHistory.Count -ne 0) { throw 'Expected empty index' }
    'old' | Set-Content "$dir/1.9.0.txt"
    'future' | Set-Content "$dir/1.11.0.txt"
    'ignore' | Set-Content "$dir/example.txt"
    ' ' | Set-Content "$dir/1.8.0.txt"
    if ((Index).releaseHistory[0].notes -ne "old" -or (Index).releaseHistory.Count -ne 1) { throw 'Missing historical notes' }
    'new' | Set-Content "$dir/1.10.0.txt"
    $result = Index
    if ($result.version -ne '1.10.0' -or $result.releaseNotes -ne 'new' -or
        ($result.releaseHistory.version -join ',') -ne '1.10.0,1.9.0' -or
        ($result.releaseHistory.notes -join ',') -ne 'new,old') { throw 'Wrong order or version' }
    if (((Index "$dir/example.txt").releaseHistory.notes -join ",") -ne "ignore,old") { throw 'Override lost history' }
    ('旧' * 23000) | Set-Content "$dir/1.9.0.txt"
    if (((Index).releaseHistory.notes -join ",") -ne "new") { throw 'Expected complete newest section only' }
    try { Index "$dir/1.9.0.txt"; throw 'Oversized current notes accepted' }
    catch { if ($_.Exception.Message -notmatch '64 KB') { throw } }
    'Update history tests passed'
} finally {
    Remove-Item -LiteralPath $dir.FullName -Recurse -Force
}
