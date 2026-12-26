# Host-run measurement of contact maneuvers on the live client. No pilot chat.
# Calls only observation tools and combat_reflex_async, and refuses a build
# whose reflex input is open. The operator plays, the script waits and retries.
param([string]$Kit,[ValidateRange(1,120)][int]$Minutes=30,[ValidateRange(1,16)][int]$Orders=6,
    [ValidateRange(10,5000)][int]$Frames=160,
    [ValidateRange(1,40)][int]$Shots=12,[switch]$Check)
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
    $content=(Send-Request 'tools/call' @{name=$Name;arguments=$Arguments}).content
    $script:image=$content|Where-Object type -eq 'image'|Select-Object -First 1
    $content[0].text|ConvertFrom-Json
}
# An unknown reply must stop the probe, never look like a busy mouse.
function Get-Field($Object,[string]$Name){
    if($null -eq $Object -or !$Object.PSObject.Properties[$Name]){throw "Unexpected reply, no $Name"}
    $Object.$Name
}
function Open-Server{
    if($script:server){return}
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
# Same conditions that end a run, checked before it starts. A session that lost
# focus stays paused, so the server is replaced instead of asked to focus EVE.
function Test-Ready{
    Open-Server
    $state=Invoke-Tool 'get_window'
    $w=Get-Field $state 'window'
    if((Get-Field $state 'focusPaused') -or (Get-Field $state 'controlLost')){Close-Server;return 'reconnecting'}
    if(!(Get-Field $w 'found') -or !(Get-Field $w 'active')){return 'waiting_for_game'}
    $c=Invoke-Tool 'get_cursor'
    if($c.PSObject.Properties['status'] -and $c.status -eq 'rejected'){Close-Server;return "reconnecting $($c.reason)"}
    if(!(Get-Field $c 'insideClient')){return 'cursor_outside_game'}
    if((Get-Field $c 'leftPressed') -or (Get-Field $c 'rightPressed') -or (Get-Field $c 'middlePressed')){return 'mouse_busy'}
    if((Get-Field $c 'x') -ge 1376 -and (Get-Field $c 'y') -ge 150){return 'cursor_on_overview'}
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
$runs=@();$answers=@();$npcFrames=0;$total=0;$saved=0
$until=(Get-Date).AddMinutes($Minutes)
$said=$null
function Say([string]$Text){if($Text -ne $script:said){$script:said=$Text;"$(Get-Date -Format HH:mm:ss) $Text"}}
try{
    # Enough evidence is either complete orders, or saved frames that explain why
    # there are none. The frames stay in the ignored local folder.
    while((Get-Date) -lt $until -and !($npcFrames -ge $Frames -and $answers.Count -ge $Orders) -and
        !($saved -ge $Shots -and $total -ge 100)){
        while(($why=Test-Ready) -and (Get-Date) -lt $until){Say $why;Start-Sleep -Milliseconds 300}
        if($why){break}
        $shot=Invoke-Tool 'screenshot' @{format='png'}
        if(!$shot.PSObject.Properties['frameId']){Say "screenshot $($shot.reason)";continue}
        $png=if($script:image -and $saved -lt $Shots){$script:image.data}
        $start=Invoke-Tool 'combat_reflex_async' @{op='start';requestId=[guid]::NewGuid().ToString('N');frame=$shot.frameId;
            objective='band';allowed='WE';mwd=$false;durationSec=60}
        if($start.state -ne 'accepted'){Say "start $($start.reason)";Start-Sleep 1;continue}
        if(!(Get-Field $start 'trackingOnly')){throw 'The run is not tracking only'}
        Say 'measuring'
        if($png){
            [IO.File]::WriteAllBytes((Join-Path $dir "$($start.run).png"),[Convert]::FromBase64String($png))
            $saved++;$png=$null
        }
        $last=0;$order=$null;$through=0
        do{
            Start-Sleep -Milliseconds 80
            $s=Invoke-Tool 'combat_reflex_async' @{op='exchange';run=$start.run;after=$through}
            $state=Get-Field $s 'state';$through=Get-Field $s 'through'
            if($s.latest -and $s.frameSeq -ne $last){
                $last=$s.frameSeq;$total++
                $log.WriteLine((@{run=$start.run;frame=$last;capturedMs=$s.capturedMs;latest=$s.latest;maneuver=$s.maneuver}|ConvertTo-Json -Depth 14 -Compress))
                if(@($s.latest.overview.contacts|Where-Object kind -eq 'npc').Count){$npcFrames++}
            }
            if($order -and $s.maneuver -and $s.maneuver.requestId -eq $order -and $s.maneuver.done){
                $answers+=$s.maneuver;$order=$null
                Say "order $($answers.Count) $($s.maneuver.status) $($s.maneuver.detail)"
            }
            if(!$order -and $state -eq 'running' -and $s.latest -and !$s.changePending -and $answers.Count -lt $Orders){
                $c=@($s.latest.overview.contacts|Where-Object {$_.kind -eq 'npc' -and $_.confidence -eq 'confirmed' -and
                    $_.incoming -in 'Locked','Aggressing'})|Select-Object -First 1
                if($c){
                    $order=[guid]::NewGuid().ToString('N')
                    $r=Invoke-Tool 'combat_reflex_async' @{op='exchange';run=$start.run;requestId=$order;ifRevision=$s.revision;
                        targetEpoch=1;basedOnFrame=$s.frameSeq;change=@{objective='band';allowed='WE';contactRef=$c.contactRef}}
                    if($r.state -ne 'queued'){Say "order $($r.reason)";$order=$null}
                }
            }
        }while($state -ne 'stopped')
        $done=Get-Field $s 'result'
        $runs+=@{reason=$s.reason;elapsedMs=$s.elapsedMs;samples=$s.samples;maxGapMs=$s.maxGapMs;
            effects=$done.effects;timing=$done.timing}
        Say "segment $($runs.Count) $($s.reason), frames $($s.samples)"
        if($done.PSObject.Properties['effects'] -and $done.effects -ne 0){throw 'Unexpected input effects'}
    }
}finally{
    Close-Server
    $log.Dispose()
    [IO.File]::WriteAllText((Join-Path $dir 'report.json'),(@{kit=$exe;frames=$total;npcFrames=$npcFrames;shots=$saved;runs=$runs;orders=$answers}|ConvertTo-Json -Depth 10))
}
[Media.SystemSounds]::Asterisk.Play()
"DONE frames=$total npcFrames=$npcFrames orders=$($answers.Count) shots=$saved $dir"
