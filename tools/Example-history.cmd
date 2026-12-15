@echo off
setlocal
set "PRACTICE_STORE=%~dp0Example"
start "" /D "%~dp0" "%~dp0VR-Driving.exe" -screen-fullscreen 0 -screen-width 1280 -screen-height 720
endlocal
