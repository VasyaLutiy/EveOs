@echo off
setlocal
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warn:4 /warnaserror+ /optimize+ /codepage:65001 /define:COMMAND_CLIENT /r:System.Web.Extensions.dll /out:..\..\..\bin\EveOS.PassiveSeries.exe ..\..\..\src\Core\Json.cs ..\..\..\src\Flight\Command\CommandPipe.cs PassiveSeries.cs
exit /b %ERRORLEVEL%
