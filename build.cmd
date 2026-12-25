@echo off
rem Builds the program with the tools that are part of Windows. Result: dist\Claude Profile Manager Setup.exe
rem "build.cmd dev" builds the developer version with the screen pictures and test switches.
setlocal
cd /d "%~dp0"
set NET=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set KIND=Release
if /i "%~1"=="dev" set KIND=Dev
if not exist tools\out mkdir tools\out
if not exist src\app.ico (
  "%NET%\csc.exe" -nologo -out:tools\out\MakeIcon.exe -r:System.Drawing.dll tools\MakeIcon.cs || exit /b 1
  tools\out\MakeIcon.exe src\app.ico tools\out\app-icon.png || exit /b 1
)
"%NET%\MSBuild.exe" src\ClaudeProfileManager.csproj -nologo -v:m -p:Configuration=%KIND% -clp:NoSummary > tools\out\build.log
if errorlevel 1 ( type tools\out\build.log & exit /b 1 )
if /i "%KIND%"=="Dev" exit /b 0
if not exist dist mkdir dist
copy /y obj\Release\bin\ClaudeProfileManager.exe "dist\Claude Profile Manager Setup.exe" >nul || exit /b 1
echo Built dist\Claude Profile Manager Setup.exe
