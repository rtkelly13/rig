"""The Task Scheduler XML and runner script for running restore at logon."""

from __future__ import annotations

from pathlib import Path

from desktop_manager.plan import (
    LOG_DIR_ENV,
    workspace_logs_dir,
)

STARTUP_TASK_NAME = "Workspace Restore"


def _xml_escape(value: str) -> str:
    return value.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace('"', "&quot;")


def render_startup_task_xml(
    repo_root: Path,
    runner_script_path: Path,
    *,
    user_id: str,
    delay: str = "PT5S",
    execution_time_limit: str = "PT45M",
    priority: int = 4,
) -> str:
    """Render Task Scheduler XML for a logon-triggered workspace restore.

    A logon-triggered scheduled task is used instead of a Startup-folder script
    because Windows silently skips Startup-folder items on fast-startup boots,
    lock/unlock, and RDP reconnects. A logon trigger fires reliably across those
    cases and adds a settle delay plus restart-on-failure. The task simply runs
    the generated ``workspace-startup-runner.cmd`` as the interactive user.

    ``delay`` is deliberately short. It used to be PT30S to let the shell settle,
    but a blind wait pays the full cost on every boot regardless of how quickly the
    machine is ready — on 2026-08-09 the trigger delay was the single largest slice
    of the 82s between boot and the first window being touched. The runner now polls
    ``GetShellWindow`` for the real precondition (Explorer up, so the virtual-desktop
    COM APIs work), so the trigger only needs enough delay to avoid racing the very
    start of session setup.

    ``execution_time_limit`` caps how long Task Scheduler lets the run take
    before hard-terminating it (seen as result 0xC000013A). A cold-logon
    restore that opens every window plus wait-for-success polling can take
    ~7+ min, and the 2026-08-05 run took 16m21s end to end, so the default is
    PT45M to leave headroom for a slow boot.

    ``priority`` is the Task Scheduler priority class. The scheduler default of 7
    maps to BELOW_NORMAL_PRIORITY_CLASS plus *low* memory and I/O priority, which
    during the post-logon I/O storm starved this task badly: on 2026-08-05 and
    2026-07-27 `uv run` took ~9 minutes to reach its first log line, against
    ~1.2s warm. 4 is NORMAL_PRIORITY_CLASS with normal I/O.
    """
    escaped_runner = _xml_escape(str(runner_script_path))
    escaped_repo = _xml_escape(str(repo_root))
    escaped_user = _xml_escape(user_id)
    return (
        '<?xml version="1.0" encoding="UTF-16"?>\n'
        '<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">\n'
        "  <RegistrationInfo>\n"
        "    <Description>Restore the desktop workspace layout at logon.</Description>\n"
        f"    <URI>\\{STARTUP_TASK_NAME}</URI>\n"
        "  </RegistrationInfo>\n"
        "  <Triggers>\n"
        "    <LogonTrigger>\n"
        "      <Enabled>true</Enabled>\n"
        f"      <UserId>{escaped_user}</UserId>\n"
        f"      <Delay>{delay}</Delay>\n"
        "    </LogonTrigger>\n"
        "  </Triggers>\n"
        "  <Principals>\n"
        '    <Principal id="Author">\n'
        f"      <UserId>{escaped_user}</UserId>\n"
        "      <LogonType>InteractiveToken</LogonType>\n"
        "      <RunLevel>LeastPrivilege</RunLevel>\n"
        "    </Principal>\n"
        "  </Principals>\n"
        "  <Settings>\n"
        "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\n"
        "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\n"
        "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\n"
        "    <AllowHardTerminate>true</AllowHardTerminate>\n"
        "    <StartWhenAvailable>true</StartWhenAvailable>\n"
        "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\n"
        "    <AllowStartOnDemand>true</AllowStartOnDemand>\n"
        "    <Enabled>true</Enabled>\n"
        "    <Hidden>false</Hidden>\n"
        "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\n"
        "    <WakeToRun>false</WakeToRun>\n"
        f"    <ExecutionTimeLimit>{execution_time_limit}</ExecutionTimeLimit>\n"
        f"    <Priority>{priority}</Priority>\n"
        "    <RestartOnFailure>\n"
        "      <Interval>PT1M</Interval>\n"
        "      <Count>3</Count>\n"
        "    </RestartOnFailure>\n"
        "  </Settings>\n"
        '  <Actions Context="Author">\n'
        "    <Exec>\n"
        "      <Command>cmd.exe</Command>\n"
        f'      <Arguments>/c "{escaped_runner}"</Arguments>\n'
        f"      <WorkingDirectory>{escaped_repo}</WorkingDirectory>\n"
        "    </Exec>\n"
        "  </Actions>\n"
        "</Task>\n"
    )


_SHELL_READY_PROBE_TIMEOUT_SECONDS = 120


