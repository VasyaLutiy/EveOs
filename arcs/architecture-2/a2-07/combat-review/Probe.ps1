# Compile a temporary copy of the Demo tests with an additional entry point.
param([string]$Trace=(Join-Path $env:LOCALAPPDATA 'EveOS\Logs\flight-20261223-1603\combat-tail.tsv'))
$ErrorActionPreference='Stop'
$build=@(& "$PSScriptRoot\..\..\Inventory.ps1" -PassThru | Where-Object Entry -eq 'arcs\combat-reflexes\movement\test-execution.cmd')
if($build.Count -ne 1 -or $build[0].Defines -notmatch 'CAPTURE_ONLY' -or $build[0].Defines -notmatch 'AUTHORITY_TESTS'){throw 'Demo build required'}
$options=$build[0].Args | Where-Object {$_ -notmatch '^/(main|out):' -and $_ -notlike '*CombatExecutionTests.cs'}
$originalTemp=$env:TEMP
$originalTmp=$env:TMP
$stage=Join-Path $env:TEMP ('EveOS-CombatReview-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stage)
Push-Location "$PSScriptRoot\..\..\..\.."
try {
    $env:TEMP=$stage
    $env:TMP=$stage
    $test=Get-Content -LiteralPath 'arcs\combat-reflexes\movement\CombatExecutionTests.cs' -Raw -Encoding UTF8
    if(!$test.Contains('static class CombatExecutionTests')){throw 'Demo class changed'}
    $test.Replace('static class CombatExecutionTests','static partial class CombatExecutionTests') |
        Set-Content -Encoding UTF8 -LiteralPath "$stage\Tests.cs"
    [void][IO.Directory]::CreateDirectory((Join-Path $PWD 'bin'))
    $out='bin\CombatReview-'+[guid]::NewGuid().ToString('N')+'.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /main:EveOS.CombatReview "/out:$out" @options "$stage\Tests.cs" "$PSScriptRoot\Probe.cs"
    if($LASTEXITCODE){throw 'Build failed'}
    & ".\$out" $Trace
    if($LASTEXITCODE){throw 'Probe failed'}
} finally {
    if($out -and (Test-Path -LiteralPath $out)){Remove-Item -LiteralPath $out}
    $env:TEMP=$originalTemp
    $env:TMP=$originalTmp
    Pop-Location
}
