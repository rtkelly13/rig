from pathlib import Path

from desktop_manager.windows_workspace import (
    STARTUP_TASK_NAME,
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
    repo_root = tmp_path / "repo"
    runner_path = repo_root / "runner.cmd"

    xml = render_startup_task_xml(repo_root, runner_path, user_id="ryan")

    assert "<ExecutionTimeLimit>PT20M</ExecutionTimeLimit>" in xml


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
