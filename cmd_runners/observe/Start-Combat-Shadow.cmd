@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
set "lab=arcs\architecture-2\a2-08\ar-00\huge-hud"
for %%A in (%*) do if /i "%%~A"=="-Motion" goto motion
if exist "bin\EveOS.HugeShadow.Profile.exe" goto run
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%lab%\run.ps1" -BuildShadow
if errorlevel 1 exit /b 1
goto run
:motion
if exist "bin\EveOS.HugeShadow.Motion11D.v5.1.exe" goto run
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%lab%\run.ps1" -BuildMotion
if errorlevel 1 exit /b 1
:run
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%lab%\start-shadow.ps1" %*
exit /b %errorlevel%
