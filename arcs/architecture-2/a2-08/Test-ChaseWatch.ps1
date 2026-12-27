# Offline. No observer may contain any input class, whatever is added later.
# Both of them: the chase rule and the skill that holds the distance.
# -Replay compares the live path with --chase-replay on local recordings.
param([string[]]$Replay=@(),[int]$Km=30,[int]$Cruise=0,[ValidateSet('','mwd','ab')][string]$Module='')
$ErrorActionPreference='Stop'
$Replay=@($Replay|ForEach-Object{(Resolve-Path -LiteralPath $_).ProviderPath})
$csc="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$targets=@(& "$PSScriptRoot\..\Inventory.ps1" -PassThru)
$forbidden='^src\\(Input|MCP|Flight|EventBus)\\|\\(CardManeuver|ContactManeuver|CombatExecutor|CombatMission|PveManeuver|CombatVision)\.cs$'
function Test-Sources($list){@($list | Where-Object {$_ -match $forbidden})}
Push-Location (Join-Path $PSScriptRoot '..\..\..')
try {
    foreach($name in 'src\Input\Pointer.cs','src\Input\InputAuthority.cs','src\MCP\Session.cs','src\Reflexes\Combat\CardManeuver.cs',
        'src\Reflexes\Combat\ContactManeuver.cs','src\Reflexes\Combat\CombatExecutor.cs'){
        if(!(Test-Path $name) -or !(Test-Sources @($name)).Count){throw "The check would miss $name"}
    }
    # The compiled program: no Win32 call at all, no type that could press.
    foreach($entry in 'Watch-Chase','Watch-Hold'){
        $watch=@($targets | Where-Object {$_.Entry -eq "cmd_runners\observe\$entry.cmd"})
        if($watch.Count -ne 1){throw "Missing $entry build"}
        $bad=Test-Sources $watch[0].Sources
        if($bad.Count){throw "Input code in ${entry}: $bad"}
        $options=$watch[0].Args
        & $csc @options
        if($LASTEXITCODE){throw "$entry build failed"}
        $assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $watch[0].Output).ProviderPath))
        $all=[Reflection.BindingFlags]'Instance,Static,Public,NonPublic,DeclaredOnly'
        $native=@($assembly.GetTypes() | ForEach-Object {$_.GetMethods($all)} | Where-Object {$_.Attributes -band [Reflection.MethodAttributes]::PinvokeImpl})
        $types=@($assembly.GetTypes() | Where-Object {$_.Name -match 'InputAuthority|Pointer|^Session$|PilotChannel|PressKey|Maneuver|Executor|EveWindow|^Device$|KeyBurst'})
        if($native.Count -or $types.Count){throw "$entry can reach input: $native $types"}
        "PASS ${entry}: $($watch[0].Sources.Count) sources, $($assembly.GetTypes().Count) types, no input class and no native call"

        $test=$options | Where-Object {$_ -notmatch '^/(main|out):'}
        $name=if($entry -eq 'Watch-Hold'){'HoldDistanceTests'}else{'ChaseWatchTests'}
        & $csc "/main:EveOS.$name" "/out:bin\$name.exe" @test "$PSScriptRoot\$name.cs"
        if($LASTEXITCODE){throw "$name build failed"}
        & ".\bin\$name.exe" src\Reflexes\Combat\ChaseRule.cs
        if($LASTEXITCODE){throw "$name failed"}
    }
    $exe='bin\EveOS.ChaseWatch.exe'
    # A wrong option must not start an observation.
    foreach($bad in @('--cruise','0'),@('--cruise','fast'),@('--module','warp'),@('--cruise')){
        $ErrorActionPreference='Continue'
        & ".\$exe" @bad 2>$null | Out-Null
        $ErrorActionPreference='Stop'
        if($LASTEXITCODE -ne 2){throw "Accepted $bad"}
    }
    # Nor may a passport that is missing, or a corridor no weapon reaches.
    $ship=Join-Path $env:TEMP "HoldShip-$PID.json"
    try {
        [IO.File]::WriteAllText($ship,'{"cruiseMps":290,"alignS":7,"lockRangeM":60000,"weapons":[{"name":"launcher","charge":"a","loaded":true,"main":true,"fullM":22000,"limitM":22000}]}')
        foreach($try in @(2,'--ship',$ship),@(3,'--ship','no-such-ship','--min','12','--max','20'),@(3,'--ship',$ship,'--min','20','--max','30','--check'),
            @(0,'--ship',$ship,'--min','12','--max','20','--check')){
            $rest=$try[1..9]
            $ErrorActionPreference='Continue'
            & .\bin\EveOS.HoldWatch.exe @rest 2>$null | Out-Null
            $ErrorActionPreference='Stop'
            if($LASTEXITCODE -ne $try[0]){throw "Exit $LASTEXITCODE instead of $try"}
        }
        'PASS hold watch: no passport, no corridor or one out of reach does not start an observation'
    } finally {Remove-Item -LiteralPath $ship -ErrorAction SilentlyContinue}
    if(!$Replay.Count){return}

    $pilot=@($targets | Where-Object {$_.Entry -eq 'cmd_runners\build\build-pilot.cmd'})[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
    & $csc /define:AUTHORITY_TESTS,DIRECT_GUARD_TESTS,ASYNC_COMBAT_TESTS /main:EveOS.AsyncCombatTests /out:bin\ChaseReplay.exe @pilot "$PSScriptRoot\AsyncCombatTests.cs" "$PSScriptRoot\ContactManeuverTests.cs" "$PSScriptRoot\ChaseRuleTests.cs" src\Reflexes\Combat\ChaseSight.cs
    if($LASTEXITCODE){throw 'Replay build failed'}
    $known=@();$told=@()
    if($Cruise){$known+="cruise=$Cruise";$told+='--cruise',$Cruise}
    if($Module){$known+=$Module;$told+='--module',$Module}
    foreach($dir in $Replay){
        # Every proposal with all its numbers, and every change of the reason.
        # A native program writes to stderr, which is no error here.
        $ErrorActionPreference='Continue'
        $old=@(& .\bin\ChaseReplay.exe --chase-replay $dir $Km all @known 2>$null | Where-Object {$_ -match '^[\d.]+s #\d+ ' -and $_ -notmatch '  operator: '})
        $run=@(& ".\$exe" --replay $dir --km $Km --no-frames @told 2>$null)
        $code=$LASTEXITCODE
        $ErrorActionPreference='Stop'
        if($code){throw "Live path failed on $dir"}
        $folder=$run[-1];$reason='';$frames=0;$made=0
        $new=@(foreach($line in [IO.File]::ReadLines("$folder\decisions.jsonl")){
            if($line -notmatch '^\{"type":"frame","n":(\d+)'){continue}
            $n=$Matches[1];$frames++
            if($line -notmatch '"decision":(\{(?:[^{}]|\{[^{}]*\})*\})'){throw "No decision in frame $n"}
            $json=$Matches[1];$p=$json|ConvertFrom-Json
            $head=($p.atMs/1000).ToString('0.0',[Globalization.CultureInfo]::InvariantCulture)+"s #$n "
            $now="$($p.reason) enemy=$($p.enemyRef) on=$($p.orderOn)"
            if($p.act -ne 'None'){$made++;$head+$p.act.ToUpperInvariant()+' '+$json}
            elseif($now -cne $reason){"$head  $now d=$($p.distanceM) c=$($p.closingMps)"}
            $reason=$now
        })
        $gap=@(Compare-Object $old $new -SyncWindow 0 -CaseSensitive)
        if($gap.Count){$gap | Select-Object -First 6 | Out-Host;throw "Live path differs from the replay on $dir"}
        "PASS $(Split-Path $dir -Leaf): $frames frames, $made proposals and $($new.Count-$made) changes of reason identical"
        $spent=([IO.File]::ReadLines("$folder\decisions.jsonl") | Select-Object -Last 1 | ConvertFrom-Json).decisionMs
        "     decision ms per frame: median $($spent.median), p95 $($spent.p95), max $($spent.max)"
    }
} finally {Pop-Location}
