@echo off
setlocal
set "APP=%~dp0Builds\AffectRoute-Desktop\AffectRoute.exe"
if not exist "%APP%" (
    echo Desktop player missing. Extract the whole project folder, or build the desktop player in Unity.
    pause
    exit /b 1
)
start "" /D "%~dp0Builds\AffectRoute-Desktop" "%APP%" -route-model texture -route-theme coast -route-seconds 20
exit /b %ERRORLEVEL%
