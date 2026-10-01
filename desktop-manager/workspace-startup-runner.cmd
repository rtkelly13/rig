@echo off
setlocal
set "LOG_DIR=C:\code\personal\shared-utilities\desktop-manager\logs"
set "DM_EXE=C:\code\personal\shared-utilities\.venv\Scripts\desktop-manager.exe"
if not exist "%LOG_DIR%" mkdir "%LOG_DIR%"
cd /d "C:\code\personal\shared-utilities"
echo [%date% %time%] Startup restore runner begin >> "C:\code\personal\shared-utilities\desktop-manager\logs\startup-bootstrap.log"
powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "$sig='[DllImport(\"user32.dll\")] public static extern IntPtr GetShellWindow();'; $u=Add-Type -MemberDefinition $sig -Name ShellProbe -Namespace Win32 -PassThru; $deadline=(Get-Date).AddSeconds(120); while ((Get-Date) -lt $deadline) { if ($u::GetShellWindow() -ne [IntPtr]::Zero) { exit 0 }; Start-Sleep -Milliseconds 250 }; exit 1"
if errorlevel 1 (
  echo [%date% %time%] Shell readiness probe timed out after 120s; continuing anyway >> "C:\code\personal\shared-utilities\desktop-manager\logs\startup-bootstrap.log"
) else (
  echo [%date% %time%] Explorer shell ready >> "C:\code\personal\shared-utilities\desktop-manager\logs\startup-bootstrap.log"
)
if exist "%DM_EXE%" (
  echo [%date% %time%] Startup restore invoking: "%DM_EXE%" workspace restore --config "C:\code\personal\shared-utilities\desktop-manager\workspace-plan.bundle.json" >> "C:\code\personal\shared-utilities\desktop-manager\logs\startup-bootstrap.log"
  "%DM_EXE%" workspace restore --config "C:\code\personal\shared-utilities\desktop-manager\workspace-plan.bundle.json" >> "C:\code\personal\shared-utilities\desktop-manager\logs\startup-bootstrap.log" 2>&1
) else (
  echo [%date% %time%] %DM_EXE% missing; falling back to uv run >> "C:\code\personal\shared-utilities\desktop-manager\logs\startup-bootstrap.log"
  echo [%date% %time%] Startup restore invoking: uv run --no-sync desktop-manager workspace restore --config "C:\code\personal\shared-utilities\desktop-manager\workspace-plan.bundle.json" >> "C:\code\personal\shared-utilities\desktop-manager\logs\startup-bootstrap.log"
  uv run --no-sync desktop-manager workspace restore --config "C:\code\personal\shared-utilities\desktop-manager\workspace-plan.bundle.json" >> "C:\code\personal\shared-utilities\desktop-manager\logs\startup-bootstrap.log" 2>&1
)
echo [%date% %time%] Startup restore end errorlevel=%errorlevel% >> "C:\code\personal\shared-utilities\desktop-manager\logs\startup-bootstrap.log"
endlocal
