@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist bin mkdir bin
set "checks="
if "%~1"=="--test" set "checks=1"
if "%~1"=="--isolation" set "checks=1"
if not defined checks goto normal
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:EveOS.PilotProgram /define:FLIGHT_CHECKS,CAPTURE_ONLY,DSCAN /r:System.Runtime.WindowsRuntime.dll /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll" /r:"%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Graphics.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Media.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Globalization.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Storage.winmd" /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll" /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\EveOS.Pilot.Tests.exe src\Flight\Pilot\*.cs tests\Flight\Pilot\*.cs src\Simulation\DScanDemo.cs src\Core\*.cs src\Input\*.cs src\MCP\*.cs src\Vision\*.cs src\Reflexes\DScan\*.cs src\Reflexes\Drones\*.cs src\Reflexes\Hacking\*.cs src\Reflexes\HUD\*.cs
goto built
:normal
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:EveOS.PilotProgram /define:CAPTURE_ONLY,DSCAN /r:System.Runtime.WindowsRuntime.dll /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll" /r:"%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Graphics.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Media.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Globalization.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Storage.winmd" /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll" /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\EveOS.Pilot.exe src\Flight\Pilot\*.cs src\Simulation\DScanDemo.cs src\Core\*.cs src\Input\*.cs src\MCP\*.cs src\Vision\*.cs src\Reflexes\DScan\*.cs src\Reflexes\Drones\*.cs src\Reflexes\Hacking\*.cs src\Reflexes\HUD\*.cs
:built
if errorlevel 1 exit /b 1
if "%~1"=="--build-only" exit /b 0
if defined checks (bin\EveOS.Pilot.Tests.exe %*) else (bin\EveOS.Pilot.exe %*)
exit /b %ERRORLEVEL%
