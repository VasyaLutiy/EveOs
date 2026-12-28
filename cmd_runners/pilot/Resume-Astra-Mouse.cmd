@echo off
setlocal
for %%I in ("%~dp0..\..") do set "PROJECT=%%~fI"
set "CLI=%LOCALAPPDATA%\Programs\OpenAI\Codex\bin\codex.exe"
set "SESSION="
if /i not "%~1"=="--fresh" if not defined EVEOS_THREAD for /f "delims=" %%S in ('powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0..\..\tools\Read-Session.ps1" pilot') do set "SESSION=%%S"
if /i not "%~1"=="--fresh" if not defined EVEOS_THREAD if not defined SESSION exit /b 2
set "ROOT=%USERPROFILE%"
if not defined EVEOS_THREAD set "ROOT=%USERPROFILE%\EveElite"
if defined EVEOS_THREAD set "SESSION=%EVEOS_THREAD%"
if defined EVEOS_ROOT set "ROOT=%EVEOS_ROOT%"
rem Both pilot launchers share the same MCP servers, approvals and sandbox.
set "CODEX_MODE=resume"
set "FRESH_PILOT="
set SESSION_ARG="%SESSION%"
if /i "%~1"=="--fresh" (
    if defined EVEOS_THREAD goto usage
    set "ROOT=%USERPROFILE%\EveElite"
    set "FRESH_PILOT=1"
    set "SESSION="
    set "SESSION_ARG="
    set "CODEX_MODE=--model gpt-6.3-astra -c model_reasoning_effort='low' --disable memories --disable external_agent_memory_import"
    shift /1
)
set "EVEOS=%PROJECT%\bin\mouse-0.1.38\EveOS.Mouse.exe"
set "TOOL_TIMEOUT=45"
set "REFLEX_ARG="
rem cmd expands the trial name substrings even when the IF guard is false.
set "TRIAL_NAME=persistent"
if not defined EVEOS_THREAD (
    set "TOOL_TIMEOUT=330"
    set "EVEOS=%PROJECT%\bin\EveOS.DirectPilot.Profile.v4.exe"
    if not exist "%PROJECT%\bin\EveOS.DirectPilot.Profile.v4.exe" call "%~dp0..\build\build-pilot.cmd"
)
set "MCP_CMD=mcp_servers.eveos_mouse.command='%EVEOS%'"
set "NAV=%PROJECT%\bin\navigator-1.3.0\EveOS.Navigator.exe"
set "NAV_CMD=mcp_servers.eveos_navigator.command='%NAV%'"
set "NAV_ARGS=mcp_servers.eveos_navigator.args=['astra','15']"
if defined EVEOS_THREAD set "NAV_ARGS=mcp_servers.eveos_navigator.args=['engineering','15']"
if not exist "%NAV%" call "%~dp0..\build\build-navigator.cmd"
if not exist "%NAV%" goto failed
set "DEBUG_ARG="
set "CHECK_ONLY="
rem Only the Astra Light session gets Combat. The engineering launcher supplies EVEOS_THREAD.
set "COMBAT_ARG="
if not defined EVEOS_THREAD set "COMBAT_ARG=,'--combat','--focus','--panic-chord','--move-away','--combo=Alt+P','--combo=Ctrl+D','--arrows'"
set "MISSION_ARG="
set "MISSION_NAME="
set "BLUEPRINT_ARG="
set "BLUEPRINT_TOOL="
set "SHADOW_EXE=%PROJECT%\bin\EveOS.HugeShadow.v12.exe"
set "MOTION_CHECK="
set "PLAIN_WINDOW="
if not "%~5"=="" goto usage
for %%A in ("%~1" "%~2" "%~3" "%~4") do (
    if /i "%%~A"=="--debug" (
        set "DEBUG_ARG=,'--debug'"
    ) else if /i "%%~A"=="--shadow-03" (
        if not defined FRESH_PILOT goto usage
        if defined MISSION_NAME goto usage
        set "MISSION_ARG=,'--mission=shadow-03'"
        set "MISSION_NAME=shadow-03"
    ) else if /i "%%~A"=="--motion-11d-2" (
        if not defined FRESH_PILOT goto usage
        if defined MISSION_NAME goto usage
        set "MOTION_CHECK=-Motion"
        set "MISSION_ARG=,'--mission=motion'"
        set "MISSION_NAME=motion"
    ) else if /i "%%~A"=="--blueprint" (
        rem Live input of the reflex by a blueprint, #129. Open only in the process started with this
        rem flag, new or resumed. A resume without it is closed, whatever the chat had before.
        if defined EVEOS_THREAD goto usage
        if defined MISSION_NAME goto usage
        set "BLUEPRINT_ARG=,'--blueprint'"
        set "BLUEPRINT_TOOL=combat_blueprint"
    ) else if /i "%%~A"=="--direct" (
        set "PLAIN_WINDOW=1"
    ) else if /i "%%~A"=="check" (
        set "CHECK_ONLY=1"
    ) else if not "%%~A"=="" (
        set "MATCHED="
        for %%R in (Combat15 Combat120 PvE120 Combat15+MWD Combat120+MWD PvE120+MWD) do if "%%~A"=="--reflex-%%R" (
            if defined EVEOS_THREAD goto usage
            if defined REFLEX_ARG goto usage
            set "MATCHED=1"
            set "TRIAL_NAME=%%R"
            set "REFLEX_ARG=,'--reflex=%%R'"
            set "TOOL_TIMEOUT=150"
        )
        if not defined MATCHED (
        for %%P in (--deepseek --haiku --haiku-new --haiku-light --haiku-light-new --wavespeed-astra --astra --astra-new) do (
            if /i "%%~A"=="%%P" goto proxy_disabled
        )
        goto usage
        )
    )
)
set "GRANT_ID="
if defined REFLEX_ARG for /f %%G in ('powershell.exe -NoProfile -Command "[guid]::NewGuid().ToString('N')"') do set "GRANT_ID=%%G"
if defined REFLEX_ARG if not defined GRANT_ID exit /b 1
if defined REFLEX_ARG set "REFLEX_ARG=%REFLEX_ARG%,'--grant=%GRANT_ID%'"
if defined MISSION_NAME if defined REFLEX_ARG goto usage
if defined BLUEPRINT_ARG if defined REFLEX_ARG goto usage
if defined BLUEPRINT_ARG if defined MISSION_NAME goto usage
set "MCP_ARGS=mcp_servers.eveos_mouse.args=['--mouse','--fast','--press','--combo=Alt+C','--click-modifier=Ctrl'%COMBAT_ARG%%DEBUG_ARG%%REFLEX_ARG%%MISSION_ARG%%BLUEPRINT_ARG%]"
if not exist "%EVEOS%" (
    echo Run cmd_runners\build\build-pilot.cmd or cmd_runners\build\build-mouse.cmd from the EveOS folder first.
    goto failed
)
rem Only the EveElite pilot gets this workspace policy. Leave engineering sessions alone.
if not defined EVEOS_THREAD (
    "%EVEOS%" --check-profile %MISSION_NAME%
    if errorlevel 1 exit /b 1
)
set "PILOT_SANDBOX="
if not defined EVEOS_THREAD if /i "%ROOT%"=="%USERPROFILE%\EveElite" set "PILOT_SANDBOX=--sandbox read-only"
set "SKILLS=%PROJECT%\bin\EveOS.Skills-1.1.0.exe"
set "TRAINING="
set "PILOT_APPROVALS="
if defined PILOT_SANDBOX (
    call :ensureSkills
    if errorlevel 1 goto failed
    set TRAINING=-c "mcp_servers.eveos_skills.command='%SKILLS%'" -c "mcp_servers.eveos_skills.args=['--skills-mcp']"
)
rem A plain resume inherits the pilot workspace, but keeps client approval policy.
set "APPROVE_EVEELITE="
if defined PILOT_SANDBOX if defined FRESH_PILOT set "APPROVE_EVEELITE=1"
if defined PILOT_SANDBOX if defined EVEOS_ROOT set "APPROVE_EVEELITE=1"
if defined APPROVE_EVEELITE (
    rem Only named tools in the local EveElite profile. New MCP methods require explicit review.
    for %%T in (get_window focus_game screenshot get_cursor get_keyboard move_cursor hover click drag scroll press_key shortcut type_bookmark drone dscan hacking_vision ship_telemetry combat_reflex %BLUEPRINT_TOOL%) do call :approveTool eveos_mouse %%T
    for %%T in (celestial atlas) do call :approveTool eveos_navigator %%T
    for %%T in (list_skills read_skill create_skill update_skill) do call :approveTool eveos_skills %%T
    echo EveElite pilot - read-only shell. Mouse, Atlas, Celestial and skill editor pre-approved.
)
rem Passive sidecar for a fresh debug pilot only. No access from trials or engineering sessions.
set "SHADOW_CONFIG="
if defined MOTION_CHECK (
    if not defined DEBUG_ARG goto usage
    if not exist "%SHADOW_EXE%" (
        echo Missing Motion 11D Shadow. Run huge-hud\run.ps1 -BuildMotion first. 1>&2
        exit /b 1
    )
    echo MOTION-11E-1 Huge - passive only, no W/E.
)
if defined FRESH_PILOT if defined PILOT_SANDBOX if defined DEBUG_ARG if not defined REFLEX_ARG (
    if exist "%SHADOW_EXE%" (
        set SHADOW_CONFIG=-c "mcp_servers.eveos_shadow.command='%SHADOW_EXE%'" -c "mcp_servers.eveos_shadow.args=['--pilot-capture']" -c "mcp_servers.eveos_shadow.tool_timeout_sec=150"
        echo EveOS Combat Shadow v12 - separate async observations on the same PID, no ship control.
    ) else (
        echo Combat Shadow unavailable. See COMBAT-SHADOW.md for the offline build.
        if defined CHECK_ONLY exit /b 1
    )
)
set MCP_CONFIG=-c "%MCP_CMD%" -c "%MCP_ARGS%" -c "%NAV_CMD%" -c "%NAV_ARGS%" -c "mcp_servers.eveos_mouse.tool_timeout_sec=%TOOL_TIMEOUT%" %TRAINING% %PILOT_APPROVALS% %SHADOW_CONFIG%
if defined SESSION echo Codex session %SESSION%
if not defined SESSION echo New Astra Light session - no resume, no memories. EveOS skills available on demand.
echo MCP eveos_mouse - fast mode, real mouse movement, clicks, drag and wheel. Keyboard state, timed F12, Alt+C and Ctrl+left click enabled.
if defined COMBAT_ARG echo Combat shortcuts enabled for Astra Light. Verify bindings in the EVE client before use.
if defined REFLEX_ARG if "%TRIAL_NAME:~0,3%"=="PvE" echo %TRIAL_NAME% - group Blood NPC only. Single-target band requires Combat120 or ordinary launch.
if defined REFLEX_ARG if "%TRIAL_NAME:~0,6%"=="Combat" echo %TRIAL_NAME% - single named Blood NPC only. Supports band.
if defined BLUEPRINT_ARG echo FIGHT WITH THE REFLEX - combat_blueprint is open until this window closes. Moving the mouse takes the ship back.
if defined COMBAT_ARG echo EMERGENCY STOP: Ctrl+Shift+F12. Esc only cancels current input.
if defined COMBAT_ARG echo focus_game available on request. No automatic focus at startup.
if defined DEBUG_ARG echo Local diagnostics enabled in "%LOCALAPPDATA%\EveOS\Logs"
rem The window of the pilot runs through a local Codex server, so that EveOS can
rem write into her thread, #133. --direct is the launch as it was before.
set "WAKE_WINDOW="
if defined PILOT_SANDBOX if not defined PLAIN_WINDOW set "WAKE_WINDOW=1"
if defined WAKE_WINDOW echo [EveOS] messages on - the screen watcher wakes the pilot. Launch with --direct to go without.
set CODEX_ARGS=%CODEX_MODE% --cd "%ROOT%" %PILOT_SANDBOX% %MCP_CONFIG% %SESSION_ARG%
if defined CHECK_ONLY goto check
if defined WAKE_WINDOW goto window
"%CLI%" %CODEX_ARGS%
if errorlevel 1 goto failed
exit /b 0
:window
"%EVEOS%" --codex-window "%CLI%" %CODEX_ARGS%
if errorlevel 1 goto failed
exit /b 0
:proxy_disabled
echo Paid WaveSpeed proxy disabled. Use Resume-Astra-Mouse.cmd --debug for direct Codex. 1>&2
exit /b 3
:usage
echo Usage: Resume-Astra-Mouse.cmd [--fresh] [--debug] [--direct] [--blueprint or --reflex-Combat15/Combat120/PvE120 optionally +MWD] [check] 1>&2
exit /b 2
:approveTool
set PILOT_APPROVALS=%PILOT_APPROVALS% -c "mcp_servers.%~1.tools.%~2.approval_mode='approve'"
exit /b 0
:ensureSkills
rem The editor and the flight service parse the same permissions file in separate builds.
if exist "%SKILLS%" (
    "%SKILLS%" --permissions >nul 2>&1
    if not errorlevel 1 exit /b 0
)
echo Checking EveOS.Skills compatibility - rebuilding the editor.
call "%~dp0..\flight\Run-Senior.cmd" --build-skills
if errorlevel 1 exit /b 1
"%SKILLS%" --permissions >nul
exit /b %errorlevel%
:check
if defined SHADOW_CONFIG (
    "%CLI%" %MCP_CONFIG% mcp get eveos_shadow
    if errorlevel 1 exit /b 1
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%PROJECT%\arcs\architecture-2\a2-08\ar-00\huge-hud\start-shadow.ps1" -Check -Pilot %MOTION_CHECK%
    if errorlevel 1 exit /b 1
)
if defined DEBUG_ARG echo CLI: %CODEX_MODE% --cd "%ROOT%" %PILOT_SANDBOX% %SESSION_ARG%
if defined DEBUG_ARG if defined PILOT_APPROVALS echo MCP approvals:%PILOT_APPROVALS%
if defined TRAINING "%CLI%" %MCP_CONFIG% mcp get eveos_skills
if errorlevel 1 exit /b 1
"%CLI%" %CODEX_ARGS% --help >nul
if errorlevel 1 exit /b 1
if defined WAKE_WINDOW "%EVEOS%" --codex-window-check "%CLI%" %CODEX_ARGS%
if errorlevel 1 exit /b 1
"%CLI%" %MCP_CONFIG% mcp get eveos_navigator
if errorlevel 1 exit /b 1
"%CLI%" %MCP_CONFIG% mcp get eveos_mouse
exit /b %ERRORLEVEL%
:failed
if defined SESSION echo Failed to resume this session. No new chat was requested.
if not defined SESSION echo Failed to start a fresh Astra Light session.
rem Starter keeps the window open itself.
if not defined CHECK_ONLY if not defined EVEOS_STARTER pause
exit /b 1
