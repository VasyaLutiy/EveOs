$ErrorActionPreference='Stop'
$target=@(& "$PSScriptRoot\..\arcs\architecture-2\Inventory.ps1" -PassThru | Where-Object Entry -eq 'cmd_runners\build\build-pilot.cmd')
if($target.Count -ne 1){throw 'Pilot build missing'}
Push-Location "$PSScriptRoot\.."
try {
    $options=$target[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
    $exe='bin\ReactionTests-'+[guid]::NewGuid().ToString('N')+'.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /define:DIRECT_GUARD_TESTS /main:EveOS.ReactionTests "/out:$exe" @options "$PSScriptRoot\ReactionTests.cs" src\EventBus\EventBus.cs src\Flight\Senior\OperatorInbox.cs
    if($LASTEXITCODE){throw 'Reaction test compilation failed'}
    & python -B "$PSScriptRoot\reaction_demo.py" "$exe"
    if($LASTEXITCODE){throw 'Reaction test failed'}
} finally {
    if($exe -and (Test-Path -LiteralPath $exe)){Remove-Item -LiteralPath $exe}
    Pop-Location
}
