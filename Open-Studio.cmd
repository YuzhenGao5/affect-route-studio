@echo off
setlocal
set "APPDIR=%~dp0Builds\AffectRoute-Desktop"
if exist "%~dp0Builds\ResearchLocal\AffectRoute-Desktop\AffectRoute.exe" set "APPDIR=%~dp0Builds\ResearchLocal\AffectRoute-Desktop"
set "APP=%APPDIR%\AffectRoute.exe"
if not exist "%APP%" (
    echo Desktop player missing. Extract the whole project folder, or build the desktop player in Unity.
    pause
    exit /b 1
)
start "" /D "%APPDIR%" "%APP%" -route-theme coast -route-seconds 60
exit /b %ERRORLEVEL%
