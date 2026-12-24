@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist bin mkdir bin
set "senior=bin\EveOS.Senior.exe"
if "%~1"=="--command-demo" set "senior=bin\EveOS.CommandDemo.exe"
if "%~1"=="--event-test" set "senior=bin\EveOS.Events.Tests.exe"
if "%~1"=="--build-skills" set "senior=bin\EveOS.Skills-1.1.0.exe"
if "%~1"=="--test" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--flight-test" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--roles-test" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--workspace-verify" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--burst-verify" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--roles-verify" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--roles-recovery" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--language-verify" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--flight-verify" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--handoff" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--eve-check" set "senior=bin\EveOS.Senior.Tests.exe"
if "%~1"=="--eve-look" set "senior=bin\EveOS.Senior.Tests.exe"
if not exist "bin\EveOS.Observe.exe" (
  call "cmd_runners\build\build-observe.cmd"
  if errorlevel 1 exit /b 1
)
set "checkTarget=%senior%"
if "%~1"=="--build-skills" goto normal
if "%senior%"=="bin\EveOS.Senior.exe" if not "%~1"=="--verify" if not "%~1"=="--command-demo-no-events" goto normal
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:EveOS.SeniorProgram /r:System.Security.dll /define:FLIGHT_CHECKS,CAPTURE_ONLY,DSCAN /r:System.Runtime.WindowsRuntime.dll /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll" /r:"%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Graphics.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Media.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Globalization.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Storage.winmd" /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll" /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:"%checkTarget%" src\Flight\Pilot\*.cs tests\Flight\Pilot\*.cs src\Flight\Senior\*.cs src\Flight\Command\*.cs src\EventBus\*.cs tests\Flight\Senior\*.cs src\Simulation\DScanDemo.cs src\Core\*.cs src\Input\*.cs src\MCP\*.cs src\Vision\*.cs src\Reflexes\DScan\*.cs src\Reflexes\Drones\*.cs src\Reflexes\Hacking\*.cs src\Reflexes\HUD\*.cs
goto built
:normal
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:EveOS.SeniorProgram /r:System.Security.dll /define:CAPTURE_ONLY,DSCAN /r:System.Runtime.WindowsRuntime.dll /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll" /r:"%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Graphics.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Media.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Globalization.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Storage.winmd" /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll" /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:"%senior%" src\Flight\Pilot\*.cs src\Flight\Senior\*.cs src\Flight\Command\*.cs src\EventBus\*.cs src\Simulation\DScanDemo.cs src\Core\*.cs src\Input\*.cs src\MCP\*.cs src\Vision\*.cs src\Reflexes\DScan\*.cs src\Reflexes\Drones\*.cs src\Reflexes\Hacking\*.cs src\Reflexes\HUD\*.cs
:built
if errorlevel 1 exit /b 1
if "%~1"=="--build-skills" exit /b 0
"%senior%" %*
exit /b %ERRORLEVEL%
