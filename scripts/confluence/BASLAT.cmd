@echo off
rem Opens Hydronom Studio. Double click is enough.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start-Confluence.ps1" %*
if errorlevel 1 pause
