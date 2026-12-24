$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$OutputEncoding=[Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding=$OutputEncoding
# Windows resolves TMP before TEMP. Keep the virtual input lease separate from other fixtures.
$sandbox=Join-Path ([IO.Path]::GetTempPath()) ('eveos-events-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $sandbox

function Assert-EventCheck($good,$label) {
    if(!$good){throw "FAIL $label"}
    Write-Output "PASS $label"
}
function Start-EventFixture($name,$arguments) {
    $info=[Diagnostics.ProcessStartInfo]::new((Resolve-Path -LiteralPath "bin\$name.exe").Path,$arguments)
    $info.UseShellExecute=$false
    $info.EnvironmentVariables["TMP"]=$sandbox
    $info.EnvironmentVariables["TEMP"]=$sandbox
    $info.CreateNoWindow=$true
    $info.RedirectStandardInput=$true
    $info.RedirectStandardOutput=$true
    $info.StandardOutputEncoding=$OutputEncoding
    return [Diagnostics.Process]::Start($info)
}
function Read-EventReply($p) {
    $line=$p.StandardOutput.ReadLineAsync()
    if(!$line.Wait(6000)){throw 'fixture timeout'}
    if(!$line.Result -or $line.Result -match 'data:image|image_url|never_forward|offline-test-no-credential'){throw 'invalid response'}
    return $line.Result | ConvertFrom-Json
}
function Read-EventCommand($request) {
    $r=$request | ConvertTo-Json -Depth 8 -Compress | .\bin\EveOS.Command.exe --demo --json
    if(!$r){throw 'empty event response'}
    return $r | ConvertFrom-Json
}
function Send-EventMcp($request) {
    $client.StandardInput.WriteLine(($request | ConvertTo-Json -Depth 9 -Compress))
}
function Start-EventWait($id,$cursor,$mission) {
    Send-EventMcp @{id=$id;method='tools/call';params=@{name='wait_events';arguments=@{
        after=$cursor;missionId=$mission;timeoutMs=20000}}}
}
function Stop-EventFixture($fixture) {
    if(!$fixture){return}
    $fixture.StandardInput.Close()
    if(!$fixture.WaitForExit(6000)){throw 'fixture hang'}
    if($fixture.ExitCode){throw "fixture failed $($fixture.ExitCode)"}
    $fixture.Dispose()
}
& .\cmd_runners\build\build-command.cmd
if($LASTEXITCODE){throw 'command build'}
$oldTmp=$env:TMP
try {
    $env:TMP=$sandbox
    & .\cmd_runners\flight\Run-Senior.cmd --event-test
} finally {$env:TMP=$oldTmp}
if($LASTEXITCODE){throw 'local tests'}
try {
    $env:TMP=$sandbox
    'exit' | .\cmd_runners\flight\Run-Senior.cmd --command-demo
} finally {$env:TMP=$oldTmp}
if($LASTEXITCODE){throw 'demo build'}
$proc=Start-EventFixture 'EveOS.CommandDemo' '--command-demo'
$client=$null
try {
    if($proc.StandardOutput.ReadLine() -ne 'Command simulation ready'){throw 'no demo'}
    $client=Start-EventFixture 'EveOS.Command' '--demo --operator-mcp'
    Send-EventMcp @{id=1;method='initialize';params=@{protocolVersion='2025-06-18'}}
    $hello=Read-EventReply $client
    Assert-EventCheck ($hello.result.serverInfo.name -eq 'eveos_operator_demo') 'operator MCP handshake'
    Send-EventMcp @{id=2;method='tools/list'}
    $names=(Read-EventReply $client).result.tools.name
    Assert-EventCheck (($names -join ',') -eq 'tell_senior,read_reply') 'operator MCP has no direct flight or telemetry access'
    foreach($name in @('wait_events','status','dispatch','operator_send')){
        Send-EventMcp @{id=3;method='tools/call';params=@{name=$name;arguments=@{}}}
        Assert-EventCheck ((Read-EventReply $client).error.code -eq -32602) "operator denies $name"
    }
    Send-EventMcp @{id=4;method='tools/call';params=@{name='tell_senior';arguments=@{id='op-04';text='Hello senior'}}}
    $r=(Read-EventReply $client).result.content[0].text | ConvertFrom-Json
    Assert-EventCheck ($r.terminal -and $r.messages[0].text -eq 'Demo: Hello senior' -and !$r.snapshot -and !$r.events) 'one message, final text only'
    Send-EventMcp @{id=5;method='tools/call';params=@{name='read_reply';arguments=@{id='op-04';after=0;timeoutMs=0}}}
    $copy=(Read-EventReply $client).result.content[0].text | ConvertFrom-Json
    Assert-EventCheck ($copy.terminal -and $copy.messages[0].text -eq $r.messages[0].text) 'reconnect by id without resend'
    $s='Second attempt' | .\bin\EveOS.Command.exe --demo --operator op-04 | ConvertFrom-Json
    Assert-EventCheck ($s.error -eq 'duplicate_message') 'dedup across MCP and CLI'
    $s='No replay' | .\bin\EveOS.Command.exe --demo --operator op-06 | ConvertFrom-Json
    Assert-EventCheck ($s.terminal -and $s.messages[0].text -eq 'Demo: No replay') 'operator CLI receives direct reply'
    $s=Read-EventCommand @{action='operator_send';id='op-07';epoch='old';text='obsolete'}
    Assert-EventCheck ($s.error -eq 'stale_epoch') 'stale operator message rejected'
    Stop-EventFixture $client
    $client=$null
    $client=Start-EventFixture 'EveOS.Command' '--demo --events-mcp'
    Send-EventMcp @{id=1;method='initialize';params=@{protocolVersion='2025-06-18'}}
    $hello=Read-EventReply $client
    Assert-EventCheck ($hello.result.serverInfo.name -eq 'eveos_events_demo') 'read-only demo MCP handshake'
    Send-EventMcp @{id=2;method='tools/list'}
    $names=(Read-EventReply $client).result.tools.name
    Assert-EventCheck (($names -join ',') -eq 'snapshot,wait_events') 'separate read-only MCP'
    Send-EventMcp @{id=3;method='tools/call';params=@{name='dispatch';arguments=@{}}}
    Assert-EventCheck ((Read-EventReply $client).error.code -eq -32602) 'control actions rejected'
    $s=Read-EventCommand @{action='snapshot'}
    $c=$s.snapshot.cursor
    Assert-EventCheck ($c.seq -eq 0 -and $c.busId) 'empty snapshot before dispatch'
    $bad=Read-EventCommand @{action='wait_events';after=$c;types=@('invalid');timeoutMs=0}
    Assert-EventCheck ($bad.error -eq 'invalid_arguments') 'unknown topic rejected'
    $idle=Read-EventCommand @{action='wait_events';after=$c;timeoutMs=80}
    Assert-EventCheck ($idle.timedOut -and $idle.events.Count -eq 0) 'timeout is not a result'
    $s=Read-EventCommand @{action='status'}
    $order=@{action='dispatch';epoch=$s.epoch;id='first';order='Observe the panel';skills=@('eve-flight')}
    $accepted=Read-EventCommand $order
    Assert-EventCheck ($accepted.ok -and $s.eventBus -and $accepted.after.busId -eq $c.busId -and $accepted.after.seq -eq $c.seq) 'dispatch supplies pre-launch cursor'
    $report=Read-EventCommand @{action='wait_events';after=$c;types=@('pilot.report');timeoutMs=2500}
    Assert-EventCheck ($report.events.Count -eq 1 -and $report.events[0].data.frame -eq 1) 'report across dispatch/wait race'
    Start-EventWait 4 $c 'first'
    Start-EventWait 5 $c 'unrelated'
    Start-Sleep -Milliseconds 200
    Send-EventMcp @{method='notifications/cancelled';params=@{requestId=5}}
    $cancel=Read-EventReply $client
    Assert-EventCheck ($cancel.id -eq 5 -and ($cancel.result.content[0].text | ConvertFrom-Json).error -eq 'cancelled') 'cancel one independent waiter'
    $h=Read-EventCommand @{action='steer';id='first';hintId='a';text='Verify'}
    $response=Read-EventReply $client
    $done=$response.result.content[0].text | ConvertFrom-Json
    Assert-EventCheck ($h.ok -and $response.id -eq 4 -and $done.events.Count -eq 1 -and $done.events[0].data.status -eq 'done' -and $done.events[0].data.summary) 'one wait through pilot completion'
    $again=Read-EventCommand @{action='wait_events';after=$done.cursor;timeoutMs=0}
    Assert-EventCheck ($again.timedOut -and $again.events.Count -eq 0) 'acknowledged result not repeated'
    $s=Read-EventCommand @{action='status'}
    $order.epoch=$s.epoch
    $order.id='second'
    Assert-EventCheck ((Read-EventCommand $order).ok) 'second isolated pilot'
    $report=Read-EventCommand @{action='wait_events';after=$done.cursor;types=@('pilot.report');timeoutMs=2500}
    Assert-EventCheck ($report.events[0].missionId -eq 'second') 'fresh pilot report'
    Start-EventWait 6 $done.cursor 'second'
    Start-EventWait 7 $done.cursor 'unrelated'
    Start-Sleep -Milliseconds 200
    # Hold a third connection open without sending a request. No command or input on it.
    $pipeName='EveOS.Command.1.sim.'+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value+'.events'
    $stalled=[IO.Pipes.NamedPipeClientStream]::new('.',$pipeName,[IO.Pipes.PipeDirection]::InOut)
    try {
        $stalled.Connect(1200)
        $clock=[Diagnostics.Stopwatch]::StartNew()
        $stop=Read-EventCommand @{action='interrupt';id='second'}
        $ms=$clock.ElapsedMilliseconds
        Assert-EventCheck ($stop.control -eq 'Paused' -and $ms -lt 3000) "interrupt with two waiters and stalled reader, CLI round trip $ms ms"
    } finally {$stalled.Dispose()}
    $ids=@()
    $pilotReply=$null
    foreach($n in 1,2){
        $reply=Read-EventReply $client
        $ids+=$reply.id
        $batch=$reply.result.content[0].text | ConvertFrom-Json
        if($reply.id -eq 6){$pilotReply=$batch}
        $events=$batch.events
        Assert-EventCheck ($events[0].type -eq 'control.revoked') "stop overrides filter $n"
    }
    Assert-EventCheck ($ids -contains 6 -and $ids -contains 7) 'independent cursors'
    # Revocation can reach both subscribers before the worker has actually exited.
    if($pilotReply.events[-1].type -ne 'mission.closed'){
        $pilotReply=Read-EventCommand @{action='wait_events';after=$pilotReply.cursor;missionId='second';types=@('mission.closed');timeoutMs=3000}
    }
    Assert-EventCheck ($pilotReply.events[-1].type -eq 'mission.closed' -and $pilotReply.events[-1].data.status -eq 'interrupted') 'worker closed after revocation'
    $s=Read-EventCommand @{action='snapshot'}
    Assert-EventCheck ($s.snapshot.closed[-1].status -eq 'interrupted' -and !$s.snapshot.missionId) 'terminal state after interrupt'
    $audit=Read-EventCommand @{action='event_log'}
    $fields='seq,type,source,priority,pilotRun,publishedUtc'
    $keys=$audit.rows[0].PSObject.Properties.Name -join ','
    Assert-EventCheck ($keys -eq $fields -and $audit.rows[-1].type -eq 'mission.closed' -and $audit.rows.Count -eq $audit.through) 'read-only metadata replay, no report payload'
    $old=Read-EventCommand @{action='wait_events';after=@{busId='old';seq=0};timeoutMs=0}
    Assert-EventCheck ($old.error -eq 'bus_changed' -and $old.snapshot.cursor.busId -eq $c.busId) 'restart requires reconciliation'
} finally {
    try{Stop-EventFixture $client}finally{Stop-EventFixture $proc}
}
$proc=Start-EventFixture 'EveOS.CommandDemo' '--command-demo-no-events'
try {
    if($proc.StandardOutput.ReadLine() -ne 'Command simulation ready'){throw 'demo unavailable'}
    $disabled=Read-EventCommand @{action='snapshot'}
    $s=Read-EventCommand @{action='status'}
    Assert-EventCheck (!$disabled.ok -and !$s.eventBus -and $s.ready -and $s.mode -eq 'simulation') 'Command available with event listeners disabled'
} finally {Stop-EventFixture $proc}
