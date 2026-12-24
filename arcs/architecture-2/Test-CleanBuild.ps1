# Production allowlist only. No service loop, model, Telegram or game input.
[CmdletBinding()]
param([switch]$PublicSource)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
& "$PSScriptRoot\Test-Boundaries.ps1"
$work=@(& "$PSScriptRoot\Inventory.ps1" -PassThru | Where-Object {
    $_.Entry -match '^(cmd_runners\\build\\build[^\\]*|cmd_runners\\flight\\Run-[^\\]+)\.cmd$' -and $_.Defines -notmatch 'FLIGHT_CHECKS'
})
$data=@(& "$PSScriptRoot\Resources.ps1" -RuntimeOnly -PassThru)
if($PublicSource) {
    # Private reference frames are never exported. Still verify the catalog and digit labels.
    $data=@($data | Where-Object { !($_.Kind -eq 'combat' -and $_.Path -match '\.(jpg|png)$') })
    'Public source build only. Combat OCR images and in-game execution are not tested.'
}
if(!$data.Count -or ($data | Where-Object Status -ne 'present')){throw 'Invalid runtime resources'}
$stage=Join-Path ([IO.Path]::GetTempPath()) ('EveOS clean '+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stage)
"Scratch: $stage"
$inputs=@($work.Sources+$work.Entry+$data.Path+@('cmd_runners\pilot\Resume-Astra-Mouse.cmd','assets\combat\manifest.csv') | Sort-Object -Unique)
$manifest=foreach($file in $inputs){
    if($file -notmatch '^(src\\|tools\\|assets\\|telemetry\\|navigator\\|pilot-control\\|pilot\\|cmd_runners\\(build|flight|pilot)\\[^\\]+\.cmd$)' -or
        $file -match '(^|\\)(\.\.|bin|obj|arcs|tests|research)\\|\.(exe|dll)$'){throw $file}
    $path=Join-Path $stage $file
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $path
    (Get-FileHash -LiteralPath $path).Hash+'  '+$file
}
$manifest | Set-Content "$stage\inputs.sha256" -Encoding ASCII
if(Test-Path "$stage\bin"){throw 'Pre-existing binaries'}
Push-Location $stage
try {
    $log=New-Object System.Collections.ArrayList
    function Invoke-Check([string]$program,[string[]]$options=@()){
        $output=& ".\$program" @options
        $code=$LASTEXITCODE
        [void]$log.Add([pscustomobject]@{Program=$program;Options=($options -join ' ');Exit=$code})
        $log | Export-Csv -NoTypeInformation -Encoding UTF8 results.csv
        $output | Add-Content -Encoding UTF8 build.log
        if($code){throw "$program exit $code $output"}
    }
    foreach($cmd in ($work.Entry | Sort-Object -Unique)){
        switch($cmd){
            'cmd_runners\flight\Run-Flight.cmd' {Invoke-Check $cmd '--permissions'}
            'cmd_runners\flight\Run-Senior.cmd' {Invoke-Check $cmd '--permissions'}
            'cmd_runners\flight\Run-Pilot.cmd' {Invoke-Check $cmd '--build-only'}
            default {
                if($cmd -notlike 'cmd_runners\build\build*.cmd'){throw $cmd}
                Invoke-Check $cmd
            }
        }
    }
    foreach($target in $work){
        if(!(Test-Path -LiteralPath $target.Output -PathType Leaf)){throw $target.Output}
    }
    Invoke-Check 'cmd_runners\flight\Run-Senior.cmd' '--build-skills'
    Invoke-Check 'bin\EveOS.Skills-1.1.0.exe' '--permissions'
    Invoke-Check 'bin\EveOS.Flight.exe' '--prompts'
    foreach($resource in ($data | Where-Object Kind -eq 'package')){
        $dest=Join-Path 'bin\navigator-1.3.0' ([IO.Path]::GetFileName($resource.Path))
        if((Get-FileHash -LiteralPath $dest).Hash -ne $resource.SHA256){throw $dest}
    }
    if(@(Get-ChildItem bin -Recurse -Filter *.exe).Count -ne $work.Count+1){throw 'Unexpected executable count'}
    "PASS $($work.Count) Framework targets + Skills, $($inputs.Count) inputs, $($data.Count) runtime resources"
} finally {Pop-Location}
