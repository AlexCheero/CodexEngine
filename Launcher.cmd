@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Tools\Launcher.ps1" %*
if errorlevel 1 pause
