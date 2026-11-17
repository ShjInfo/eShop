@echo off
rem 启动平台编排。签名策略为 AllSigned/Restricted 的机器上直接运行 .ps1 会被拦，
rem 统一从这里进，带上 -ExecutionPolicy Bypass（只影响本次进程，不改系统策略）。
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0start-platform.ps1" %*
