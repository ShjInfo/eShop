@echo off
rem 部署自检。绕过 AllSigned/Restricted 执行策略，只影响本次进程。
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0health-check.ps1" %*
