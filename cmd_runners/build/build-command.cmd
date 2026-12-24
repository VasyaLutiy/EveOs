@echo off
setlocal
cd /d "%~dp0..\.." || exit /b 1
if not exist bin mkdir bin
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /define:COMMAND_CLIENT /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 /r:System.Web.Extensions.dll /out:bin\EveOS.Command.exe src\Core\Json.cs src\Flight\Command\CommandPipe.cs src\Flight\Command\Client\CommandClient.cs
exit /b %ERRORLEVEL%
