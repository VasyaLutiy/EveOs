# Offline. The ambush (#141) on the simulator of the show. No model.
# -Record: folder of cmd_runners\observe recording 2026-12-27 15:29, not published.
# -Contact: folder with the crops of the flight of 28 December, not published.
# -Capsule: two HUD pictures of a capsule (NNNN-3.png of the observer), one with the
# usual arcs, one with others. Not published. Without them tests 57-66 fail.
# -Only: numbers of tests, "1,7". All of them take about twenty minutes.
# -Replay: a recording of the observer. Only the decisions over it, nothing is pressed.
param([string]$Record,[string]$Contact,[string]$Replay,[int]$Enemies=2,[int]$WithinM=20000,
    [string]$Blueprint='astero-show-1-group',[string]$Ship='astero',[string]$Only='',[string[]]$Capsule=@(),[switch]$NoBuild)
$ErrorActionPreference='Stop'
$csc="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
Push-Location (Join-Path $PSScriptRoot '..\..\..')
$old=$env:TEMP,$env:TMP,$env:LOCALAPPDATA
try {
    if(!$NoBuild){
        $targets=@(& "$PSScriptRoot\..\Inventory.ps1" -PassThru)
        $pilot=@($targets | Where-Object {$_.Entry -eq 'cmd_runners\build\build-pilot.cmd'})[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
        & $csc /define:AUTHORITY_TESTS,DIRECT_GUARD_TESTS,BLUEPRINT_TESTS /main:EveOS.AmbushTests /out:bin\AmbushTests.exe @pilot "$PSScriptRoot\ShowClient.cs" "$PSScriptRoot\PilotBlueprintTests.cs" "$PSScriptRoot\AmbushTests.cs" "$PSScriptRoot\FirstShotTests.cs" "$PSScriptRoot\WhoseOrderTests.cs" "$PSScriptRoot\NextKeyTests.cs" "$PSScriptRoot\DutyTests.cs"
        if($LASTEXITCODE){throw 'Test build failed'}
    }
    if($Replay){
        & .\bin\AmbushTests.exe --replay (Resolve-Path $Replay).ProviderPath ".local\blueprints\$Blueprint.json" $Enemies $WithinM
        if($LASTEXITCODE){throw 'Replay failed'}
        return
    }
    if(!$Record -or !$Contact){throw 'Record and Contact are needed'}
    # The lock file and the logs of the simulator stay apart from other tests.
    $env:TEMP=$env:TMP=(New-Item -ItemType Directory -Path (Join-Path $old[0] "ambush-$PID")).FullName
    $env:LOCALAPPDATA=$env:TEMP
    & .\bin\AmbushTests.exe (Resolve-Path $Record).ProviderPath (Resolve-Path $Contact).ProviderPath ".local\blueprints\$Blueprint.json" ".local\ships\$Ship.json" $(if($Only){$Only}else{'-'}) @Capsule
    if($LASTEXITCODE){throw 'Ambush tests failed'}
} finally {
    if($env:TEMP -ne $old[0]){Remove-Item -LiteralPath $env:TEMP -Recurse -Force -ErrorAction SilentlyContinue}
    $env:TEMP,$env:TMP,$env:LOCALAPPDATA=$old;Pop-Location
}
