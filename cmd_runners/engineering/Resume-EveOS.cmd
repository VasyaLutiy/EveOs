@echo off
setlocal
rem Resume the existing EveOS engineering conversation, with no automatic game actions.
set "EVEOS_THREAD="
for /f "delims=" %%S in ('powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0..\..\tools\Read-Session.ps1" engineering') do set "EVEOS_THREAD=%%S"
if not defined EVEOS_THREAD exit /b 2
for %%I in ("%~dp0..\..") do set "EVEOS_ROOT=%%~fI"
call "%~dp0..\pilot\Resume-Astra-Mouse.cmd" "%~1" "%~2"
exit /b %ERRORLEVEL%
