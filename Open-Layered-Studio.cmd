@echo off
setlocal
set "APPDIR=%~dp0Builds\ResearchLocal\AffectRoute-Desktop"
if not exist "%APPDIR%\AffectRoute.exe" (
    echo To run the v18 recorded soundscape, follow "HANDOFF.md" to restore the audio pack.
    echo Then build the Windows desktop player from the Affect Route Studio menu in Unity.
    echo For the bundled offline demo, run "Open-Studio.cmd".
    pause
    exit /b 1
)
start "" /D "%APPDIR%" "%APPDIR%\AffectRoute.exe" -route-model layered -route-theme forest -route-seconds 60 -route-start "-0.35,0.72" -route-end "0.42,-0.65" -route-seed 319107311 -route-foreground-coverage 33 -route-foreground-level-db 0
exit /b %ERRORLEVEL%
