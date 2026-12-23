@echo off
rem Publishes the API to MonsterASP.NET. See deploy.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0deploy.ps1" %*
set result=%errorlevel%
pause
exit /b %result%
