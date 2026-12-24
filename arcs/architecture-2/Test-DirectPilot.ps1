$ErrorActionPreference='Stop'
$target=@(& "$PSScriptRoot\Inventory.ps1" -PassThru | Where-Object Entry -eq 'cmd_runners\build\build-pilot.cmd')
if($target.Count -ne 1){throw 'Pilot build missing'}
Push-Location "$PSScriptRoot\..\.."
try {
    $options=$target[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
    $exe='bin\DirectPilotTests-'+[guid]::NewGuid().ToString('N')+'.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /define:DIRECT_GUARD_TESTS /main:EveOS.DirectPilotTests "/out:$exe" @options "$PSScriptRoot\DirectPilotTests.cs"
    if($LASTEXITCODE){throw 'Compilation failed'}
    & ".\$exe"
    if($LASTEXITCODE){throw 'Demo failed'}
} finally {
    if($exe -and (Test-Path -LiteralPath $exe)){Remove-Item -LiteralPath $exe}
    Pop-Location
}
