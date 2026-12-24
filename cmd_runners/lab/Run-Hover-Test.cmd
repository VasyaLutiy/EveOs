@echo off
setlocal
if /i "%~1"=="check" (
    call "%~dp0Resume-Astra-Hover.cmd" test check
) else (
    call "%~dp0Resume-Astra-Hover.cmd" test
)
exit /b %ERRORLEVEL%
