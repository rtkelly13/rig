@echo off
setlocal
set "LOG_DIR=C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\logs"
if not exist "%LOG_DIR%" mkdir "%LOG_DIR%"
cd /d "C:\code\personal\shared-utilities"
echo [%date% %time%] Startup restore runner begin >> "C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\logs\startup-bootstrap.log"
echo [%date% %time%] Startup restore invoking: uv run --no-sync desktop-manager workspace restore --config "C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\windows-workspace.json" >> "C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\logs\startup-bootstrap.log"
uv run --no-sync desktop-manager workspace restore --config "C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\windows-workspace.json" >> "C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\logs\startup-bootstrap.log" 2>&1
echo [%date% %time%] Startup restore end errorlevel=%errorlevel% >> "C:\Users\ryan.kelly\AppData\Roaming\workspace-manager\logs\startup-bootstrap.log"
endlocal
