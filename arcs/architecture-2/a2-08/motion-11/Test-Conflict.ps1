# Wall-clock MCP replay with a scripted pilot. No client connection and no LLM.
$ErrorActionPreference='Stop'
$exe=Join-Path $PSScriptRoot 'bin\Motion11C.exe'
if (!(Test-Path -LiteralPath $exe)) {throw 'Run Build.ps1 first'}
$p=[Diagnostics.Process]::new()
$p.StartInfo.FileName=$exe
$p.StartInfo.Arguments='conflict'
$p.StartInfo.UseShellExecute=$false
$p.StartInfo.CreateNoWindow=$true
$p.StartInfo.RedirectStandardInput=$true
$p.StartInfo.RedirectStandardOutput=$true
$script:counter=0
function Invoke-LabRpc($method,$parameters){
    $script:counter++
    $wire=@{jsonrpc='2.0';id=$script:counter;method=$method;params=$parameters} | ConvertTo-Json -Depth 10 -Compress
    $p.StandardInput.WriteLine($wire)
    $line=$p.StandardOutput.ReadLineAsync()
    if (!$line.Wait(5000) -or !$line.Result) {throw 'Server timed out'}
    $packet=$line.Result | ConvertFrom-Json
    if ($packet.id -ne $script:counter -or $packet.error -or $packet.result.isError) {throw $line.Result}
    return $packet.result
}
function Invoke-LabTool($request){
    $r=Invoke-LabRpc 'tools/call' @{name='motion11_lab';arguments=$request}
    return ($r.content[0].text | ConvertFrom-Json)
}
$p.Start() | Out-Null
try{
    $null=Invoke-LabRpc initialize @{protocolVersion='2025-06-18';clientInfo=@{name='scripted-pilot';version='1'};capabilities=@{}}
    $p.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $s=Invoke-LabTool @{op='start';requestId='scripted-start';scenario='conflict'}
    if ($s.scenario -ne 'conflict') {throw 'MOTION-11C scenario was not accepted'}
    $run=$s.run
    Write-Output "Scripted 11C start $run"
    Start-Sleep -Seconds 14
    $view=Invoke-LabTool @{op='exchange';run=$run;after=$s.through}
    $signal=$view.events | Where-Object kind -eq 'drone.alert'
    $clear=$view.events | Where-Object kind -eq 'drone.clear'
    if (!$signal -or $clear.eventId -ne $signal.eventId -or $clear.value -ne 'confirmed' -or $view.recall -ne 'confirmed') {throw 'Missing recall or event pair'}
    Start-Sleep -Seconds 3
    $s=Invoke-LabTool @{op='exchange';run=$run;after=$view.through;decision='keep';requestId='scripted-keep'
        ifRevision=$view.revision;basedOnFrame=$view.frame;targetEpoch=$view.targetEpoch;eventId=$signal.eventId}
    if ($s.decisionStatus -ne 'queued') {throw 'Decision rejected'}
    $frame=$s.frame
    Start-Sleep -Milliseconds 31233
    $s=Invoke-LabTool @{op='exchange';run=$run;after=$s.through}
    if ($s.revision -ne 2 -or $s.latest.mode -ne 'E' -or $s.lost -ne 0 -or $s.frame -le $frame) {throw 'Continuity failed'}
    Write-Output "31.233 s pause, frames $frame -> $($s.frame)"
    while ($s.state -ne 'released'){
        Start-Sleep -Seconds 3
        $s=Invoke-LabTool @{op='exchange';run=$run;after=$s.through}
        if ($s.lost -ne 0 -or $s.run -ne $run) {throw 'Event continuity failed'}
    }
    $s.score | ConvertTo-Json
    if (!$s.score.correct -or $s.score.inputEvents -ne 0 -or $s.score.held -or $s.score.maxGapMs -gt 400){throw 'Trial failed'}
}finally{
    $p.StandardInput.Close()
    $p.WaitForExit(5000) | Out-Null
    $p.Dispose()
}
