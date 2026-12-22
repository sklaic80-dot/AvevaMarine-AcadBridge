@echo off
set AVEVADIR=C:\AVEVA\Marine\OH12.1.SP5
set MSB=C:\Windows\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe
if not exist "%MSB%" (echo MSBuild not found: %MSB% & pause & exit /b 1)
"%MSB%" AvevaAcadBridge.csproj /p:Configuration=Release /p:AvevaDir=%AVEVADIR% > build.log 2>&1
type build.log
if errorlevel 1 (echo. & echo BUILD FAILED - see build.log & pause & exit /b 1)
copy /Y bin\Release\AvevaAcadBridge.dll "%AVEVADIR%\"
echo Done.
pause
