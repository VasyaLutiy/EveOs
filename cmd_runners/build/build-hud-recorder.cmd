@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
call "cmd_runners\build\build-capture.cmd"
if errorlevel 1 exit /b 1
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:bin\EveOS.HudRecorder.exe tools\HudRecorder.cs
exit /b %errorlevel%
