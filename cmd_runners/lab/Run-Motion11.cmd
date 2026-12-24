@echo off
setlocal
for %%I in ("%~dp0..\..") do set "PROJECT=%%~fI"
cd /d "%~dp0..\.." || exit /b 1
set "LAB=%PROJECT%\arcs\architecture-2\a2-08\motion-11"
set "CLI=%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe"
set "SESSION="
for /f "delims=" %%S in ('powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0..\..\tools\Read-Session.ps1" pilot') do set "SESSION=%%S"
if not defined SESSION exit /b 2
set "CHECK_ONLY="
if /i "%~1"=="check" (
    set "CHECK_ONLY=1"
    shift /1
)
if not "%~2"=="" goto usage
set "LAB_ARGS=[]"
if /i "%~1"=="confirmed" set "LAB_ARGS=['confirmed']"
if /i "%~1"=="conflict" set "LAB_ARGS=['conflict']"
if not "%~1"=="" if "%LAB_ARGS%"=="[]" goto usage
"%CLI%" --version >nul
if errorlevel 1 exit /b 1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%LAB%\Build.ps1"
if errorlevel 1 exit /b 1
rem The home directory has no project MCP config. Even disabled servers require a transport.
set "SIM=%LAB%\bin\Motion11C.exe"
rem Scope unattended approval to the sole offline tool for this process.
set CONFIG=-c "mcp_servers.eveos_mouse={enabled=false,command='%SIM%',args=[]}" -c "mcp_servers.motion11={enabled=true,command='%SIM%',args=%LAB_ARGS%,enabled_tools=['motion11_lab'],tools={motion11_lab={approval_mode='approve'}}}"
echo MOTION-11 offline. No game connection. One run per server process.
if "%LAB_ARGS%"=="[]" echo Scenario: BLIND. For MOTION-11C use Run-Motion11C.cmd or request scenario=conflict at start.
if not "%LAB_ARGS%"=="[]" echo Forced scenario: %LAB_ARGS%
pushd "%USERPROFILE%" || exit /b 1
call :check
set "RESULT=%ERRORLEVEL%"
popd
if not "%RESULT%"=="0" exit /b %RESULT%
if defined CHECK_ONLY exit /b 0
"%CLI%" resume --cd "%USERPROFILE%" --sandbox read-only %CONFIG% "%SESSION%"
exit /b %ERRORLEVEL%
:check
"%CLI%" %CONFIG% mcp get eveos_mouse
if errorlevel 1 exit /b 1
"%CLI%" %CONFIG% mcp get motion11
exit /b %ERRORLEVEL%
:usage
echo Usage: Run-Motion11.cmd [check] [confirmed^|conflict]
exit /b 2
