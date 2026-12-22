@echo off
set AVEVADIR=C:\AVEVA\Marine\OH12.1.SP5
"C:\Windows\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe" PmlTest.csproj /p:Configuration=Release /p:AvevaDir=%AVEVADIR% > build.log 2>&1
type build.log
copy /Y bin\Release\PmlTest.dll "%AVEVADIR%\"
echo Then in Marine: import ^PmlTest^
pause