# Polls GetShellWindow until Explorer owns a shell window. Written as a plain string
# (not an f-string) so the PowerShell braces need no escaping.
_SHELL_READY_PROBE = (
    "powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "
    '"$sig=\'[DllImport(\\"user32.dll\\")] public static extern IntPtr GetShellWindow();\'; '
    "$u=Add-Type -MemberDefinition $sig -Name ShellProbe -Namespace Win32 -PassThru; "
    "$deadline=(Get-Date).AddSeconds(TIMEOUT); "
    "while ((Get-Date) -lt $deadline) "
    '{ if ($u::GetShellWindow() -ne [IntPtr]::Zero) { exit 0 }; Start-Sleep -Milliseconds 250 }; exit 1"'
)


def render_startup_runner_script(
    repo_root: Path,
    config_path: Path,
    *,
    close_existing: bool = False,
    strict: bool = False,
    relaunch: bool = False,
    log_dir: Path | None = None,
    workspace_root: Path | None = None,
) -> str:
    """Render the cmd shim the logon task runs.

    Two things here exist to cut dead time out of the logon path:

    * A shell-readiness probe instead of a blind trigger delay. The restore needs
      Explorer up before the virtual-desktop COM APIs work; polling for that starts
      the run as soon as the machine is actually ready rather than at a fixed offset.
      If the probe times out the run proceeds anyway — a late restore beats none.
    * The venv entry point is called directly. ``uv run`` re-resolves the environment
      on every launch, which is pure overhead on the cold-disk logon path. ``uv run``
      stays as a fallback for a repo checkout with no ``.venv`` yet.

    The restore inherits ``LOG_DIR`` as its log directory, so a runner can keep logs
    away from the plan (an installed copy is replaced wholesale on update).

    With a ``workspace_root``, the shim then runs ``workspace maintain run --due``
    from that checkout, so its once-per-boot tasks run at logon. It goes last so a
    ``git fetch`` across every clone never delays the windows, and it is skipped
    while that checkout has no ``maintain`` module or venv.
    """
    log_dir = log_dir or workspace_logs_dir(config_path)
    bootstrap_log = log_dir / "startup-bootstrap.log"
    close_arg = " --close" if close_existing else ""
    strict_arg = " --strict" if strict else ""
    relaunch_arg = " --relaunch" if relaunch else ""
    restore_args = f'workspace restore --config "{config_path}"{close_arg}{strict_arg}{relaunch_arg}'
    dm_exe = repo_root / ".venv" / "Scripts" / "desktop-manager.exe"
    uv_command = f"uv run --no-sync desktop-manager {restore_args}"
    probe = _SHELL_READY_PROBE.replace("TIMEOUT", str(_SHELL_READY_PROBE_TIMEOUT_SECONDS))
    maintenance = ""
    if workspace_root is not None:
        ws_python = workspace_root / ".venv" / "Scripts" / "python.exe"
        ws_maintain = workspace_root / "src" / "workspace_cli" / "maintain" / "__main__.py"
        maintenance = (
            f'if exist "{ws_python}" if exist "{ws_maintain}" (\n'
            f'  echo [%date% %time%] Workspace maintenance invoking: maintain run --due >> "{bootstrap_log}"\n'
            f'  "{ws_python}" -m workspace_cli.maintain run --due >> "{bootstrap_log}" 2>&1\n'
            # Inside a block, %errorlevel% expands at parse time; `call` defers it.
            f'  call echo [%date% %time%] Workspace maintenance end errorlevel=%%errorlevel%% >> "{bootstrap_log}"\n'
            ")\n"
        )
    return (
        f'@echo off\nsetlocal\nset "LOG_DIR={log_dir}"\n'
        f'set "{LOG_DIR_ENV}=%LOG_DIR%"\n'
        f'set "DM_EXE={dm_exe}"\n'
        'if not exist "%LOG_DIR%" mkdir "%LOG_DIR%"\n'
        f'cd /d "{repo_root}"\n'
        f'echo [%date% %time%] Startup restore runner begin >> "{bootstrap_log}"\n'
        f"{probe}\n"
        "if errorlevel 1 (\n"
        f"  echo [%date% %time%] Shell readiness probe timed out after "
        f'{_SHELL_READY_PROBE_TIMEOUT_SECONDS}s; continuing anyway >> "{bootstrap_log}"\n'
        ") else (\n"
        f'  echo [%date% %time%] Explorer shell ready >> "{bootstrap_log}"\n'
        ")\n"
        'if exist "%DM_EXE%" (\n'
        f'  echo [%date% %time%] Startup restore invoking: "%DM_EXE%" {restore_args} >> "{bootstrap_log}"\n'
        f'  "%DM_EXE%" {restore_args} >> "{bootstrap_log}" 2>&1\n'
        ") else (\n"
        f'  echo [%date% %time%] %DM_EXE% missing; falling back to uv run >> "{bootstrap_log}"\n'
        f'  echo [%date% %time%] Startup restore invoking: {uv_command} >> "{bootstrap_log}"\n'
        f'  {uv_command} >> "{bootstrap_log}" 2>&1\n'
        ")\n"
        f'echo [%date% %time%] Startup restore end errorlevel=%errorlevel% >> "{bootstrap_log}"\n'
        f"{maintenance}"
        "endlocal\n"
    )
