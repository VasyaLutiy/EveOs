@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist bin mkdir bin
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:EveOS.Server /r:System.Security.dll /define:REFLEX_PILOT,DIRECT_PILOT,ATLAS_INPUT,COMBAT_REFLEX,MANAGED_FLIGHT,MOUSE_ONLY,DSCAN /r:System.Runtime.WindowsRuntime.dll /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll" /r:"%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Graphics.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Media.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Globalization.winmd" /r:"%WINDIR%\System32\WinMetadata\Windows.Storage.winmd" /r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll" /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\EveOS.DirectPilot.Profile.v4.exe src\Flight\Pilot\*.cs src\Core\*.cs src\Input\*.cs src\MCP\*.cs src\Vision\*.cs src\Reflexes\DScan\*.cs src\Reflexes\Drones\*.cs src\Reflexes\Hacking\*.cs src\Reflexes\HUD\*.cs src\Reflexes\Combat\CombatReflex.cs src\Reflexes\Combat\CombatExecutor.cs src\Reflexes\Combat\ContactManeuver.cs src\Reflexes\Combat\TargetCards.cs src\Reflexes\Combat\OverviewDigits.cs src\Reflexes\Combat\PilotRows.cs src\Reflexes\Combat\CardManeuver.cs src\Reflexes\Combat\CardTracker.cs src\Reflexes\Combat\ChaseRule.cs src\Reflexes\Combat\CombatMission.cs src\Reflexes\Combat\CombatVision.cs src\Reflexes\Combat\OverviewLayout.cs src\Reflexes\Combat\PveManeuver.cs src\Reflexes\Combat\OverviewSensor.cs src\Reflexes\Combat\HugePanelReader.cs src\Reflexes\Combat\TargetSelector.cs src\Reflexes\Combat\CombatRegions.cs src\Reflexes\Combat\CombatNumbers.cs src\Reflexes\RuleTable.cs src\Reflexes\Combat\Blueprint.cs src\Reflexes\Combat\BlueprintCheck.cs src\Reflexes\Combat\BlueprintSight.cs src\Reflexes\Combat\BlueprintEyes.cs src\Reflexes\Combat\BlueprintWords.cs src\Reflexes\Combat\ChaseWriter.cs src\Reflexes\Combat\ShipPassport.cs src\Reflexes\Combat\ShieldTime.cs src\Reflexes\Combat\ChaseSight.cs src\Reflexes\Combat\WarpSight.cs src\Reflexes\Combat\PilotTracks.cs src\Reflexes\Combat\Ambush.cs src\Reflexes\Combat\WakeRule.cs src\Atlas\Store.cs
if errorlevel 1 exit /b 1
rem The public checkout does not contain private HUD references or the OCR model.
set "lab=arcs\architecture-2\a2-08\ar-00\huge-hud"
if not exist "%lab%\..\radial-ocr\rows.csv" goto noShadow
if not exist "%lab%\samples\motion\N220-hud.png" goto noShadow
if not exist "bin\motion-ocr\package\lib\net48\Tesseract.dll" goto noShadow
if not exist "bin\motion-ocr\best\eng.traineddata" goto noShadow
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%lab%\run.ps1" -BuildShadow
exit /b %ERRORLEVEL%
:noShadow
echo DirectPilot built. Combat Shadow skipped - missing local references or OCR, see COMBAT-SHADOW.md.
exit /b 0
