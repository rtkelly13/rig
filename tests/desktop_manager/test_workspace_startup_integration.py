from pathlib import Path
from types import SimpleNamespace

import pytest

from desktop_manager.windows_workspace import (
    STARTUP_TASK_NAME,
    LaunchEntry,
    create_restore_run_logger,
    legacy_startup_script_paths,
    render_startup_runner_script,
    render_startup_task_xml,
)


def test_render_startup_task_xml_runs_runner_at_logon(tmp_path: Path):
    repo_root = tmp_path / "repo"
    runner_path = repo_root / "desktop-manager" / "workspace-startup-runner.cmd"

    xml = render_startup_task_xml(repo_root, runner_path, user_id="EXAMPLE\\ryan")

    assert '<Task version="1.2"' in xml
    assert "<LogonTrigger>" in xml
    assert "<UserId>EXAMPLE\\ryan</UserId>" in xml
    assert "<LogonType>InteractiveToken</LogonType>" in xml
    assert f'/c "{runner_path}"' in xml
    assert f"<WorkingDirectory>{repo_root}</WorkingDirectory>" in xml
    assert "<RestartOnFailure>" in xml
    assert f"<URI>\\{STARTUP_TASK_NAME}</URI>" in xml


def test_render_startup_task_xml_uses_configurable_delay(tmp_path: Path):
    repo_root = tmp_path / "repo"
    runner_path = repo_root / "runner.cmd"

    xml = render_startup_task_xml(repo_root, runner_path, user_id="ryan", delay="PT5S")

    assert "<Delay>PT5S</Delay>" in xml


def test_render_startup_task_xml_default_execution_time_limit(tmp_path: Path):
    """The limit must clear a real cold-boot run: 2026-08-05 took 16m21s under PT20M."""
    repo_root = tmp_path / "repo"
    runner_path = repo_root / "runner.cmd"

    xml = render_startup_task_xml(repo_root, runner_path, user_id="ryan")

    assert "<ExecutionTimeLimit>PT45M</ExecutionTimeLimit>" in xml


def test_render_startup_task_xml_defaults_to_normal_priority(tmp_path: Path):
    """Priority 7 starved the run: `uv run` took ~9 minutes to start vs 1.2s warm.

    Task Scheduler's 7 means BELOW_NORMAL_PRIORITY_CLASS plus low memory and IO
    priority, which is fatal for a task whose whole job is to win a disk race at
    logon. 4 is NORMAL_PRIORITY_CLASS with normal IO.
    """
    repo_root = tmp_path / "repo"
    runner_path = repo_root / "runner.cmd"

    xml = render_startup_task_xml(repo_root, runner_path, user_id="ryan")

    assert "<Priority>4</Priority>" in xml


def test_render_startup_task_xml_uses_configurable_priority(tmp_path: Path):
    repo_root = tmp_path / "repo"
    runner_path = repo_root / "runner.cmd"

    xml = render_startup_task_xml(repo_root, runner_path, user_id="ryan", priority=7)

    assert "<Priority>7</Priority>" in xml


def test_render_startup_task_xml_uses_configurable_execution_time_limit(tmp_path: Path):
    repo_root = tmp_path / "repo"
    runner_path = repo_root / "runner.cmd"

    xml = render_startup_task_xml(repo_root, runner_path, user_id="ryan", execution_time_limit="PT30M")

    assert "<ExecutionTimeLimit>PT30M</ExecutionTimeLimit>" in xml


def test_render_startup_task_xml_escapes_ampersands(tmp_path: Path):
    repo_root = tmp_path / "repo & tools"
    runner_path = repo_root / "runner.cmd"

    xml = render_startup_task_xml(repo_root, runner_path, user_id="ryan")

    assert "repo & tools" not in xml
    assert "repo &amp; tools" in xml


def test_render_startup_runner_script_uses_repo_and_config_paths(tmp_path: Path):
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_runner_script(repo_root, config_path)

    assert f'cd /d "{repo_root}"' in script
    assert f'--config "{config_path}"' in script
    assert "startup-bootstrap.log" in script
    assert "workspace restore" in script
    assert "--no-sync" in script


