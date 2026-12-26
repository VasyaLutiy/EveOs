# Host-run measurement of contact maneuvers on the live client. No pilot chat.
# Calls only observation tools and combat_reflex_async, and refuses a build
# whose reflex input is open. The operator plays, the script waits and retries.
param([string]$Kit,[ValidateRange(1,120)][int]$Minutes=30,[ValidateRange(1,16)][int]$Orders=6,
    [ValidateRange(10,5000)][int]$Frames=160,[switch]$Check)
$ErrorActionPreference='Stop'
if(!$Kit){$Kit=Split-Path $PSScriptRoot}
$exe=Join-Path (Resolve-Path -LiteralPath $Kit).ProviderPath 'bin\EveOS.DirectPilot.Profile.v4.exe'
if(!(Test-Path -LiteralPath $exe)){throw "Missing $exe"}
$allowedTools='get_window','get_cursor','screenshot','combat_reflex_async'
$script:server=$null
$script:id=0
function Send-Request([string]$Method,[hashtable]$Parameters){
    $script:id++
    $body=@{jsonrpc='2.0';id=$script:id;method=$Method;params=$Parameters}
    $script:server.StandardInput.WriteLine(($body|ConvertTo-Json -Depth 8 -Compress))
    $line=$script:server.StandardOutput.ReadLine()
    if(!$line){throw 'MCP closed'}
    $reply=$line|ConvertFrom-Json
    if($reply.error){throw $reply.error.message}
    if($reply.id -ne $script:id){throw 'MCP response mismatch'}
    $reply.result
}
function Invoke-Tool([string]$Name,[hashtable]$Arguments=@{}){
    if($allowedTools -notcontains $Name){throw "Tool $Name is outside this probe"}
    (Send-Request 'tools/call' @{name=$Name;arguments=$Arguments}).content[0].text|ConvertFrom-Json
}
function Open-Server{
    $p=New-Object System.Diagnostics.Process
    $p.StartInfo.FileName=$exe
    $p.StartInfo.Arguments='--mouse --fast --press --combo=Alt+C --click-modifier=Ctrl --combat --focus --panic-chord --move-away --combo=Alt+P --combo=Ctrl+D --arrows --debug'
    $p.StartInfo.WorkingDirectory=$env:TEMP
    $p.StartInfo.UseShellExecute=$false
    $p.StartInfo.CreateNoWindow=$true
    $p.StartInfo.RedirectStandardInput=$true
    $p.StartInfo.RedirectStandardOutput=$true
    $p.StartInfo.StandardOutputEncoding=[Text.Encoding]::UTF8
    [void]$p.Start()
    $script:server=$p
    [void](Send-Request 'initialize' @{protocolVersion='2025-06-18';capabilities=@{};clientInfo=@{name='EveOS.ContactProbe';version='1'}})
    $p.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $tool=(Send-Request 'tools/list' @{}).tools|Where-Object name -eq 'combat_reflex_async'
    if(!$tool -or !$tool.inputSchema.properties.change.properties.contactRef){throw 'This build has no contactRef orders'}
    if($tool.description -notlike '*input_closed means the live client accepts no reflex input yet*'){
        throw 'Reflex input is open in this build. The probe is for closed builds only'
    }
}
function Close-Server{
    if(!$script:server){return}
    try{$script:server.StandardInput.Close();[void]$script:server.WaitForExit(4000)}catch{}
    $script:server.Dispose();$script:server=$null
}
# Same conditions that end a run, checked before it starts.
function Test-Ready{
    $w=(Invoke-Tool 'get_window').window
    if(!$w.found -or !$w.active -or $w.minimized){return 'waiting_for_game'}
    $c=(Invoke-Tool 'get_cursor').cursor
    if(!$c.insideClient -or $c.leftPressed -or $c.rightPressed -or $c.middlePressed){return 'mouse_busy'}
    if($c.x -ge 1376 -and $c.y -ge 150){return 'cursor_on_overview'}
    $null
}
if($Check){
    try{Open-Server;'PASS contact probe, reflex input closed, tools '+($allowedTools -join ', ')}finally{Close-Server}
    return
}
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).ProviderPath
$dir=Join-Path $root (".local\analysis\probe-"+(Get-Date -Format yyyyMMdd-HHmmss))
[void][IO.Directory]::CreateDirectory($dir)
$log=New-Object IO.StreamWriter((Join-Path $dir 'frames.jsonl'),$false,(New-Object Text.UTF8Encoding($false)))
$runs=@();$answers=@();$npcFrames=0;$total=0
$until=(Get-Date).AddMinutes($Minutes)
$said=$null
function Say([string]$Text){if($Text -ne $script:said){$script:said=$Text;"$(Get-Date -Format HH:mm:ss) $Text"}}
try{
    while((Get-Date) -lt $until -and !($npcFrames -ge $Frames -and $answers.Count -ge $Orders)){
        try{
            Open-Server
            while(($why=Test-Ready) -and (Get-Date) -lt $until){Say $why;Start-Sleep -Milliseconds 400}
            if($why){break}
            $frame=(Invoke-Tool 'screenshot' @{format='png'}).frameId
            $start=Invoke-Tool 'combat_reflex_async' @{op='start';requestId=[guid]::NewGuid().ToString('N');frame=$frame;
                objective='band';allowed='WE';mwd=$false;durationSec=60}
            if($start.state -ne 'accepted' -or !$start.trackingOnly){Say "start $($start.reason)";Start-Sleep 1;continue}
            Say 'measuring'
            $last=0;$order=$null
            do{
                Start-Sleep -Milliseconds 80
                $s=Invoke-Tool 'combat_reflex_async' @{op='exchange';run=$start.run;after=0}
                if($s.latest -and $s.frameSeq -ne $last){
                    $last=$s.frameSeq;$total++
                    $log.WriteLine((@{run=$start.run;frame=$last;capturedMs=$s.capturedMs;latest=$s.latest;maneuver=$s.maneuver}|ConvertTo-Json -Depth 14 -Compress))
                    if(@($s.latest.overview.contacts|Where-Object kind -eq 'npc').Count){$npcFrames++}
                }
                if($order -and $s.maneuver -and $s.maneuver.requestId -eq $order -and $s.maneuver.done){
                    $answers+=$s.maneuver;$order=$null
                    Say "order $($answers.Count) $($s.maneuver.status) $($s.maneuver.detail)"
                }
                if(!$order -and $s.state -eq 'running' -and !$s.changePending -and $answers.Count -lt $Orders){
                    $c=@($s.latest.overview.contacts|Where-Object {$_.kind -eq 'npc' -and $_.confidence -eq 'confirmed' -and
                        $_.incoming -in 'Locked','Aggressing'})|Select-Object -First 1
                    if($c){
                        $order=[guid]::NewGuid().ToString('N')
                        $r=Invoke-Tool 'combat_reflex_async' @{op='exchange';run=$start.run;requestId=$order;ifRevision=$s.revision;
                            targetEpoch=1;basedOnFrame=$s.frameSeq;change=@{objective='band';allowed='WE';contactRef=$c.contactRef}}
                        if($r.state -ne 'queued'){Say "order $($r.reason)";$order=$null}
                    }
                }
            }while($s.state -ne 'stopped')
            $runs+=@{reason=$s.reason;elapsedMs=$s.elapsedMs;samples=$s.samples;maxGapMs=$s.maxGapMs;
                effects=$s.result.effects;timing=$s.result.timing}
            Say "segment $($runs.Count) $($s.reason), frames $($s.samples)"
            if($s.result -and $s.result.effects -ne 0){throw 'Unexpected input effects'}
        }finally{Close-Server}
    }
}finally{
    $log.Dispose()
    [IO.File]::WriteAllText((Join-Path $dir 'report.json'),(@{kit=$exe;frames=$total;npcFrames=$npcFrames;runs=$runs;orders=$answers}|ConvertTo-Json -Depth 10))
}
[Media.SystemSounds]::Asterisk.Play()
"DONE frames=$total npcFrames=$npcFrames orders=$($answers.Count) $dir"
