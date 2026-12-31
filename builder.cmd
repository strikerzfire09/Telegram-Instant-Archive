@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0builder.ps1" %*
exit /b %ERRORLEVEL%
