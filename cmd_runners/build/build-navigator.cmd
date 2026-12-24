@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist bin\navigator-1.3.0 mkdir bin\navigator-1.3.0
copy /y navigator\3857798.tsv bin\navigator-1.3.0\ >nul || exit /b 1
copy /y navigator\3857798.celestial.tsv bin\navigator-1.3.0\ >nul || exit /b 1
copy /y navigator\3857798.celestial.gz bin\navigator-1.3.0\ >nul || exit /b 1
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /r:System.Web.Extensions.dll /r:System.Net.Http.dll /out:bin\navigator-1.3.0\EveOS.Navigator.exe src\Navigation\*.cs src\Atlas\*.cs src\Core\Json.cs
exit /b %errorlevel%
