@echo off
setlocal
set "APPDIR=%~dp0Builds\AffectRoute-Desktop"
set "APP=%APPDIR%\AffectRoute.exe"
set "BASE=%LOCALAPPDATA%"
if not defined BASE set "BASE=%TEMP%"
set "REPORT=%BASE%\AffectRouteStudio\Diagnostics\%RANDOM%-%RANDOM%"
set "RESULT=1"
if not exist "%APP%" (
    echo Desktop player missing. Extract the whole project, or build the desktop player in Unity.
    goto finish
)
if exist "%REPORT%" (
    echo Please run the test again to allocate a new report directory.
    goto finish
)
mkdir "%REPORT%" || goto finish
echo Playing a 20-second local texture route. Leave the player open until it closes.
start "" /D "%APPDIR%" /wait "%APP%" -route-render-once -route-verify-playback -route-model texture -route-theme coast -route-seed 1009232580 -route-seconds 20 -route-export-dir "%REPORT%" -screen-fullscreen 0 -screen-width 1100 -screen-height 650 -logFile "%REPORT%\player.log"
if errorlevel 1 goto failed
findstr /c:"ROUTE_PLAYBACK OK" "%REPORT%\player.log" >nul || goto failed
findstr /c:"ROUTE_BATCH OK" "%REPORT%\player.log" >nul || goto failed
echo PASS: Unity's audio listener received sound, playback completed and both waveforms were exported.
echo If you heard nothing, open the exported soundscape.wav and check the Windows sound output device.
set "RESULT=0"
goto showreport
:failed
echo The player did not complete the audio test. See player.log for its diagnostic message.
:showreport
echo Results: "%REPORT%"
:finish
if /I not "%~1"=="--no-pause" pause
exit /b %RESULT%
