@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist "bin\pointer-0.1.2" mkdir "bin\pointer-0.1.2"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /define:POINTER_ONLY /target:exe /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\pointer-0.1.2\EveOS.Pointer.exe src\Core\*.cs src\Input\*.cs src\MCP\*.cs src\Vision\*.cs src\Reflexes\DScan\*.cs src\Reflexes\Drones\*.cs src\Reflexes\Hacking\*.cs src\Reflexes\HUD\*.cs
if errorlevel 1 exit /b 1
echo Built %CD%\bin\pointer-0.1.2\EveOS.Pointer.exe
