@echo off
setlocal
for %%I in ("%~dp0..\..") do set "PROJECT=%%~fI"
set "CLI=%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe"
set "SESSION="
for /f "delims=" %%S in ('powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0..\..\tools\Read-Session.ps1" pilot') do set "SESSION=%%S"
if not defined SESSION exit /b 2
set "ROOT=%USERPROFILE%"
set "EVEOS=%PROJECT%\bin\pointer-0.1.2\EveOS.Pointer.exe"
set "MCP_CMD=mcp_servers.eveos_pointer.command='%EVEOS%'"
set "MCP_ARGS=mcp_servers.eveos_pointer.args=['--pointer']"
if not exist "%EVEOS%" (
    echo Run cmd_runners\build\build-pointer.cmd from the EveOS folder first.
    goto failed
)
echo Codex session %SESSION%
echo MCP eveos_pointer - real EVE window, cursor movement only. No clicks, wheel or keyboard.
if /i "%~1"=="check" goto check
if /i "%~1"=="test" goto test
"%CLI%" resume --cd "%ROOT%" -c "%MCP_CMD%" -c "%MCP_ARGS%" "%SESSION%"
if errorlevel 1 goto failed
exit /b 0
:test
if not exist "%PROJECT%\POINTER-TEST.md" goto failed
set "TASK=Run the station test from %PROJECT%\POINTER-TEST.md once. Use only eveos_pointer after reading the file. One move 80 client pixels right, no other input, no screenshot or retries. Report in Russian."
if /i "%~2"=="check" (
    "%CLI%" resume --cd "%ROOT%" -c "%MCP_CMD%" -c "%MCP_ARGS%" "%SESSION%" "%TASK%" --help >nul
    if errorlevel 1 exit /b 1
    goto check
)
echo.
echo The test moves your REAL mouse cursor 80 pixels right in the EVE hangar.
echo Put it near the center, release all buttons, press Y and Alt+Tab to EVE.
echo Hold Esc to stop the server. Press N to cancel without starting Codex.
choice /C YN /N /M "Start one cursor test? [Y/N] "
if errorlevel 2 exit /b 0
if not errorlevel 1 exit /b 1
"%CLI%" resume --cd "%ROOT%" -c "%MCP_CMD%" -c "%MCP_ARGS%" "%SESSION%" "%TASK%"
if errorlevel 1 goto failed
exit /b 0
:check
"%CLI%" resume --cd "%ROOT%" -c "%MCP_CMD%" -c "%MCP_ARGS%" "%SESSION%" --help >nul
if errorlevel 1 exit /b 1
"%CLI%" -c "%MCP_CMD%" -c "%MCP_ARGS%" mcp get eveos_pointer
exit /b %ERRORLEVEL%
:failed
echo Failed to resume this session. No new chat was requested.
if /i not "%~1"=="check" pause
exit /b 1
