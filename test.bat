@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\test.ps1"
if errorlevel 1 exit /b 1
