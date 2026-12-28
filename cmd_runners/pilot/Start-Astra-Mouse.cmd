@echo off
setlocal
rem Always start a new EveElite pilot chat with local flight diagnostics.
set "EVEOS_THREAD="
set "CHECK_ONLY="
set "PROFILE_ARG="
set "DIRECT_ARG="
if not "%~5"=="" goto usage
for %%A in ("%~1" "%~2" "%~3" "%~4") do (
    if /i "%%~A"=="check" (
        set "CHECK_ONLY=check"
    ) else if /i "%%~A"=="--direct" (
        set "DIRECT_ARG=--direct"
    ) else if /i "%%~A"=="--shadow-03" (
        if defined PROFILE_ARG goto usage
        set "PROFILE_ARG=--shadow-03"
    ) else if /i "%%~A"=="--motion-11d-2" (
        if defined PROFILE_ARG goto usage
        set "PROFILE_ARG=--motion-11d-2"
    ) else if /i "%%~A"=="--blueprint" (
        if defined PROFILE_ARG goto usage
        set "PROFILE_ARG=--blueprint"
    ) else if not "%%~A"=="" if /i not "%%~A"=="--debug" goto usage
)
call "%~dp0Resume-Astra-Mouse.cmd" --fresh --debug %PROFILE_ARG% %DIRECT_ARG% %CHECK_ONLY%
exit /b %ERRORLEVEL%

:usage
echo Usage: Start-Astra-Mouse.cmd [--debug] [--shadow-03 ^| --motion-11d-2 ^| --blueprint] [--direct] [check] 1>&2
exit /b 2
