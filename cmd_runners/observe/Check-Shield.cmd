@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist bin mkdir bin
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:EveOS.ShieldCheck /define:DSCAN /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /out:bin\EveOS.ShieldCheck.exe tools\ShieldCheck.cs src\Reflexes\HUD\HugeArcs.cs src\Reflexes\HUD\HugeHud.cs src\Reflexes\HUD\HudLocator.cs
if errorlevel 1 exit /b 1
bin\EveOS.ShieldCheck.exe %*
exit /b %ERRORLEVEL%
