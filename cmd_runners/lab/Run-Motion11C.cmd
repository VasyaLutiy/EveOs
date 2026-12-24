@echo off
setlocal
if not "%~2"=="" goto usage
if /i "%~1"=="check" goto check
if not "%~1"=="" goto usage
call "%~dp0Run-Motion11.cmd" conflict
exit /b %ERRORLEVEL%
:check
call "%~dp0Run-Motion11.cmd" check conflict
exit /b %ERRORLEVEL%
:usage
echo Usage: Run-Motion11C.cmd [check]
exit /b 2
