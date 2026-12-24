@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if /i "%~1"=="errors" (
    powershell.exe -NoProfile -Command "$p=Join-Path $env:LOCALAPPDATA 'EveOS\Logs\error.log'; if(Test-Path -LiteralPath $p){Get-Content -LiteralPath $p -Encoding UTF8 -Tail 20 | ForEach-Object { ConvertFrom-Json -InputObject $_ } | Select-Object utc,tool,stage,reason,unexpectedField,inputEvents,releaseSucceeded,callId | Format-Table -AutoSize | Out-String -Width 210}else{Write-Output 'No EveOS errors recorded.'}"
    exit /b
)
if not exist "bin\EveOS.Diagnostics.exe" (
    echo Run cmd_runners\build\build-mouse.cmd from the EveOS folder first.
    exit /b 1
)
"bin\EveOS.Diagnostics.exe" %*
exit /b %ERRORLEVEL%
