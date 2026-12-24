# Rehearse the inverse move in an empty directory only. Never switch the operator's bin.
[CmdletBinding()]
param([string]$Backup="$env:LOCALAPPDATA\EveOS\Backups\A2-05-468ec4cc",
      [string]$Baseline="$env:LOCALAPPDATA\EveOS\Backups\A2-06-before-reflexes")
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$stage=Join-Path ([IO.Path]::GetTempPath()) ('EveOS rollback '+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stage)
"Scratch: $stage"
$old=@{}
$moves=Import-Csv "$PSScriptRoot\a2-05\moves.csv"
foreach($m in $moves){$old[$m.After]=$m.Before}
$changed=Get-Content "$PSScriptRoot\a2-05\updated.txt"
$copied=0
foreach($line in (Get-Content "$PSScriptRoot\a2-06\inputs.sha256")){
    if($line -notmatch '^([0-9A-F]{64})  (.+)$'){throw 'Manifest'}
    $hash=$Matches[1]
    $file=$Matches[2]
    $source=Join-Path $root $file
    if($old.ContainsKey($file) -or $file -in $changed){
        if($old.ContainsKey($file)){$file=$old[$file]}
        $source=Join-Path $Backup $file
        $copied++
    } elseif(!(Test-Path -LiteralPath $source) -or (Get-FileHash -LiteralPath $source).Hash -ne $hash){
        $source=Join-Path $Baseline $file
        if((Get-FileHash -LiteralPath $source).Hash -ne $hash){throw "Baseline file drift: $file"}
    }
    $dest=[IO.Path]::GetFullPath((Join-Path $stage $file))
    if(!$dest.StartsWith($stage+'\',[StringComparison]::OrdinalIgnoreCase)){throw $file}
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
    Copy-Item -LiteralPath $source -Destination $dest
}
# Shared partial classes lived alongside the pre-A2-05 Flight sources.
foreach($m in $moves){
    if($m.Before -like 'pilot-control\*' -and !(Test-Path -LiteralPath "$stage\$($m.Before)")){
        $dest=Join-Path $stage $m.Before
        if(!$dest.StartsWith($stage+'\') -or $m.Before.Contains('..')){throw $dest}
        Copy-Item -LiteralPath (Join-Path $Backup $m.Before) -Destination $dest
        $copied++
    }
}
Push-Location $stage
try {
    & .\Run-Flight.cmd --permissions
    if($LASTEXITCODE){throw 'Restored Flight failed'}
    & .\bin\EveOS.Flight.exe --prompts | Out-Null
    if($LASTEXITCODE){throw 'Restored prompts failed'}
    & .\build-command.cmd
    if($LASTEXITCODE){throw 'Restored Command failed'}
    & .\build-pilot.cmd
    if($LASTEXITCODE){throw 'Restored CLI failed'}
    "PASS rollback in isolation, $copied backup files, Flight, prompts, Command, direct CLI"
} finally {Pop-Location}
