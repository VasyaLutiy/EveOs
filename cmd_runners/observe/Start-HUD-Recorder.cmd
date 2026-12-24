@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist "bin\capture-0.1.1\EveOS.Capture.exe" goto build
if exist "bin\EveOS.HudRecorder.exe" goto run
:build
call "cmd_runners\build\build-hud-recorder.cmd"
if errorlevel 1 exit /b 1
:run
"bin\EveOS.HudRecorder.exe" %*
exit /b %errorlevel%
