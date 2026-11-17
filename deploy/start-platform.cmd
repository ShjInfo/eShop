@echo off
rem Start the platform AppHost with execution policy bypass (this process only).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-platform.ps1" %*
