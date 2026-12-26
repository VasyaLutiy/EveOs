# Offline replay only. Uses the existing recording and never connects to the client.
param([Parameter(Mandatory=$true)][ValidatePattern('^\d{8}-\d{6}-\d{3}-[a-f0-9]{8}$')][string]$Id)
$ErrorActionPreference='Stop'
$recording=Join-Path $env:LOCALAPPDATA "EveOS\Logs\HUD\$Id"
$summary=Get-Content (Join-Path $recording 'summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$r=$summary.region
if($summary.id -ne $Id -or $summary.inputEvents -ne 0 -or
   $summary.clientWidth -ne 1920 -or $summary.clientHeight -ne 1008 -or $summary.dpi -ne 120 -or
   $r.x -ne 620 -or $r.y -ne 602 -or $r.width -ne 640 -or $r.height -ne 406){throw 'Unsupported recording'}
$rows=Import-Csv (Join-Path $recording 'frames.csv')
if($rows.Count -ne $summary.frames -or ($rows | Measure-Object bytes -Sum).Sum -ne $summary.bytes){throw 'Summary mismatch'}
Push-Location (Join-Path $PSScriptRoot '..\..\..\..\..\..')
try{
    New-Item -ItemType Directory -Force -Path bin\huge-hud | Out-Null
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /define:DSCAN /r:System.Drawing.dll /optimize+ /warnaserror+ /out:bin\EveOS.HugeGauges.exe "$PSScriptRoot\HugeGauges.cs" src\Reflexes\HUD\HudLocator.cs src\Reflexes\HUD\HugeArcs.cs src\Reflexes\HUD\HugeHud.cs
    if($LASTEXITCODE){throw 'Build failed'}
    $output=Join-Path $pwd "bin\huge-hud\$Id-gauges.csv"
    & .\bin\EveOS.HugeGauges.exe $recording $output "$PSScriptRoot\..\samples\G-hud.png"
    if($LASTEXITCODE){throw 'Read failed'}
    Write-Output $output
}finally{Pop-Location}
