# Offline. The tool combat_blueprint (#129) on the simulator of the show. No model.
# -Record: folder of cmd_runners\observe recording 2026-12-27 15:29, not published.
param([Parameter(Mandatory=$true)][string]$Record,[string]$Blueprint='astero-show-1-group',[string]$Ship='astero',[string]$Only='')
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
    & .\bin\PilotBlueprintTests.exe (Resolve-Path $Record).ProviderPath ".local\blueprints\$Blueprint.json" ".local\ships\$Ship.json" $Only
    if($LASTEXITCODE){throw 'Pilot blueprint tests failed'}
} finally {$env:TEMP,$env:TMP=$old;Pop-Location}
