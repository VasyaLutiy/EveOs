@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist bin mkdir bin
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /r:System.Web.Extensions.dll /r:System.Net.Http.dll /out:bin\NavigatorTests.exe /main:EveOS.NavigatorTests src\Navigation\*.cs src\Atlas\*.cs src\Core\Json.cs tests\Navigator.cs tests\GateTests.cs || exit /b 1
bin\NavigatorTests.exe
