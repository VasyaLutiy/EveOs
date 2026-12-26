# Offline. The observer must not contain any input class, whatever is added later.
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
    $watch=@($targets | Where-Object {$_.Entry -eq 'cmd_runners\observe\Watch-Chase.cmd'})
    if($watch.Count -ne 1){throw 'Missing Watch-Chase build'}
    $bad=Test-Sources $watch[0].Sources
    if($bad.Count){throw "Input code in the observer: $bad"}
    foreach($name in 'src\Input\Pointer.cs','src\Input\InputAuthority.cs','src\MCP\Session.cs','src\Reflexes\Combat\CardManeuver.cs',
        'src\Reflexes\Combat\ContactManeuver.cs','src\Reflexes\Combat\CombatExecutor.cs'){
        if(!(Test-Path $name) -or !(Test-Sources (@($watch[0].Sources)+$name)).Count){throw "The check would miss $name"}
    }
    $exe='bin\EveOS.ChaseWatch.exe'
    $options=$watch[0].Args
    & $csc @options
    if($LASTEXITCODE){throw 'Observer build failed'}
    # The compiled program: no Win32 call at all, no type that could press.
    $assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $exe).ProviderPath))
    $all=[Reflection.BindingFlags]'Instance,Static,Public,NonPublic,DeclaredOnly'
    $native=@($assembly.GetTypes() | ForEach-Object {$_.GetMethods($all)} | Where-Object {$_.Attributes -band [Reflection.MethodAttributes]::PinvokeImpl})
    $types=@($assembly.GetTypes() | Where-Object {$_.Name -match 'InputAuthority|Pointer|^Session$|PilotChannel|PressKey|Maneuver|Executor|EveWindow|^Device$|KeyBurst'})
    if($native.Count -or $types.Count){throw "Observer can reach input: $native $types"}
    "PASS chase watch: $($watch[0].Sources.Count) sources, $($assembly.GetTypes().Count) types, no input class and no native call"

    $test=$options | Where-Object {$_ -notmatch '^/(main|out):'}
    & $csc /main:EveOS.ChaseWatchTests /out:bin\ChaseWatchTests.exe @test "$PSScriptRoot\ChaseWatchTests.cs"
    if($LASTEXITCODE){throw 'Test build failed'}
    & .\bin\ChaseWatchTests.exe src\Reflexes\Combat\ChaseRule.cs
    if($LASTEXITCODE){throw 'Chase watch test failed'}
    # A wrong option must not start an observation.
    foreach($bad in @('--cruise','0'),@('--cruise','fast'),@('--module','warp'),@('--cruise')){
        $ErrorActionPreference='Continue'
        & ".\$exe" @bad 2>$null | Out-Null
        $ErrorActionPreference='Stop'
        if($LASTEXITCODE -ne 2){throw "Accepted $bad"}
    }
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
