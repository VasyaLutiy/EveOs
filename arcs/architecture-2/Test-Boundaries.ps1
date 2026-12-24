# Read-only checks of production source sets. Does not run any executable.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$targets=@(& "$PSScriptRoot\Inventory.ps1" -PassThru)
$work=@($targets | Where-Object {
    $_.Entry -match '^(cmd_runners\\build\\build[^\\]*\.cmd|cmd_runners\\flight\\Run-[^\\]+\.cmd|src\\EveOS.csproj)$' -and
    $_.Defines -notmatch 'FLIGHT_CHECKS'
})
foreach($target in $work) {
    $bad=@($target.Sources | Where-Object {$_ -notlike 'src\*' -and $_ -notlike 'tools\*'})
    if($bad){throw "$($target.Entry) external source: $bad"}
    if($target.Sources.Count -ne @($target.Sources | Sort-Object -Unique).Count){throw "Duplicate source $($target.Entry)"}
    if($target.Defines -notmatch 'CAPTURE_ONLY' -and ($target.Sources -like 'src\Simulation\*')){
        throw "Simulation leaked into $($target.Entry)"
    }
}
$collision=@($targets | Group-Object Output | Where-Object {
    $_.Count -gt 1 -and ($_.Name -in $work.Output)
})
if($collision){throw "Shared output: $($collision.Name)"}
function Get-HostTarget([string]$entry) {
    $found=@($work | Where-Object Entry -eq $entry)
    if($found.Count -ne 1){throw "Missing or ambiguous host: $entry"}
    return $found[0]
}
$direct=Get-HostTarget 'cmd_runners\build\build-pilot.cmd'
$flight=Get-HostTarget 'cmd_runners\flight\Run-Flight.cmd'
$demo=Get-HostTarget 'cmd_runners\flight\Run-Pilot.cmd'
if($demo.Defines -notmatch 'CAPTURE_ONLY' -or $direct.Defines -notmatch 'DIRECT_PILOT' -or
   $direct.Sources -like 'src\EventBus\*' -or $direct.Sources -like 'src\Flight\Senior\*' -or
   $direct.Sources -like 'src\Flight\Command\*'){throw 'Pilot boundary'}
foreach($hostTarget in $direct,$flight){
    if($hostTarget.Defines -notmatch 'MANAGED_FLIGHT' -or $hostTarget.Defines -notmatch 'COMBAT_REFLEX'){throw 'Flight flags'}
    foreach($source in 'src\Input\InputAuthority.cs','src\Input\InputHost.cs','src\Flight\Pilot\FlightPermit.cs','src\Flight\Pilot\RolePolicy.cs'){
        if($source -notin $hostTarget.Sources){throw "No $source"}
    }
}
$shared='^src\\(Reflexes|Vision|Input|MCP|Core|Flight\\Pilot)\\'
if(Compare-Object @($direct.Sources -match $shared) @($flight.Sources -match $shared)){throw 'Pilot and Flight inputs differ'}
$command=Get-HostTarget 'cmd_runners\build\build-command.cmd'
if($command.Sources -match '^src\\(Input|MCP|EventBus|Reflexes)\\'){throw 'Command unexpectedly owns input or sensors'}
$launcher=Get-Content -Raw -LiteralPath "$root\cmd_runners\pilot\Resume-Astra-Mouse.cmd"
if(!$launcher.Contains($direct.Output) -or $launcher.Contains($demo.Output)){throw 'Wrong CLI binary'}
"PASS $($work.Count) production targets, separate outputs, shared flight authority and reflexes"
