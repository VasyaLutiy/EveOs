@echo off
rem Starter opens every terminal scenario through this file. Success closes the window.
rem A refusal keeps it open and reports the exit code to Starter at once.
set "EVEOS_STARTER=1"
call %*
set "EVEOS_CODE=%ERRORLEVEL%"
if "%EVEOS_CODE%"=="0" exit /b 0
if defined EVEOS_STARTER_RESULT >"%EVEOS_STARTER_RESULT%" echo %EVEOS_CODE%
chcp 65001 >nul 2>&1
echo.
echo Сценарий остановился, код %EVEOS_CODE%. Причина написана выше.
echo Прочитай её, затем нажми любую клавишу, чтобы закрыть окно.
pause >nul
exit /b %EVEOS_CODE%
