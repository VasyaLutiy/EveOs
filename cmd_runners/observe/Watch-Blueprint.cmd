@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist "bin\capture-0.1.1\EveOS.Capture.exe" (
  call "cmd_runners\build\build-capture.cmd"
  if errorlevel 1 exit /b 1
)
rem Watch-Chase plus a combat blueprint, advice only. Test-ChaseWatch.ps1 fails if a source with input is added.
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:EveOS.BlueprintWatch /define:DSCAN /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\EveOS.BlueprintWatch.exe tools\BlueprintWatch.cs tools\ChaseWatch.cs src\Core\Json.cs src\Core\TargetSelectionPolicy.cs src\Core\AttackProfile.cs src\Reflexes\HUD\HudLocator.cs src\Reflexes\HUD\HugeHud.cs src\Reflexes\HUD\HugeArcs.cs src\Reflexes\RuleTable.cs src\Reflexes\Combat\Blueprint.cs src\Reflexes\Combat\BlueprintCheck.cs src\Reflexes\Combat\BlueprintSight.cs src\Reflexes\Combat\BlueprintEyes.cs src\Reflexes\Combat\ShipPassport.cs src\Reflexes\Combat\ShieldTime.cs src\Reflexes\Combat\ChaseSight.cs src\Reflexes\Combat\ChaseWriter.cs src\Reflexes\Combat\BlueprintWords.cs src\Reflexes\Combat\ChaseRule.cs src\Reflexes\Combat\CardTracker.cs src\Reflexes\Combat\TargetCards.cs src\Reflexes\Combat\HugePanelReader.cs src\Reflexes\Combat\OverviewDigits.cs src\Reflexes\Combat\PilotRows.cs src\Reflexes\Combat\OverviewSensor.cs src\Reflexes\Combat\OverviewLayout.cs src\Reflexes\Combat\CombatNumbers.cs src\Reflexes\Combat\CombatReflex.cs src\Reflexes\Combat\TargetSelector.cs
if errorlevel 1 exit /b 1
bin\EveOS.BlueprintWatch.exe %*
exit /b %ERRORLEVEL%
