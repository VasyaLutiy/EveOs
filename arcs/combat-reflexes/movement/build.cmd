@echo off
setlocal
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warn:4 /warnaserror+ /optimize+ /r:System.Web.Extensions.dll /out:..\..\..\bin\EveOS.MovementBench.exe ..\..\..\src\Core\Json.cs ..\..\..\src\Reflexes\Combat\CombatReflex.cs MovementBench.cs MovementTests.cs
if errorlevel 1 exit /b 1
..\..\..\bin\EveOS.MovementBench.exe --test
exit /b %ERRORLEVEL%
