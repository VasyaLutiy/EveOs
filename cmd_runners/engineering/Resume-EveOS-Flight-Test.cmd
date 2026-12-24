@echo off
setlocal
rem Resume the flight comparison conversation with local diagnostics. No automatic game input.
set "EVEOS_THREAD="
for /f "delims=" %%S in ('powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0..\..\tools\Read-Session.ps1" flightTest') do set "EVEOS_THREAD=%%S"
if not defined EVEOS_THREAD exit /b 2
for %%I in ("%~dp0..\..") do set "EVEOS_ROOT=%%~fI"
call "%~dp0..\pilot\Resume-Astra-Mouse.cmd" --debug "%~1"
exit /b %ERRORLEVEL%
