@echo off
rem Keep the frp tunnel alive: restart frpc a few seconds after it exits.
rem frpc.exe and frpc-local.toml (contains the frp token) are NOT in the repo.
rem Override the runtime directory with ESHOP_FRP_DIR if it lives elsewhere.
rem
rem Runs from a boot-triggered scheduled task (session 0, no console):
rem timeout.exe fails without a console and would turn this into a hot loop,
rem so the delay uses ping against loopback instead.
setlocal

if "%ESHOP_FRP_DIR%"=="" set "ESHOP_FRP_DIR=E:\deepSeekTemp\deploy"

if not exist "%ESHOP_FRP_DIR%\frpc.exe" (
  echo [frpc-loop] missing %ESHOP_FRP_DIR%\frpc.exe
  exit /b 1
)
if not exist "%ESHOP_FRP_DIR%\frpc-local.toml" (
  echo [frpc-loop] missing %ESHOP_FRP_DIR%\frpc-local.toml
  exit /b 1
)

cd /d "%ESHOP_FRP_DIR%"

:loop
echo [frpc-loop] %DATE% %TIME% starting frpc
frpc.exe -c frpc-local.toml
echo [frpc-loop] %DATE% %TIME% frpc exited with %ERRORLEVEL%, retrying in 5s
ping -n 6 127.0.0.1 >nul
goto loop
