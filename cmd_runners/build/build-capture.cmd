@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist "bin\capture-0.1.1" mkdir "bin\capture-0.1.1"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /define:CAPTURE_ONLY /target:exe /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\capture-0.1.1\EveOS.Capture.exe src\Core\*.cs src\Input\*.cs src\MCP\*.cs src\Vision\*.cs src\Reflexes\DScan\*.cs src\Reflexes\Drones\*.cs src\Reflexes\Hacking\*.cs src\Reflexes\HUD\*.cs
if errorlevel 1 exit /b 1
echo Built %CD%\bin\capture-0.1.1\EveOS.Capture.exe
