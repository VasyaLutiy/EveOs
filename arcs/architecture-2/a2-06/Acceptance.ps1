[CmdletBinding()]
param(
    [ValidateSet('Preview','Send','Review')][string]$Action='Preview',
    [ValidateSet('Observe','Combat15')][string]$Scenario='Observe',
    [ValidatePattern('^a206-[a-f0-9]{32}$')][string]$Id
)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$client=Join-Path $root 'bin\EveOS.Command.exe'
$homeDir=Join-Path $env:LOCALAPPDATA 'EveOS\Senior'
$folder=Join-Path $env:LOCALAPPDATA 'EveOS\Acceptance'
$orders=@{
    Observe='[Observe] A2-06. Astero 317. Use eveos_get_window, then eveos_screenshot FULL with the client already active. Only these two tools are available. If inactive or unclear, report blocked. Describe in Russian what you see and whether the ship is stationary. Take a final FULL screenshot and report done using its frame. No further actions.'
    Combat15='[Combat15] Astero 317. One maneuver test only. Use get_window and FULL screenshot, no focus_game. If inactive, ambiguous, or not exactly one suitable Blood Herald, Blood Upholder or Blood Diviner, report blocked. Select that NPC once by left click in Overview Type, moveAway=false. Verify Selected Item, HUD and Overview on a fresh FULL screenshot. Delegate once to eveos_combat_reflex with allowed W, mwd false and that frame. No manual maneuvers, aggression, drones, modules, lock, warp or docking. No retries. After release take a fresh FULL screenshot and report the observed outcome in Russian. If unverified report uncertain.'
}
if($Action -eq 'Preview'){return $orders[$Scenario]}
$OutputEncoding=[Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding=$OutputEncoding
if($Action -eq 'Send'){
    if($Id){throw 'Never reuse an order ID.'}
    $conflicts=Get-Process -Name EveOS.DirectPilot,EveOS.Mouse,EveOS.Click,EveOS.Hover,EveOS.Pointer,EveOS -ErrorAction SilentlyContinue
    if($conflicts){
        $names=($conflicts | ForEach-Object {"$($_.ProcessName) (PID $($_.Id))"}) -join ', '
        throw "No order sent. Close competing input clients first: $names. Exit the owning application, then check again."
    }
    $state=& $client status | ConvertFrom-Json
    if(!$state.ok -or $state.mode -ne 'live' -or !$state.online -or !$state.ready -or
       $state.control -ne 'Paused' -or $state.revoked -or !$state.epoch -or 'eve-flight' -notin $state.skills){throw 'Flight is not ready.'}
    $start=Get-Content -LiteralPath "$homeDir\control.log" -Tail 1 -Encoding UTF8
    if($start -notmatch '^\S+ ([a-f0-9]{32}) '){throw 'Unknown service log.'}
    $run=$Matches[1]
    $logPath=Join-Path $homeDir "flight-$run.log"
    $offset=0
    if(Test-Path -LiteralPath $logPath){$offset=@(Get-Content -LiteralPath $logPath -Encoding UTF8).Count}
    $Id='a206-'+[guid]::NewGuid().ToString('N')
    [void][IO.Directory]::CreateDirectory($folder)
    @{id=$Id;scenario=$Scenario;run=$run;offset=$offset} | ConvertTo-Json | Set-Content "$folder\$Id.json" -Encoding UTF8
    $request=@{action='dispatch';epoch=$state.epoch;id=$Id;skills=@('eve-flight');order=$orders[$Scenario]} | ConvertTo-Json -Compress
    "ID $Id"
    "ONE LIVE ORDER: $Scenario. Switch to EVE now. 8 seconds. Ctrl+C cancels before dispatch."
    Start-Sleep -Seconds 8
    $request | & $client --json
    if($LASTEXITCODE){throw "Check status and reports $Id. Do not resend."}
    return
}
if(!$Id){throw 'Review requires -Id a206-...'}
$meta=Get-Content -LiteralPath "$folder\$Id.json" -Raw -Encoding UTF8 | ConvertFrom-Json
if($meta.id -ne $Id -or $meta.run -notmatch '^[a-f0-9]{32}$' -or $meta.scenario -notin $orders.Keys){throw 'Invalid local record'}
$reply=& $client debrief $Id | ConvertFrom-Json
if(!$reply.ok -or $reply.mission.id -ne $Id){throw "No closed mission: $($reply.error). Check status. Do not resend."}
$reply | ConvertTo-Json -Depth 16 | Set-Content "$folder\$Id.debrief.json" -Encoding UTF8
$reply.mission | Select-Object id,status,elapsedSeconds,toolCalls,images,fact | Format-List
$source=Join-Path $homeDir "flight-$($meta.run).log"
$lines=@(Get-Content -LiteralPath $source -Encoding UTF8 | Select-Object -Skip ([int]$meta.offset))
if(!$lines.Count -or $lines[0] -notmatch 'Z order pilot_mission$' -or
    @($lines -match 'Z order ').Count -ne 1){throw "Ambiguous mission. Inspect $source manually."}
$dest=Join-Path $folder "$Id.log"
$lines | Set-Content -LiteralPath $dest -Encoding UTF8
"Log: $dest"
& "$PSScriptRoot\..\Test-HandoffLog.ps1" -Scenario $meta.scenario -Path $dest