def test_render_startup_runner_script_can_include_flags(tmp_path: Path):
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_runner_script(repo_root, config_path, close_existing=True, strict=True, relaunch=True)

    assert "--close" in script
    assert "--strict" in script
    assert "--relaunch" in script


def test_render_startup_task_xml_defaults_to_short_delay(tmp_path: Path):
    """A blind settle delay costs the same on every boot however fast the machine is.

    The old PT30S was the largest single slice of the 82s between boot and the first
    window being touched on 2026-08-09. The runner now waits on the real precondition
    (Explorer up), so the trigger only needs to avoid racing the start of the session.
    """
    repo_root = tmp_path / "repo"
    runner_path = repo_root / "runner.cmd"

    xml = render_startup_task_xml(repo_root, runner_path, user_id="ryan")

    assert "<Delay>PT5S</Delay>" in xml


def test_render_startup_runner_script_waits_for_the_explorer_shell(tmp_path: Path):
    """The restore needs Explorer before the virtual-desktop COM APIs work.

    Probing for it replaces the fixed trigger delay. A probe timeout must not abort
    the run — a late restore is better than none — so the script continues either way.
    """
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_runner_script(repo_root, config_path)

    assert "GetShellWindow" in script
    assert "Explorer shell ready" in script
    assert "Shell readiness probe timed out" in script
    assert "workspace restore" in script.split("Shell readiness probe timed out", 1)[1]


def test_render_startup_runner_script_prefers_the_venv_entry_point(tmp_path: Path):
    """`uv run` re-resolves the environment on every launch — dead time at logon.

    The venv console script is called directly when it exists, with `uv run` kept as
    the fallback for a checkout that has not been synced yet.
    """
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_runner_script(repo_root, config_path)

    dm_exe = repo_root / ".venv" / "Scripts" / "desktop-manager.exe"
    assert f'set "DM_EXE={dm_exe}"' in script
    assert 'if exist "%DM_EXE%" (' in script
    assert "uv run --no-sync desktop-manager workspace restore" in script


def test_render_startup_runner_script_runs_workspace_maintenance_after_restore(tmp_path: Path):
    """Once-per-boot maintenance rides the logon task, after the windows are back.

    It runs last so its fetch across every clone never delays the restore, and the
    restore's own errorlevel is logged before maintenance can overwrite it.
    """
    workspace = tmp_path / "code" / "workspace"

    script = render_startup_runner_script(tmp_path / "repo", tmp_path / "workspace.json", workspace_root=workspace)

    ws_python = workspace / ".venv" / "Scripts" / "python.exe"
    ws_maintain = workspace / "src" / "workspace_cli" / "maintain" / "__main__.py"
    assert f'if exist "{ws_python}" if exist "{ws_maintain}" (' in script
    assert f'"{ws_python}" -m workspace_cli.maintain run --due' in script
    # A plain %errorlevel% in the block would log the restore's exit code.
    assert "call echo [%date% %time%] Workspace maintenance end errorlevel=%%errorlevel%%" in script
    restore_end = script.index("Startup restore end errorlevel")
    assert script.index("workspace restore --config") < restore_end < script.index("maintain run --due")
    assert script.rstrip().endswith("endlocal")


def test_render_startup_runner_script_skips_maintenance_without_a_workspace_root(tmp_path: Path):
    script = render_startup_runner_script(tmp_path / "repo", tmp_path / "workspace.json")

    assert "maintain" not in script


def test_create_restore_run_logger_creates_timestamped_paths(tmp_path: Path):
    config_path = tmp_path / "workspace.json"

    logger = create_restore_run_logger(config_path)

    assert logger.run_log_path.parent == tmp_path / "logs"
    assert logger.run_log_path.name.startswith("workspace-restore-")
    assert logger.latest_log_path == tmp_path / "logs" / "workspace-restore-latest.log"


def test_legacy_startup_script_paths_points_at_old_launchers(tmp_path: Path):
    legacy_paths = legacy_startup_script_paths(tmp_path)

    assert legacy_paths == [
        tmp_path / "OpenCode Workspace Restore.cmd",
        tmp_path / "Workspace Restore.cmd",
    ]


