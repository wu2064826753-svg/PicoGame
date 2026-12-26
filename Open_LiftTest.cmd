@echo off
setlocal
set "UE=D:\Epic game\UE_5.6\Engine\Binaries\Win64\UnrealEditor.exe"
if exist "%UE%" (
    start "" "%UE%" "%~dp0ABias_LiftTest.uproject"
) else (
    start "" "%~dp0ABias_LiftTest.uproject"
)
