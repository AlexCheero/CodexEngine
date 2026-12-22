@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Tools\Build.ps1" %*
exit /b %errorlevel%
