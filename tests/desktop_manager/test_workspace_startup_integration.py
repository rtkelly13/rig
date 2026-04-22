from pathlib import Path

from desktop_manager.windows_workspace import (
    create_restore_run_logger,
    legacy_startup_script_paths,
    render_startup_runner_script,
    render_startup_script,
)


def test_render_startup_script_uses_repo_and_config_paths(tmp_path: Path):
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_script(repo_root, config_path)

    assert f'"{repo_root / "desktop-manager" / "workspace-startup-runner.cmd"}"' in script
    assert "startup-bootstrap.log" in script
    assert "start \"Workspace Restore\" /min cmd /c" in script


def test_render_startup_script_can_include_close_flag(tmp_path: Path):
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_script(repo_root, config_path, close_existing=True)

    assert "workspace-startup-runner.cmd" in script


def test_render_startup_script_can_include_strict_flag(tmp_path: Path):
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_script(repo_root, config_path, strict=True)

    assert "workspace-startup-runner.cmd" in script


def test_render_startup_script_can_include_relaunch_flag(tmp_path: Path):
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_script(repo_root, config_path, relaunch=True)

    assert "workspace-startup-runner.cmd" in script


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


def test_legacy_startup_script_paths_points_at_old_launcher(tmp_path: Path):
    legacy_paths = legacy_startup_script_paths(tmp_path)

    assert legacy_paths == [tmp_path / "OpenCode Workspace Restore.cmd"]
