# Offline only. Reuse the exact production compiler inputs with a Demo device.
param([switch]$Long,[string]$Replay54)
if($Replay54 -and $Long){throw 'Run -Replay54 and -Long separately'}
$ErrorActionPreference='Stop'
if($Replay54){$Replay54=(Resolve-Path -LiteralPath $Replay54).ProviderPath}
$targets=@(& "$PSScriptRoot\..\Inventory.ps1" -PassThru)
Push-Location (Join-Path $PSScriptRoot '..\..\..')
try {
    foreach($entry in 'build-pilot.cmd','Run-Flight.cmd'){
        $target=@($targets | Where-Object { $_.Entry -like 'cmd_runners\*' -and [IO.Path]::GetFileName($_.Entry) -eq $entry })
        if($target.Count -ne 1){throw "Missing host $entry"}
        $options=$target[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
        $out="bin\Async-$($entry.Replace('.cmd','')).exe"
        & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /define:AUTHORITY_TESTS,DIRECT_GUARD_TESTS,ASYNC_COMBAT_TESTS /main:EveOS.AsyncCombatTests "/out:$out" @options "$PSScriptRoot\AsyncCombatTests.cs"
        if($LASTEXITCODE){throw "Compilation failed for $entry"}
        if($Replay54){& ".\$out" --replay54 $Replay54}
        elseif($Long){& ".\$out" --long}else{& ".\$out"}
        if($LASTEXITCODE){throw "Async test failed for $entry"}
    }
} finally {Pop-Location}
