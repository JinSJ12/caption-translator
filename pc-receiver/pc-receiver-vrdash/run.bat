@echo off
rem SteamVR dashboard caption settings panel - double-click this to start it.
rem Make sure CaptionReceiver.exe (v41+) and SteamVR are already running first - see README.md.
cd /d "%~dp0dist"
start "" "CaptionReceiverVrDash.exe"
