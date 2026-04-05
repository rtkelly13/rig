import json
from pathlib import Path

from desktop_manager.windows_workspace import (
    DesktopPlan,
    LiveWindow,
    create_restore_run_logger,
    find_launch_entry,
    launch_single_entry,
    legacy_startup_script_paths,
    load_machine_plan_template,
    render_startup_script,
    restore_workspace,
)


def test_render_startup_script_uses_repo_and_config_paths(tmp_path: Path):
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_script(repo_root, config_path)

    assert f'cd /d "{repo_root}"' in script
    assert f'--config "{config_path}"' in script
    assert "startup-bootstrap.log" in script
    assert "uv run --no-sync utils workspace restore" in script


def test_render_startup_script_can_include_close_flag(tmp_path: Path):
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_script(repo_root, config_path, close_existing=True)

    assert "workspace restore" in script
    assert "--no-sync" in script
    assert "--close" in script


def test_render_startup_script_can_include_strict_flag(tmp_path: Path):
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_script(repo_root, config_path, strict=True)

    assert "workspace restore" in script
    assert "--no-sync" in script
    assert "--strict" in script


def test_render_startup_script_can_include_relaunch_flag(tmp_path: Path):
    repo_root = tmp_path / "repo"
    config_path = tmp_path / "workspace.json"

    script = render_startup_script(repo_root, config_path, relaunch=True)

    assert "workspace restore" in script
    assert "--no-sync" in script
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


def test_restore_workspace_dry_run_reports_actions(tmp_path: Path):
    from desktop_manager.windows_workspace import build_sample_plan

    plan = build_sample_plan(tmp_path, terminal_count=1)
    logger = create_restore_run_logger(tmp_path / "workspace.json")

    actions = restore_workspace(plan, dry_run=True, logger=logger)

    assert actions[0] == "Desktop 1: Work"
    assert any("opencode" in action for action in actions)
    assert any("Obsidian.exe" in action for action in actions)
    assert logger.run_log_path.exists()
    assert "Starting restore dry_run=True" in logger.run_log_path.read_text(encoding="utf-8")


def test_restore_workspace_with_close_dry_run_reports_close_action(tmp_path: Path):
    from desktop_manager.windows_workspace import build_sample_plan, restore_workspace_with_options

    plan = build_sample_plan(tmp_path, terminal_count=1)

    actions = restore_workspace_with_options(plan, dry_run=True, close_existing=True)

    assert actions[0] == "Desktop 1: Work"
    assert actions[1] == "  - close existing windows on this desktop"


def test_restore_workspace_with_diff_dry_run_reports_reuse(monkeypatch, tmp_path: Path):
    from desktop_manager.windows_workspace import build_sample_plan, restore_workspace_with_options

    plan = build_sample_plan(tmp_path, terminal_count=1)

    monkeypatch.setattr(
        "desktop_manager.windows_workspace.match_reusable_window",
        lambda entry, _windows, _workspace, **_kwargs: LiveWindow(
            hwnd=101,
            title=entry.window_title or entry.name,
            process_name=entry.window_process_name,
            desktop_number=3,
        ),
    )

    actions = restore_workspace_with_options(plan, dry_run=True, diff_existing=True)

    assert actions[0] == "Desktop 1: Work"
    assert actions[1] == "  - reuse window `Workspace Terminal 1` from desktop 3"


def test_restore_workspace_falls_back_to_launch_when_reuse_move_fails(monkeypatch, tmp_path: Path):
    from desktop_manager.windows_workspace import build_sample_plan, restore_workspace_with_options

    plan = build_sample_plan(tmp_path, terminal_count=1)

    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_desktop_count", lambda _count, _delay: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.switch_leftmost", lambda _steps: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.move_right", lambda _steps: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.time.sleep", lambda _seconds: None)
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.inventory_reusable_windows",
        lambda **_kwargs: [
            LiveWindow(
                hwnd=101,
                title="Workspace Terminal 1",
                process_name="WindowsTerminal.exe",
                desktop_number=1,
            )
        ],
    )
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.match_reusable_window",
        lambda entry, _windows, _workspace, **_kwargs: LiveWindow(
            hwnd=101,
            title=entry.window_title or entry.name,
            process_name=entry.window_process_name,
            desktop_number=1,
        ),
    )
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.move_existing_window_to_entry",
        lambda _window, _desktop_index, _entry: (_ for _ in ()).throw(RuntimeError("move failed")),
    )
    launched: list[str] = []
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.launch_entry", lambda entry, _workspace: launched.append(entry.name)
    )
    monkeypatch.setattr("desktop_manager.windows_workspace.apply_window_placement", lambda _entry: True)
    monkeypatch.setattr("desktop_manager.windows_workspace.is_entry_target_confirmed", lambda *_args, **_kwargs: True)

    actions = restore_workspace_with_options(plan, dry_run=False, diff_existing=True)

    assert actions[1] == "  - reuse window `Workspace Terminal 1` from desktop 1"
    assert any(action.startswith("  - terminal `Workspace Terminal 1` -> opencode") for action in actions)
    assert launched == ["Workspace Terminal 1", "Obsidian", "Browser"]


