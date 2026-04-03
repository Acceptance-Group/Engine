@echo off
REM Build the .NET project in Release configuration
call dotnet publish Engine.Editor\Engine.Editor.csproj --configuration Release --output .\Release\Editor

REM Wait for a key press before closing the window
pause