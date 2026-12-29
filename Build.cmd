@echo off
setlocal
pushd "%~dp0" || exit /b 1
dotnet --list-sdks 2>nul | findstr /b /l "10." >nul
if errorlevel 1 (
    echo Install the .NET 10 SDK for Windows x64, then run Build.cmd again.
    echo https://dotnet.microsoft.com/download/dotnet/10.0
    goto failed
)

dotnet publish ThinkSystemFans.csproj -c Release -o dist
if errorlevel 1 goto failed
echo Build complete. Open dist\ThinkSystemFans.exe to start the app.
popd
exit /b 0

:failed
popd
if /i not "%~1"=="--no-pause" pause
exit /b 1
