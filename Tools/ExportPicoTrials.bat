@echo off
setlocal
cd /d "%~dp0"
set "PYTHON=D:\DevTools\UnrealEngine\UE_5.6\Engine\Binaries\ThirdParty\Python3\Win64\python.exe"
if not exist "%PYTHON%" set "PYTHON=python"
"%PYTHON%" -X utf8 pico_trials.py %*
if errorlevel 1 echo Export failed. Check USB debugging, ADB and the installed game version.
pause
