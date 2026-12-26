# Offline only. Reuse the exact production compiler inputs with a Demo device.
param([switch]$Long,[switch]$Readiness,[string]$PanelLog,[string]$Replay54,[switch]$Step0,[switch]$Contact)
$ErrorActionPreference='Stop'
if(($Long -and $Readiness) -or ($Replay54 -and ($Long -or $Readiness))){throw 'Run -Long, -Readiness and -Replay54 separately'}
if($Contact -and ($Long -or $Readiness -or $Replay54 -or $PanelLog -or $Step0)){throw 'Run -Contact separately'}
if($Step0 -and ($Long -or $Readiness -or $Replay54 -or $PanelLog)){throw 'Run -Step0 separately'}
if($Replay54){$Replay54=(Resolve-Path -LiteralPath $Replay54).ProviderPath}
if($PanelLog){
    if(!$Readiness){throw '-PanelLog requires -Readiness'}
    $PanelLog=(Resolve-Path -LiteralPath $PanelLog).ProviderPath
}
$targets=@(& "$PSScriptRoot\..\Inventory.ps1" -PassThru)
Push-Location (Join-Path $PSScriptRoot '..\..\..')
try {
    foreach($entry in 'build-pilot.cmd','Run-Flight.cmd'){
        $target=@($targets | Where-Object { $_.Entry -like 'cmd_runners\*' -and [IO.Path]::GetFileName($_.Entry) -eq $entry })
        if($target.Count -ne 1){throw "Missing host $entry"}
        $options=$target[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
        $out="bin\Async-$($entry.Replace('.cmd','')).exe"
        $extra=@()
        if($Readiness){
            $out=$out.Replace('Async-','Readiness-')
            $extra=@('/define:COMBAT_READINESS',"$PSScriptRoot\CombatReadiness.cs")
        }
        & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /define:AUTHORITY_TESTS,DIRECT_GUARD_TESTS,ASYNC_COMBAT_TESTS /main:EveOS.AsyncCombatTests "/out:$out" @options "$PSScriptRoot\AsyncCombatTests.cs" "$PSScriptRoot\ContactManeuverTests.cs" "$PSScriptRoot\ChaseRuleTests.cs" src\Reflexes\Combat\ChaseSight.cs @extra
        if($LASTEXITCODE){throw "Compilation failed for $entry"}
        if($Replay54){& ".\$out" --replay54 $Replay54}
        elseif($Readiness -and $PanelLog){& ".\$out" $PanelLog}
        elseif($Step0){& ".\$out" --step0}
        elseif($Contact){& ".\$out" --contact}
        elseif($Long){& ".\$out" --long}
        else{& ".\$out"}
        if($LASTEXITCODE){throw "Async test failed for $entry"}
    }
} finally {Pop-Location}
