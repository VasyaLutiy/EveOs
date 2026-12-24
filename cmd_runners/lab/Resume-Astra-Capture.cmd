@echo off
setlocal
for %%I in ("%~dp0..\..") do set "PROJECT=%%~fI"
set "CLI=%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe"
set "SESSION="
for /f "delims=" %%S in ('powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0..\..\tools\Read-Session.ps1" pilot') do set "SESSION=%%S"
if not defined SESSION exit /b 2
set "ROOT=%USERPROFILE%"
set "EVEOS=%PROJECT%\bin\capture-0.1.1\EveOS.Capture.exe"
set "MCP_CMD=mcp_servers.eveos_capture.command='%EVEOS%'"
set "MCP_ARGS=mcp_servers.eveos_capture.args=['--capture']"
if not exist "%EVEOS%" (
    echo Run cmd_runners\build\build-capture.cmd from the EveOS folder first.
    goto failed
)
echo Codex session %SESSION%
echo MCP eveos_capture - real EVE window, read-only. No demo or input.
if /i "%~1"=="check" goto check
"%CLI%" resume --cd "%ROOT%" -c "%MCP_CMD%" -c "%MCP_ARGS%" "%SESSION%"
if errorlevel 1 goto failed
exit /b 0
:check
"%CLI%" resume --cd "%ROOT%" -c "%MCP_CMD%" -c "%MCP_ARGS%" "%SESSION%" --help >nul
if errorlevel 1 exit /b 1
"%CLI%" -c "%MCP_CMD%" -c "%MCP_ARGS%" mcp get eveos_capture
exit /b %ERRORLEVEL%
:failed
echo Failed to resume this session. No new chat was requested.
if /i not "%~1"=="check" pause
exit /b 1
