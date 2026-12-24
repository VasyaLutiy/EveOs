@echo off
setlocal
for %%I in ("%~dp0..\..") do set "PROJECT=%%~fI"
set "CLI=%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe"
set "SESSION="
for /f "delims=" %%S in ('powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0..\..\tools\Read-Session.ps1" pilot') do set "SESSION=%%S"
if not defined SESSION exit /b 2
set "ROOT=%USERPROFILE%"
set "EVEOS=%PROJECT%\bin\hover-0.1.3\EveOS.Hover.exe"
set "MCP_CMD=mcp_servers.eveos_hover.command='%EVEOS%'"
set "MCP_ARGS=mcp_servers.eveos_hover.args=['--hover']"
if not exist "%EVEOS%" (
    echo Run cmd_runners\build\build-hover.cmd from the EveOS folder first.
    goto failed
)
echo Codex session %SESSION%
echo MCP eveos_hover - real EVE window, one hover per source frame. No clicks, wheel or keyboard.
if /i "%~1"=="check" goto check
if /i "%~1"=="test" goto test
"%CLI%" resume --cd "%ROOT%" -c "%MCP_CMD%" -c "%MCP_ARGS%" "%SESSION%"
if errorlevel 1 goto failed
exit /b 0
:test
if not exist "%PROJECT%\HOVER-TEST.md" goto failed
set "TASK=Run the station test from %PROJECT%\HOVER-TEST.md once. Use only eveos_hover after reading the file. Inspect the source screenshot, hover once on one safe visible Neocom icon in the hangar, read the tooltip from the returned image. No clicks, other input or retries. Report in Russian."
if /i "%~2"=="check" (
    "%CLI%" resume --cd "%ROOT%" -c "%MCP_CMD%" -c "%MCP_ARGS%" "%SESSION%" "%TASK%" --help >nul
    if errorlevel 1 exit /b 1
    goto check
)
echo.
echo This test sends EVE window crops to Astra Light and moves the REAL cursor once.
echo Leave the cursor in the center of the hangar. Press Y here, then Alt+Tab to EVE.
echo Hold Esc to stop the server. Press N to cancel without starting Codex.
choice /C YN /N /M "Start one Neocom hover test? [Y/N] "
if errorlevel 3 exit /b 1
if errorlevel 2 exit /b 0
if not errorlevel 1 exit /b 1
"%CLI%" resume --cd "%ROOT%" -c "%MCP_CMD%" -c "%MCP_ARGS%" "%SESSION%" "%TASK%"
if errorlevel 1 goto failed
exit /b 0
:check
"%CLI%" resume --cd "%ROOT%" -c "%MCP_CMD%" -c "%MCP_ARGS%" "%SESSION%" --help >nul
if errorlevel 1 exit /b 1
"%CLI%" -c "%MCP_CMD%" -c "%MCP_ARGS%" mcp get eveos_hover
exit /b %ERRORLEVEL%
:failed
echo Failed to resume this session. No new chat was requested.
if /i not "%~1"=="check" pause
exit /b 1
