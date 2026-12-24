param([ValidateRange(1,300)][int]$Seconds=60,[switch]$Check,[switch]$Pilot,[switch]$Motion)
$ErrorActionPreference='Stop'
Set-Location (Join-Path $PSScriptRoot '..\..\..\..\..')
$server=New-Object System.Diagnostics.Process
$exe=if($Motion){'bin\EveOS.HugeShadow.Motion11D.v5.1.exe'}else{'bin\EveOS.HugeShadow.Profile.exe'}
$server.StartInfo.FileName=Join-Path $pwd $exe
if($Pilot -and !$Check){throw 'Pilot capture is available through the Astra MCP client only'}
$server.StartInfo.Arguments=if($Pilot){'--pilot-capture'}else{'--capture'}
$server.StartInfo.UseShellExecute=$false
$server.StartInfo.CreateNoWindow=$true
$server.StartInfo.RedirectStandardInput=$true
$server.StartInfo.RedirectStandardOutput=$true
$server.StartInfo.StandardOutputEncoding=[Text.Encoding]::UTF8
function Invoke-ShadowRequest([int]$Id,[string]$Method,[hashtable]$Parameters) {
    $request=@{jsonrpc='2.0';id=$Id;method=$Method;params=$Parameters}
    $server.StandardInput.WriteLine(($request|ConvertTo-Json -Depth 6 -Compress))
    $line=$server.StandardOutput.ReadLine()
    if(!$line){throw 'MCP closed'}
    $reply=$line|ConvertFrom-Json
    if($reply.error){throw $reply.error.message}
    if($reply.id -ne $Id){throw 'MCP response mismatch'}
    return $reply.result
}
[void]$server.Start()
try {
    $hello=Invoke-ShadowRequest 1 'initialize' @{protocolVersion='2025-06-18';capabilities=@{};clientInfo=@{name='EveOS.ShadowRecorder';version='1'}}
    $server.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $tools=(Invoke-ShadowRequest 2 'tools/list' @{}).tools
    $expected=if($Pilot){2}else{1}
    if($hello.serverInfo.name -ne 'EveOS' -or $tools.Count -ne $expected -or $tools[0].name -ne 'combat_shadow'){throw 'Unexpected MCP server'}
    if($Check){
        $schema=$tools[0].inputSchema
        if(!$tools[0].annotations.readOnlyHint -or $schema.additionalProperties -or
            $schema.required -notcontains 'seconds' -or $schema.properties.seconds.minimum -ne 1){
            throw 'Unexpected combat_shadow contract'
        }
        if($Pilot){
            if($tools[1].name -ne 'combat_shadow_async' -or !$tools[1].annotations.readOnlyHint -or
                $tools[1].inputSchema.properties.durationSec.maximum -ne 120 -or
                $tools[1].inputSchema.properties.change){throw 'Unexpected async Shadow contract'}
            if($Motion -and $tools[1].description -notlike 'MOTION-11E-1.*'){
                throw 'Motion Shadow needs the 11E-1 build. Run huge-hud\run.ps1 -BuildMotion.'
            }
            if($schema.required -notcontains 'pid' -or $schema.properties.seconds.maximum -ne 120){
                throw 'Pilot capture requires a PID and a 120 second limit'
            }
        }elseif($schema.properties.pid -or $schema.properties.seconds.maximum -ne 300){
            throw 'Unexpected manual capture contract'
        }
        Write-Output "PASS EveOS capture MCP $($server.StartInfo.Arguments). $($tools.name -join ', ')."
        return
    }
    Write-Output "Switch to EVE within 60 s. Shadow $Seconds s, HUD 5 Hz, Overview 2 Hz. No game input. Esc or focus loss stops."
    $reply=Invoke-ShadowRequest 3 'tools/call' @{name='combat_shadow';arguments=@{seconds=$Seconds}}
    $result=$reply.content[0].text
    Write-Output $result
    if($reply.isError -or ($result|ConvertFrom-Json).inputEvents -ne 0){throw 'Shadow stopped before completing a recording'}
} finally {
    $server.StandardInput.Close()
    [void]$server.WaitForExit(3000)
    $server.Dispose()
}
