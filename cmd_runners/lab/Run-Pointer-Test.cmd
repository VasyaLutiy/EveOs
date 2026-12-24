@echo off
setlocal
call "%~dp0Resume-Astra-Pointer.cmd" test "%~1"
exit /b %ERRORLEVEL%