def _fake_app_entry(tmp_path: Path) -> LaunchEntry:
    target = tmp_path / "Fork.exe"
    target.write_text("", encoding="utf-8")
    return LaunchEntry(name="Fork", type="app", path=str(target))


class _FakeProcess:
    def __init__(self, pid: int, exited: bool = False) -> None:
        self.pid = pid
        self._exited = exited

    def poll(self) -> int | None:
        return 0 if self._exited else None


def test_launch_entry_returns_pid_and_records_it_for_cleanup(monkeypatch, tmp_path: Path):
    """The launcher PID is the only handle a caller gets on what a restore started.

    Without it a non-dry-run restore is fire-and-forget, so tests that exercise one
    leave real terminals and editors behind.
    """
    from desktop_manager import launching

    monkeypatch.setattr(launching.subprocess, "Popen", lambda *_args, **_kwargs: _FakeProcess(4321))
    entry = _fake_app_entry(tmp_path)

    with launching.track_launched_processes(terminate=False) as launched:
        assert launching.launch_entry(entry, {}) == 4321

    assert [item.pid for item in launched] == [4321]
    assert [item.image_name for item in launched] == ["Fork.exe"]


def test_track_launched_processes_terminates_matching_process_on_exit(monkeypatch, tmp_path: Path):
    from desktop_manager import launching

    # terminate_launched_process is gated on the platform, so the guard logic under test
    # never runs on the Linux CI box unless that is forced. The gate is patched through
    # launching.IS_WINDOWS rather than os.name because the latter also switches pathlib
    # over to WindowsPath, which cannot be instantiated off Windows.
    monkeypatch.setattr(launching, "IS_WINDOWS", True)
    monkeypatch.setattr(launching.subprocess, "Popen", lambda *_args, **_kwargs: _FakeProcess(99))
    monkeypatch.setattr(launching, "process_image_name", lambda _pid: "Fork.exe")

    killed: list[list[str]] = []
    monkeypatch.setattr(
        launching.subprocess,
        "run",
        lambda args, **_kwargs: killed.append(args) or SimpleNamespace(returncode=0, stdout=""),
    )

    with launching.track_launched_processes():
        launching.launch_entry(_fake_app_entry(tmp_path), {})

    assert killed == [["taskkill", "/PID", "99", "/T", "/F"]]


def test_terminate_launched_process_skips_protected_images(monkeypatch):
    """Warp must never be killed: it hands new windows to its running instance.

    The PID we hold is the launcher, not the window owner, so a kill would land on the
    user's terminal — and any Claude session inside it.
    """
    from desktop_manager import launching

    monkeypatch.setattr(launching, "process_image_name", lambda _pid: "warp.exe")
    monkeypatch.setattr(
        launching.subprocess, "run", lambda *_args, **_kwargs: pytest.fail("protected image was killed")
    )

    launched = launching.LaunchedProcess(pid=123, image_name="warp.exe", handle=_FakeProcess(123))

    assert launching.terminate_launched_process(launched) is False


def test_terminate_launched_process_skips_exited_handle(monkeypatch):
    """A finished launcher's PID can be recycled onto an unrelated process."""
    from desktop_manager import launching

    monkeypatch.setattr(launching.subprocess, "run", lambda *_args, **_kwargs: pytest.fail("recycled PID was killed"))

    launched = launching.LaunchedProcess(pid=123, image_name="Fork.exe", handle=_FakeProcess(123, exited=True))

    assert launching.terminate_launched_process(launched) is False


def test_terminate_launched_process_skips_when_image_no_longer_matches(monkeypatch):
    """Second recycling guard for launches where no handle is held."""
    from desktop_manager import launching

    monkeypatch.setattr(launching, "process_image_name", lambda _pid: "pwsh.exe")
    monkeypatch.setattr(
        launching.subprocess, "run", lambda *_args, **_kwargs: pytest.fail("mismatched image was killed")
    )

    launched = launching.LaunchedProcess(pid=123, image_name="Fork.exe")

    assert launching.terminate_launched_process(launched) is False