def test_restore_workspace_skips_second_pass_when_first_pass_is_fully_successful(monkeypatch, tmp_path: Path):
    from desktop_manager.windows_workspace import build_sample_plan, restore_workspace_with_options

    plan = build_sample_plan(tmp_path, terminal_count=1)

    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_desktop_count", lambda _count, _delay: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.switch_leftmost", lambda _steps: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.move_right", lambda _steps: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.time.sleep", lambda _seconds: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.current_window_handles_to_preserve", set)
    monkeypatch.setattr("desktop_manager.windows_workspace.inventory_reusable_windows", lambda **_kwargs: [])
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.current_desktop_status",
        lambda **_kwargs: DesktopPlan(name="Current", captured_windows=[]),
    )
    monkeypatch.setattr("desktop_manager.windows_workspace.launch_entry", lambda _entry, _workspace: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.apply_window_placement", lambda _entry: True)
    monkeypatch.setattr("desktop_manager.windows_workspace.is_entry_target_confirmed", lambda *_args, **_kwargs: True)

    second_pass_called = {"value": False}

    def fake_second_pass(*_args, **_kwargs):
        second_pass_called["value"] = True
        return []

    monkeypatch.setattr("desktop_manager.windows_workspace.apply_second_pass_placements", fake_second_pass)

    actions = restore_workspace_with_options(plan, dry_run=False, diff_existing=True)

    assert second_pass_called["value"] is False
    assert actions[0] == "Desktop 1: Work"


def test_find_launch_entry_returns_matching_entry(tmp_path: Path):
    plan = load_machine_plan_template(tmp_path)

    desktop_index, desktop, entry = find_launch_entry(plan, "Personal", "VS Code Workspace")

    assert desktop_index == 3
    assert desktop.name == "Personal"
    assert entry.name == "VS Code Workspace"


def test_launch_single_entry_dry_run_reports_one_entry(tmp_path: Path):
    plan = load_machine_plan_template(tmp_path)
    logger = create_restore_run_logger(tmp_path / "workspace.json")

    actions = launch_single_entry(plan, "Work", "Chrome - Default Profile", dry_run=True, logger=logger)

    expected_action = (
        "  - app `Chrome - Default Profile` -> C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe "
        "--user-data-dir=C:\\Users\\ryan.kelly\\AppData\\Local\\Google\\Chrome\\User Data "
        "--profile-directory=Default"
    )
    assert actions == [
        "Desktop 1: Work",
        expected_action,
    ]
    assert (
        "Single-entry launch dry_run=True desktop=Work entry=Chrome - Default Profile"
        in logger.run_log_path.read_text(encoding="utf-8")
    )


def test_workspace_wire_machine_cli_writes_bespoke_plan_and_installs(tmp_path: Path, monkeypatch):
    from typer.testing import CliRunner

    from vault_system.cli import app
    from vault_system.obsidian.commands import workspace as workspace_module

    runner = CliRunner()
    config_path = tmp_path / "workspace.json"
    startup_path = tmp_path / "startup.cmd"

    monkeypatch.setattr(workspace_module, "MACHINE_DEFAULT_WORKSPACE", tmp_path)

    result = runner.invoke(
        app,
        [
            "workspace",
            "wire-machine",
            "--config",
            str(config_path),
            "--startup-output",
            str(startup_path),
        ],
    )

    assert result.exit_code == 0
    assert config_path.exists()
    assert startup_path.exists()
    data = json.loads(config_path.read_text(encoding="utf-8"))
    chrome_entries = [entry for entry in data["desktops"][0]["launch"] if entry["name"].startswith("Chrome - ")]
    assert {
        "workspace": data["workspace"],
        "desktop_names": [desktop["name"] for desktop in data["desktops"]],
        "work_terminals": [entry["name"] for entry in data["desktops"][0]["launch"][:5]],
        "first_terminal_placement": data["desktops"][0]["launch"][0]["placement"],
        "fifth_entry_name": data["desktops"][0]["launch"][4]["name"],
        "chrome_entries": [entry["name"] for entry in chrome_entries],
        "personal_entries": [entry["name"] for entry in data["desktops"][2]["launch"]],
        "personal_vscode_args": data["desktops"][2]["launch"][3]["args"],
    } == {
        "workspace": str(tmp_path.resolve()),
        "desktop_names": ["Work", "Admin", "Personal"],
        "work_terminals": [
            "Workspace Terminal 1",
            "Workspace Terminal 2",
            "Workspace Terminal 3",
            "Workspace Terminal 4",
            "Workspace Terminal 5",
        ],
        "first_terminal_placement": {"screen": 1, "layout": {"mode": "thirds", "slot": 1}},
        "fifth_entry_name": "Workspace Terminal 5",
        "chrome_entries": ["Chrome - Default Profile", "Chrome - Ryan Profile"],
        "personal_entries": ["Obsidian Vault", "Personal Terminal", "Personal Browser", "VS Code Workspace"],
        "personal_vscode_args": [r"{workspace}\shared-utilities.code-workspace"],
    }
    assert "workspace restore" in startup_path.read_text(encoding="ascii")


def test_workspace_install_startup_removes_legacy_launcher(tmp_path: Path):
    from typer.testing import CliRunner

    from vault_system.cli import app

    runner = CliRunner()
    config_path = tmp_path / "workspace.json"
    startup_dir = tmp_path / "startup"
    startup_dir.mkdir()
    startup_path = startup_dir / "Workspace Restore.cmd"
    legacy_path = startup_dir / "OpenCode Workspace Restore.cmd"
    legacy_path.write_text("legacy", encoding="ascii")

    result = runner.invoke(
        app,
        [
            "workspace",
            "install-startup",
            "--config",
            str(config_path),
            "--output",
            str(startup_path),
        ],
    )

    assert result.exit_code == 0
    assert startup_path.exists()
    assert not legacy_path.exists()
