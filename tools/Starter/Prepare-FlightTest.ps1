# Engineering handoff. Resolve a reviewed PR without changing the operator's checkout.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$PullRequest,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{7,40}$')][string]$Commit,
    [string]$Root=(Join-Path $PSScriptRoot '..\..')
)
$ErrorActionPreference='Stop'
$Root=(Resolve-Path -LiteralPath $Root).Path
$git=Join-Path $env:ProgramFiles 'Git\cmd\git.exe'
if(!(Test-Path -LiteralPath $git)){$git=(Get-Command git.exe -CommandType Application).Source}
$sha=& $git -C $Root rev-parse --verify "$Commit^{commit}"
if($LASTEXITCODE -or $sha -notmatch '^[0-9a-f]{40}$'){throw 'The reviewed commit is missing locally.'}
$remoteHead=& $git -C $Root ls-remote --exit-code EveOs "refs/pull/$PullRequest/head"
if($LASTEXITCODE -or ($remoteHead -split '\s+')[0] -ne $sha){throw 'PR head differs from the reviewed commit. Nothing published.'}
$dir=Join-Path $Root '.local\flight-test'
[void][IO.Directory]::CreateDirectory($dir)
$path=Join-Path $dir 'candidate.txt'
$temp=Join-Path $dir ([guid]::NewGuid().ToString('N')+'.tmp')
[IO.File]::WriteAllText($temp,"$PullRequest $sha",[Text.Encoding]::ASCII)
if([IO.File]::Exists($path)){[IO.File]::Replace($temp,$path,(Join-Path $dir 'previous.txt'))}else{[IO.File]::Move($temp,$path)}
"Starter candidate PR #$PullRequest $sha"
