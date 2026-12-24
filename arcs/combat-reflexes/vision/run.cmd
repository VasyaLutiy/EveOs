@echo off
cd /d "%~dp0.."
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /out:..\..\bin\OverviewBench.exe vision\Overview.cs
if errorlevel 1 exit /b 1
..\..\bin\OverviewBench.exe
