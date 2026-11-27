@echo off
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0Open-EigenScapeStudio.ps1" -Model solo %*
