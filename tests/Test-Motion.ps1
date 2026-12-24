param([string]$ReplayDirectory)
$ErrorActionPreference='Stop'
$target=@(& "$PSScriptRoot\..\arcs\architecture-2\Inventory.ps1" -PassThru | Where-Object Entry -eq 'cmd_runners\build\build-pilot.cmd')
if($target.Count -ne 1){throw 'Pilot build missing'}
Push-Location "$PSScriptRoot\.."
try {
    $options=$target[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
    $exe='bin\MotionTests-'+[guid]::NewGuid().ToString('N')+'.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /main:EveOS.MotionTests "/out:$exe" @options "$PSScriptRoot\MotionTests.cs"
    if($LASTEXITCODE){throw 'Motion test compilation failed'}
    & ".\$exe" $ReplayDirectory
    if($LASTEXITCODE){throw 'Motion test failed'}
} finally {
    if($exe -and (Test-Path -LiteralPath $exe)){Remove-Item -LiteralPath $exe}
    Pop-Location
}
