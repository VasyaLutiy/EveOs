@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist bin mkdir bin
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /main:EveOS.HudRecorderTests /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\EveOS.HudRecorderTests.exe tools\HudRecorder.cs tests\HudRecorderTests.cs
if errorlevel 1 exit /b 1
"bin\EveOS.HudRecorderTests.exe"
exit /b %errorlevel%
