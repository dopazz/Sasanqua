@echo off
rem Makes Sasanqua.exe in this folder. Needs the .NET 10 SDK; the finished EXE does not.
cd /d "%~dp0"
dotnet publish src -c Release -v q --nologo -o src\bin\exe || (pause & exit /b 1)
copy /y src\bin\exe\Sasanqua.exe . >nul || (echo Sasanqua.exe could not be replaced: is it still running? & pause & exit /b 1)
echo Sasanqua.exe is ready.
