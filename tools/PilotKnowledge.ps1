# Build the EveElite project instructions from the same pilot role as Flight.
# Default is a read-only consistency check. Publishing is an explicit operation.
[CmdletBinding()]
param([switch]$Publish)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$utf8 = New-Object Text.UTF8Encoding($false,$true)
$target = Join-Path $env:USERPROFILE 'EveElite\AGENTS.md'
function Get-EveTextDigest([string]$text) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($utf8.GetBytes($text))).Replace('-','') }
    finally { $sha.Dispose() }
}
function Read-EveInstruction([string]$relative) {
    $path = Join-Path $root $relative
    $text = [IO.File]::ReadAllText($path,$utf8).Replace("`r`n","`n").Trim()
    if (!$text -or $text.Contains([char]0)) {throw "Invalid source $relative"}
    $text
}
$role = Read-EveInstruction 'pilot-control\prompts\pilot.md'
$direct = Read-EveInstruction 'pilot-control\direct.md'
$body = "# EveElite - Astra Light`n`n$role`n`n$direct`n"
$marker = '<!-- EveOS generated from pilot.md + direct.md / SHA256='
$hash = Get-EveTextDigest $body
$desired = "$marker$hash -->`n$body"
if ($utf8.GetByteCount($desired) -gt 32768) {throw 'Pilot instructions exceed the project budget'}
$old = [IO.File]::ReadAllText($target,$utf8)
if ($old -ceq $desired) {Write-Output "OK EveElite AGENTS.md $hash"; return}
if (!$Publish) {throw "EveElite AGENTS.md differs. Review the two sources and the deployed file before -Publish."}
if ($old.StartsWith($marker)) {
    $parts = $old.Split(@([char]10),2)
    if ($parts.Count -ne 2 -or $parts[0] -cne "$marker$(Get-EveTextDigest $parts[1]) -->") {
        throw 'EveElite has local edits. Merge them first.'
    }
} elseif ((Get-FileHash -LiteralPath $target).Hash -ne 'FE46268D2D77D97934014BD8555AED51E2E0EA7F1E4526D1BAED64A430306E27') {
    throw 'Unrecognized EveElite instructions. Merge them first.'
}
if ((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Unexpected link for EveElite instructions'
}
$temp = "$target.$([guid]::NewGuid().ToString('N')).tmp"
[IO.File]::WriteAllText($temp,$desired,$utf8)
if ([IO.File]::ReadAllText($target,$utf8) -cne $old) {throw 'Concurrent change. Publish cancelled.'}
$backup = "$target.$([guid]::NewGuid().ToString('N')).bak"
[IO.File]::Replace($temp,$target,$backup)
if ([IO.File]::ReadAllText($target,$utf8) -cne $desired) {throw 'Instruction verification failed'}
Write-Output "Published EveElite AGENTS.md $hash. Previous file $backup"
