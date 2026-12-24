@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist "bin" mkdir "bin"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /platform:x64 /r:System.Drawing.dll /out:bin\ReplayPixels.exe research\ReplayPixels.cs
if errorlevel 1 exit /b 1
python -B -X utf8 research\test_replay.py
if errorlevel 1 exit /b 1
python -B -X utf8 research\replay.py
exit /b %errorlevel%
