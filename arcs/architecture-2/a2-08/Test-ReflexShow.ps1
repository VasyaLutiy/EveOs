# Offline. The show (#119) on the simulator, with the pixels of one local
# recording. Nothing here can reach the game: the simulator has no native input.
# -Record: folder of cmd_runners\observe recording 2026-12-27 15:29, not published.
# -Cards: folders of the shows of 2026-12-27 17:41 and 17:44. Below the card stand a
# number of the tactical grid and the icon of a working web.
# -Group: recording O, 2026-12-27 00:19, a fight with groups of up to five.
param([string]$Record='',[string[]]$Cards=@(),[string]$Group='',[string]$Blueprint='astero-show-1',[string]$Ship='astero',[string]$Only='')
$ErrorActionPreference='Stop'
$csc="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$targets=@(& "$PSScriptRoot\..\Inventory.ps1" -PassThru)
Push-Location (Join-Path $PSScriptRoot '..\..\..')
try {
    # The show and DirectPilot may open the live client to the reflex, each in its
    # own way. DirectPilot only for a blueprint and only when started with --blueprint.
    $open=@($targets | Where-Object {($_.Args -join ' ') -match 'REFLEX_SHOW'})
    if($open.Count -ne 1 -or $open[0].Entry -ne 'cmd_runners\flight\Show-Reflex.cmd'){throw "REFLEX_SHOW in: $($open.Entry)"}
    $set=@(Get-ChildItem src,tools -Recurse -Filter *.cs | Select-String -Pattern 'ShowOpen\s*=[^=]' | ForEach-Object {$_.Path | Split-Path -Leaf} | Sort-Object -Unique)
    if("$set" -ne 'BlueprintTool.cs ReflexShow.cs'){throw "ShowOpen is set in: $set"}
    $pilot=@($targets | Where-Object {($_.Args -join ' ') -match 'REFLEX_PILOT'})
    if($pilot.Count -ne 1 -or $pilot[0].Entry -ne 'cmd_runners\build\build-pilot.cmd'){throw "REFLEX_PILOT in: $($pilot.Entry)"}
    $set=@(Get-ChildItem src,tools -Recurse -Filter *.cs | Select-String -Pattern 'FightOpen\s*=[^=]' | ForEach-Object {$_.Line.Trim()})
    if("$set" -ne 'server.FightOpen=blueprint;'){throw "FightOpen is set by: $set"}
    $all=[Reflection.BindingFlags]'Instance,Static,Public,NonPublic'
    foreach($entry in 'cmd_runners\flight\Run-Flight.cmd','cmd_runners\flight\Run-Pilot.cmd'){
        $one=@($targets | Where-Object {$_.Entry -eq $entry})
        if(!$one.Count){throw "Missing $entry"}
        $exe="bin\ShowClosed-$PID-$([IO.Path]::GetFileNameWithoutExtension($entry)).exe"
        try {
            $options=@($one[0].Args | Where-Object {$_ -notmatch '^/out:'})
            & $csc "/out:$exe" @options
            if($LASTEXITCODE){throw "$entry build failed"}
            $type=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $exe).ProviderPath)).GetType('EveOS.PilotChannel')
            $gate=$type.GetProperty('ShowOpen',$all)
            if($gate.CanWrite){throw "$entry can open the live client"}
            # ldc.i4.0, ret: the getter is the constant false.
            if((($gate.GetGetMethod($true).GetMethodBody().GetILAsByteArray()) -join ' ') -ne '22 42'){throw "$entry does not answer a plain false"}
        } finally {Remove-Item -LiteralPath $exe -ErrorAction SilentlyContinue}
        "PASS $entry stays closed"
    }

    $show=$open[0].Args
    & $csc @show
    if($LASTEXITCODE){throw 'Show build failed'}
    $ErrorActionPreference='Continue'
    # Without a person at the console it refuses and has pressed nothing.
    'SHOW' | & .\bin\EveOS.ReflexShow.exe --ship docs\blueprints\astero.ship.json --blueprint docs\blueprints\astero.json 2>&1 | Out-String -OutVariable said | Out-Null
    $code=$LASTEXITCODE
    $ErrorActionPreference='Stop'
    if($code -ne 3){throw "A pipe started the show, exit $code"}
    "     exit 3: $("$said".Trim() -split "`n" | Select-Object -Last 1)"
    'PASS a pipe cannot start the show'
    # A blueprint for a group passes the check and stays on the ground.
    $many="bin\ShowGroup-$PID.json"
    try {
        $plan=[IO.File]::ReadAllText((Resolve-Path docs\blueprints\astero.json).ProviderPath)
        [IO.File]::WriteAllText("$PWD\$many",([regex]'"version"').Replace($plan,'"max_enemies": 3, "version"',1))
        $ErrorActionPreference='Continue'
        'SHOW' | & .\bin\EveOS.ReflexShow.exe --ship docs\blueprints\astero.ship.json --blueprint $many 2>&1 | Out-String -OutVariable said | Out-Null
        $code=$LASTEXITCODE
        $ErrorActionPreference='Stop'
        if($code -ne 3 -or "$said" -notmatch 'max_enemies'){throw "A group blueprint was not refused, exit $code"}
    } finally {Remove-Item -LiteralPath $many -ErrorAction SilentlyContinue}
    'PASS a blueprint for a group stays on the bench'
    # The same for an ambush (#141): only the pilot's tool may lock anybody.
    $trap="bin\ShowAmbush-$PID.json"
    try {
        [IO.File]::WriteAllText("$PWD\$trap",([regex]'"version"').Replace($plan,'"ambush": {"within_m": 9000, "why": "test"}, "version"',1))
        $ErrorActionPreference='Continue'
        'SHOW' | & .\bin\EveOS.ReflexShow.exe --ship docs\blueprints\astero.ship.json --blueprint $trap 2>&1 | Out-String -OutVariable said | Out-Null
        $code=$LASTEXITCODE
        $ErrorActionPreference='Stop'
        if($code -ne 3 -or "$said" -notmatch 'ambush'){throw "An ambush was not refused, exit $code"}
    } finally {Remove-Item -LiteralPath $trap -ErrorAction SilentlyContinue}
    'PASS a blueprint for an ambush stays on the bench'

    if(!$Record){'SKIP the flight on the simulator: give -Record';return}
    $test=$show | Where-Object {$_ -notmatch '^/(main|out):'}
    & $csc /define:AUTHORITY_TESTS,DIRECT_GUARD_TESTS /main:EveOS.ReflexShowTests /out:bin\ReflexShowTests.exe @test "$PSScriptRoot\ShowClient.cs" "$PSScriptRoot\ReflexShowTests.cs"
    if($LASTEXITCODE){throw 'Test build failed'}
    & .\bin\ReflexShowTests.exe (Resolve-Path $Record).ProviderPath ".local\blueprints\$Blueprint.json" ".local\ships\$Ship.json" $(if($Cards.Count){(Resolve-Path $Cards).ProviderPath -join '|'}else{'-'}) $(if($Only){$Only}else{'-'}) $(if($Group){(Resolve-Path $Group).ProviderPath}else{'-'})
    if($LASTEXITCODE){throw 'Reflex show tests failed'}
} finally {Pop-Location}
