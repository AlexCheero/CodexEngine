@echo off
rem Double click: gets what is missing (the engine, .NET), builds, and opens the game in the editor. PLAY is there.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Edit.ps1" %*
if errorlevel 1 pause
