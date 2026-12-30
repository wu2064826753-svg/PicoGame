@echo off
setlocal
cd /d "%~dp0"

echo [1/3] Building ABiasMaterials (Release, net48)...
dotnet build ABiasMaterials.csproj -c Release -o Release
if errorlevel 1 (
    echo Build failed!
    pause
    exit /b 1
)

echo [2/3] Checking local Android SDK for minimal portable ADB...
set "SDK=%ANDROID_HOME%"
if "%SDK%"=="" set "SDK=%ANDROID_SDK_ROOT%"
if "%SDK%"=="" if exist "D:\UE5\AndroidSDK\platform-tools\adb.exe" set "SDK=D:\UE5\AndroidSDK"
if "%SDK%"=="" if exist "D:\DevTools\AndroidTool\SDK\platform-tools\adb.exe" set "SDK=D:\DevTools\AndroidTool\SDK"

set "PORTABLE=PortableDist"
if not exist "%PORTABLE%" mkdir "%PORTABLE%"
copy /Y "Release\ABiasMaterials.exe" "%PORTABLE%\ABiasMaterials.exe" >nul

if exist "%SDK%\platform-tools\adb.exe" (
    if not exist "%PORTABLE%\adb" mkdir "%PORTABLE%\adb"
    copy /Y "%SDK%\platform-tools\adb.exe" "%PORTABLE%\adb\" >nul
    if exist "%SDK%\platform-tools\AdbWinApi.dll" copy /Y "%SDK%\platform-tools\AdbWinApi.dll" "%PORTABLE%\adb\" >nul
    if exist "%SDK%\platform-tools\AdbWinUsbApi.dll" copy /Y "%SDK%\platform-tools\AdbWinUsbApi.dll" "%PORTABLE%\adb\" >nul
    echo [3/3] Bundled minimal ADB into %CD%\%PORTABLE%\adb
) else (
    echo [3/3] Note: Android SDK not found automatically. Copy adb.exe + AdbWinApi.dll + AdbWinUsbApi.dll into %PORTABLE%\adb for zero-setup USB transfer on other PCs.
)

echo Done! Portable package is ready at: %CD%\%PORTABLE%
pause
