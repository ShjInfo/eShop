@echo off
cd /d E:\deepSeekTemp\deploy
:loop
frpc.exe -c frpc-local.toml
timeout /t 5 /nobreak >nul
goto loop
