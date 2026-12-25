@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Tools\Codex.ps1" %*
exit /b %errorlevel%
