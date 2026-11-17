@echo off
rem Keep the frp tunnel alive: restart frpc 5 seconds after it exits.
rem frpc.exe and frpc-local.toml (contains the frp token) are NOT in the repo.
rem Override the runtime directory with ESHOP_FRP_DIR if it lives elsewhere.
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
timeout /t 5 /nobreak >nul
goto loop
