@echo off
setlocal
cd /d "%~dp0..\..\..\.."
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /define:COMMAND_CLIENT /r:System.Web.Extensions.dll /out:bin\EveOS.BusRecorder.exe src\Core\Json.cs src\Flight\Command\CommandPipe.cs "%~dp0BusRecorder.cs"
exit /b %ERRORLEVEL%
