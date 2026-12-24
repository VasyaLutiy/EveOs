# Offline only. Compile with the same dependencies as CombatExecutionTests.
param([string]$Frames=(Join-Path $env:LOCALAPPDATA 'EveOS\Logs\flight-20261223-1603'),[switch]$Benchmark,[switch]$Verify)
$ErrorActionPreference='Stop'
$folder=(Resolve-Path -LiteralPath $Frames).Path
$build=@(& "$PSScriptRoot\..\..\Inventory.ps1" -PassThru | Where-Object Entry -eq 'arcs\combat-reflexes\movement\test-execution.cmd')
if($build.Count -ne 1 -or $build[0].Defines -notmatch 'CAPTURE_ONLY'){throw 'Missing capture-only test target'}
$options=$build[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
Push-Location "$PSScriptRoot\..\..\..\.."
try {
    [void][IO.Directory]::CreateDirectory((Join-Path $PWD 'bin'))
    $out='bin\OcrReplay-'+[guid]::NewGuid().ToString('N')+'.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /main:EveOS.OcrReplay "/out:$out" @options "$PSScriptRoot\Replay.cs"
    if($LASTEXITCODE){throw 'Replay build failed'}
    if($Benchmark -and $Verify){throw 'Choose one replay mode'}
    if($Benchmark){& ".\$out" $folder bench}
    elseif($Verify){& ".\$out" $folder verify}
    else{& ".\$out" $folder}
    if($LASTEXITCODE){throw 'Replay failed'}
} finally {
    if($out -and (Test-Path -LiteralPath $out)){Remove-Item -LiteralPath $out}
    Pop-Location
}
