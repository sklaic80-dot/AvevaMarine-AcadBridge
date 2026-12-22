@echo off
setlocal
set AVEVADIR=C:\AVEVA\Marine\OH12.1.SP5
set MSB=C:\Windows\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe
"%MSB%" AvevaAcadBridge.csproj /p:Configuration=Release /p:AvevaDir=%AVEVADIR%
if errorlevel 1 (echo BUILD FAILED & exit /b 1)
copy /Y bin\Release\AvevaAcadBridge.dll "%AVEVADIR%\"
echo Done. Load acadbridge.pmlfrm in Marine Draft.
pause
