# Offline. The tool combat_blueprint (#129) on the simulator of the show. No model.
# -Keep: a Keep at Range blueprint of a ship with an afterburner, and -KeepShip its passport.
# -Beacon, -Tooltip: two HUD crops of the fight of 2026-12-28 18:31, the caption of the
# old order and the same under the tooltip of a launcher. Both or none, not published.
# -Record: folder of cmd_runners\observe recording 2026-12-27 15:29, not published.
param([Parameter(Mandatory=$true)][string]$Record,[string]$Blueprint='astero-show-1-group',[string]$Ship='astero',[string]$Only='',
    [string]$Keep='',[string]$KeepShip='kestrel',[string]$Beacon='',[string]$Tooltip='')
$ErrorActionPreference='Stop'
$csc="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$targets=@(& "$PSScriptRoot\..\Inventory.ps1" -PassThru)
Push-Location (Join-Path $PSScriptRoot '..\..\..')
$old=$env:TEMP,$env:TMP
try {
    $pilot=@($targets | Where-Object {$_.Entry -eq 'cmd_runners\build\build-pilot.cmd'})[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
    & $csc /define:AUTHORITY_TESTS,DIRECT_GUARD_TESTS,BLUEPRINT_TESTS /main:EveOS.PilotBlueprintTests /out:bin\PilotBlueprintTests.exe @pilot "$PSScriptRoot\ShowClient.cs" "$PSScriptRoot\PilotBlueprintTests.cs"
    if($LASTEXITCODE){throw 'Test build failed'}
    # The lock file and the logs of the simulator stay apart from other tests.
    $env:TEMP=$env:TMP=(New-Item -ItemType Directory -Path (Join-Path $old[0] "pilot-blueprint-$PID")).FullName
    & .\bin\PilotBlueprintTests.exe (Resolve-Path $Record).ProviderPath ".local\blueprints\$Blueprint.json" ".local\ships\$Ship.json" $(if($Only){$Only}else{'-'}) $(if($Keep){".local\blueprints\$Keep.json"}else{'-'}) ".local\ships\$KeepShip.json" $(if($Beacon){(Resolve-Path $Beacon).ProviderPath}else{'-'}) $(if($Tooltip){(Resolve-Path $Tooltip).ProviderPath}else{'-'})
    if($LASTEXITCODE){throw 'Pilot blueprint tests failed'}
} finally {$env:TEMP,$env:TMP=$old;Pop-Location}
