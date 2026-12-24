@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
call "cmd_runners\build\build.cmd"
if errorlevel 1 exit /b 1
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:MouseDemo /define:CAPTURE_ONLY /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\EveOS.MouseDemo.exe tests\MouseDemo.cs src\Core\*.cs src\Input\*.cs src\MCP\*.cs src\Vision\*.cs src\Reflexes\DScan\*.cs src\Reflexes\Drones\*.cs src\Reflexes\Hacking\*.cs src\Reflexes\HUD\*.cs
if errorlevel 1 exit /b 1
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\Smoke.exe tests\Smoke.cs tests\CombatTests.cs tests\ScaleProbe.cs tests\DiagnosticTests.cs tests\DebugStdio.cs src\Input\Device.cs src\MCP\Diagnostics.cs src\Core\LogFiles.cs src\Vision\CaptureProfiles.cs src\Core\Json.cs src\MCP\Session.cs src\Input\KeyBurst.cs src\Reflexes\Hacking\HackingVision.cs src\Input\Actions.cs src\Input\PressKeyContract.cs src\Input\CombatProfile.cs src\Input\Pointer.cs src\MCP\Tools.cs tests\PointerTests.cs
if errorlevel 1 exit /b 1
bin\Smoke.exe
exit /b %ERRORLEVEL%
