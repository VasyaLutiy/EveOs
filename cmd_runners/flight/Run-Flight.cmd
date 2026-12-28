@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
rem The running service owns both the executable and the Telegram profile.
powershell.exe -NoLogo -NoProfile -NonInteractive -Command "$target = Join-Path (Get-Location) 'bin\EveOS.Flight.exe'; foreach ($service in (Get-Process -Name EveOS.Flight -ErrorAction SilentlyContinue)) { if ($service.Path -eq $target) { [Console]::Error.WriteLine('EveOS.Flight is already running (PID ' + $service.Id + '). To restart, send /shutdown in Telegram or press Ctrl+C in the original console. Wait for exit, then run this command again.'); exit 3 } }; exit 0"
if errorlevel 1 exit /b %ERRORLEVEL%
if /i "%~1"=="--command" if not exist "bin\EveOS.Command.exe" (
  call "cmd_runners\build\build-command.cmd"
  if errorlevel 1 exit /b 1
)
if not exist "bin\navigator-1.3.0\EveOS.Navigator.exe" (
  call "cmd_runners\build\build-navigator.cmd"
  if errorlevel 1 exit /b 1
)
if not exist "bin\EveOS.Observe.exe" (
  call "cmd_runners\build\build-observe.cmd"
  if errorlevel 1 exit /b 1
)
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:EveOS.SeniorProgram /r:System.Security.dll /define:COMBAT_REFLEX,MANAGED_FLIGHT,MOUSE_ONLY,DSCAN /r:System.Runtime.WindowsRuntime.dll /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll" /r:"%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Graphics.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Media.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Globalization.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Storage.winmd" /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll" /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\EveOS.Flight.exe src\Flight\Pilot\*.cs src\Flight\Senior\*.cs src\Flight\Command\*.cs src\EventBus\*.cs src\Core\*.cs src\Input\*.cs src\MCP\*.cs src\Vision\*.cs src\Reflexes\DScan\*.cs src\Reflexes\Drones\*.cs src\Reflexes\Hacking\*.cs src\Reflexes\HUD\*.cs src\Reflexes\Combat\CombatReflex.cs src\Reflexes\Combat\CombatExecutor.cs src\Reflexes\Combat\ContactManeuver.cs src\Reflexes\Combat\TargetCards.cs src\Reflexes\Combat\OverviewDigits.cs src\Reflexes\Combat\PilotRows.cs src\Reflexes\Combat\CardManeuver.cs src\Reflexes\Combat\CardTracker.cs src\Reflexes\Combat\ChaseRule.cs src\Reflexes\Combat\CombatMission.cs src\Reflexes\Combat\CombatVision.cs src\Reflexes\Combat\OverviewLayout.cs src\Reflexes\Combat\PveManeuver.cs src\Reflexes\Combat\OverviewSensor.cs src\Reflexes\Combat\HugePanelReader.cs src\Reflexes\Combat\TargetSelector.cs src\Reflexes\Combat\CombatRegions.cs src\Reflexes\Combat\CombatNumbers.cs src\Reflexes\RuleTable.cs src\Reflexes\Combat\Blueprint.cs src\Reflexes\Combat\BlueprintCheck.cs src\Reflexes\Combat\BlueprintSight.cs src\Reflexes\Combat\BlueprintEyes.cs src\Reflexes\Combat\BlueprintWords.cs src\Reflexes\Combat\ChaseWriter.cs src\Reflexes\Combat\ShipPassport.cs src\Reflexes\Combat\ShieldTime.cs src\Reflexes\Combat\ChaseSight.cs src\Reflexes\Combat\WarpSight.cs src\Reflexes\Combat\PilotTracks.cs src\Reflexes\Combat\Ambush.cs src\Reflexes\Combat\WakeRule.cs
if errorlevel 1 exit /b 1
bin\EveOS.Flight.exe %*
exit /b %ERRORLEVEL%
