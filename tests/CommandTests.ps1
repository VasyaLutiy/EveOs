$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$OutputEncoding=[Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding=$OutputEncoding
function Assert-CommandResult($ok,$label){
    if(!$ok){throw "FAIL $label"}
    Write-Output "PASS $label"
}
function Invoke-CommandDemo($request) {
    $reply=$request | ConvertTo-Json -Depth 6 -Compress | .\bin\EveOS.Command.exe --demo --json
    if(!$reply) {throw "Empty reply"}
    if($reply -match 'command_offline_or_busy|transport_failed|timeout_check_status|command_access_denied'){
        throw "Transport failure on $($request.action) $reply"
    }
    if($reply -match 'data:image|image_url|never_forward|offline-test-no-credential'){throw 'unexpected content'}
    return ($reply | ConvertFrom-Json)
}
function Wait-CommandDemo($state) {
    for($i=0;$i -lt 16;$i++){
        $s=Invoke-CommandDemo @{action='status'}
        if(($state -eq 'ready' -and $s.ready) -or ($state -eq 'report' -and $s.active.latest)){return $s}
        Start-Sleep -Milliseconds 90
    }
    throw "Timeout $state"
}
& .\cmd_runners\build\build-command.cmd
if($LASTEXITCODE){throw 'client build'}
'exit' | .\cmd_runners\flight\Run-Senior.cmd --command-demo
if($LASTEXITCODE){throw 'fixture build'}
$info=[Diagnostics.ProcessStartInfo]::new((Resolve-Path 'bin\EveOS.CommandDemo.exe').Path,'--command-demo')
$info.UseShellExecute=$false
$info.CreateNoWindow=$true
$info.RedirectStandardInput=$true
$info.RedirectStandardOutput=$true
$proc=[Diagnostics.Process]::Start($info)
try {
    if($proc.StandardOutput.ReadLine() -ne 'Command simulation ready'){throw 'demo not ready'}
    $s=Wait-CommandDemo 'ready'
    Assert-CommandResult ($s.mode -eq 'simulation' -and $s.skills -contains 'eve-flight') 'simulator, no live channel'
    $a=@{action='dispatch';epoch=$s.epoch;id='one';order='Осмотри учебную панель';skills=@('eve-not-a-real-skill')}
    Assert-CommandResult ((Invoke-CommandDemo $a).error -eq 'invalid_skills') 'unavailable skill denied'
    $a.skills=@('eve-flight')
    Assert-CommandResult ((Invoke-CommandDemo $a).status -eq 'accepted') 'first order'
    $r=Wait-CommandDemo 'report'
    Assert-CommandResult ($r.active.latest.summary -like '*Панель*' -and $r.active.latest.frame -eq 1 -and
        $r.active.latest.ageSeconds -ge 0 -and !$r.ready) 'UTF-8 report with frame and age'
    Assert-CommandResult ((Invoke-CommandDemo $a).error -eq 'duplicate_order') 'no replay'
    $a.id='two'
    Assert-CommandResult ((Invoke-CommandDemo $a).error -eq 'not_ready') 'no parallel pilot'
    Assert-CommandResult ((Invoke-CommandDemo @{action='debrief';id='one'}).error -eq 'still_running') 'no premature completion'
    Assert-CommandResult ((Invoke-CommandDemo @{action='steer';id='one';hintId='h1';text='Сверь панель ещё раз'}).status -eq 'queued') 'hint queued'
    $next=Wait-CommandDemo 'ready'
    $d=(Invoke-CommandDemo @{action='debrief';id='one'}).mission
    Assert-CommandResult ($d.status -eq 'done' -and $d.reports.Count -eq 2 -and $d.tokens.totalTokens -eq 108 -and $d.images -eq 3 -and $d.toolCalls -eq 4 -and $d.hintsAcknowledged -eq 1) 'debrief, history and synthetic usage'
    Assert-CommandResult ((Invoke-CommandDemo $a).error -eq 'stale_epoch') 'expired dispatch rejected'
    $a.epoch=$next.epoch
    Assert-CommandResult ((Invoke-CommandDemo $a).status -eq 'accepted') 'new pilot'
    $null=Wait-CommandDemo 'report'
    Assert-CommandResult ((Invoke-CommandDemo @{action='interrupt';id='one'}).error -eq 'inactive_order') 'old stop rejected'
    Assert-CommandResult ((Invoke-CommandDemo @{action='steer';id='one';hintId='h2';text='Проверь'}).error -eq 'inactive_order') 'old hint rejected'
    Assert-CommandResult ((Invoke-CommandDemo @{action='interrupt';id='two'}).control -eq 'Paused') 'input revoked'
    $next=Wait-CommandDemo 'ready'
    Assert-CommandResult ((Invoke-CommandDemo @{action='debrief';id='two'}).mission.status -eq 'interrupted') 'no false success after stop'
    $a.id='three'
    $a.epoch=$next.epoch
    Assert-CommandResult ((Invoke-CommandDemo $a).status -eq 'accepted') 'fresh order after interrupt'
    $null=Wait-CommandDemo 'report'
    Assert-CommandResult ((Invoke-CommandDemo @{action='interrupt';id='three'}).control -eq 'Paused') 'third pilot released'
    $null=Wait-CommandDemo 'ready'
    $lines=@('{"id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}','{"id":2,"method":"tools/list"}','{"id":3,"method":"tools/call","params":{"name":"reports","arguments":{"id":"one"}}}') | .\bin\EveOS.Command.exe --demo --mcp
    $result=($lines[2] | ConvertFrom-Json).result.content[0].text | ConvertFrom-Json
    Assert-CommandResult (($lines[1] | ConvertFrom-Json).result.tools.Count -eq 6 -and $result.mission.reports.Count -eq 2) 'MCP stdio, six tools, previous reports'
} finally {
    $proc.StandardInput.Close()
    if(!$proc.WaitForExit(6000)){throw 'demo did not exit'}
    if($proc.ExitCode){throw "demo failure $($proc.ExitCode)"}
    $proc.Dispose()
}
