@echo off
setlocal
for %%I in ("%~dp0..\..") do set "PROJECT=%%~fI"
cd /d "%~dp0..\.." || exit /b 1
set "CLI=%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe"
"%CLI%" --version
if errorlevel 1 (
    echo Codex CLI was not found at "%CLI%".
    pause
    exit /b 1
)
if not exist "%PROJECT%\bin\EveOS.exe" (
    echo Run cmd_runners\build\build.cmd first.
    pause
    exit /b 1
)
if /i "%~1"=="check" goto check
echo Opening Codex with the in-memory EveOS demo only. No global MCP changes.
"%CLI%" -c "mcp_servers.eveos_demo.command='%PROJECT%\bin\EveOS.exe'" -c "mcp_servers.eveos_demo.args=['--demo']" --cd .
if errorlevel 1 pause
exit /b
:check
"%CLI%" -c "mcp_servers.eveos_demo.command='%PROJECT%\bin\EveOS.exe'" -c "mcp_servers.eveos_demo.args=['--demo']" mcp get eveos_demo
exit /b %ERRORLEVEL%
