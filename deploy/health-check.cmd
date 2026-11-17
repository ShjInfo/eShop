@echo off
rem Run health-check.ps1 with execution policy bypass (this process only).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0health-check.ps1" %*
