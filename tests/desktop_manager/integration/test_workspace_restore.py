"""Integration tests for workspace restore orchestration across virtual desktops."""

from __future__ import annotations

import sys
from pathlib import Path

import pytest

from desktop_manager.windows_workspace import (
    LiveWindow,
    build_sample_plan,
    create_restore_run_logger,
    restore_workspace,
    restore_workspace_with_options,
)


def test_restore_workspace_dry_run_reports_actions(tmp_path: Path):
    plan = build_sample_plan(tmp_path, terminal_count=1)
    logger = create_restore_run_logger(tmp_path / "workspace.json")

    actions = restore_workspace(plan, dry_run=True, logger=logger)

    assert actions[0] == "Desktop 1: Work"
    assert any("opencode" in action for action in actions)
    assert any("Obsidian.exe" in action for action in actions)
    assert logger.run_log_path.exists()
    assert "Starting restore dry_run=True" in logger.run_log_path.read_text(encoding="utf-8")


def test_restore_workspace_with_close_dry_run_reports_close_action(tmp_path: Path):
    plan = build_sample_plan(tmp_path, terminal_count=1)

    actions = restore_workspace_with_options(plan, dry_run=True, close_existing=True)

    assert actions[0] == "Desktop 1: Work"
    assert actions[1] == "  - close existing windows on this desktop"


def test_restore_workspace_with_diff_dry_run_reports_reuse(monkeypatch, tmp_path: Path):
    plan = build_sample_plan(tmp_path, terminal_count=1)

    monkeypatch.setattr(
        "desktop_manager.restore.match_reusable_window",
        lambda entry, _windows, _substitutions, **_kwargs: LiveWindow(
            hwnd=101,
            title=entry.window_title or entry.name,
            process_name=entry.window_process_name,
            desktop_number=3,
        ),
    )

    actions = restore_workspace_with_options(plan, dry_run=True, diff_existing=True)

    assert actions[0] == "Desktop 1: Work"
    assert actions[1] == "  - reuse window `Workspace Terminal 1` from desktop 3"


@pytest.mark.skipif(sys.platform != "win32", reason="requires win32 desktop APIs")
def test_restore_workspace_returns_to_starting_desktop(monkeypatch, tmp_path: Path):
    plan = build_sample_plan(tmp_path, terminal_count=1)

    desktop_calls: list[int] = []

    monkeypatch.setattr("desktop_manager.win32.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.win32.get_current_desktop_number", lambda: 3)
    monkeypatch.setattr("desktop_manager.win32.ensure_desktop_count", lambda _count, _delay: None)
    monkeypatch.setattr("desktop_manager.win32.current_window_handles_to_preserve", set)
    monkeypatch.setattr("desktop_manager.win32.inventory_reusable_windows", lambda **_kwargs: [])
    monkeypatch.setattr(
        "desktop_manager.win32.ensure_current_desktop_number",
        lambda desktop_index, **_kwargs: desktop_calls.append(desktop_index) or True,
    )
    monkeypatch.setattr("desktop_manager.win32.switch_leftmost", lambda _steps: None)
    monkeypatch.setattr("desktop_manager.win32.move_right", lambda _steps: None)
    monkeypatch.setattr("desktop_manager.restore.current_desktop_status", lambda _desktop_name=None: None)
    monkeypatch.setattr(
        "desktop_manager.restore.restore_desktop_with_options",
        lambda *_args, **_kwargs: ([f"Desktop {_args[1]}: {_args[0].name}"], [], []),
    )
    monkeypatch.setattr("time.sleep", lambda _seconds: None)

    actions = restore_workspace_with_options(plan, dry_run=False, diff_existing=True)

    assert desktop_calls[-1] == 3
    assert actions[-1] == "Return to starting desktop 3"


@pytest.mark.skipif(sys.platform != "win32", reason="requires win32gui for window handle preservation")
def test_restore_workspace_falls_back_to_launch_when_reuse_move_fails(monkeypatch, tmp_path: Path):
    plan = build_sample_plan(tmp_path, terminal_count=1)
    first_entry = plan.desktops[0].launch[0]

    monkeypatch.setattr("desktop_manager.win32.current_window_handles_to_preserve", set)
    monkeypatch.setattr(
        "desktop_manager.win32.inventory_reusable_windows",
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
        "desktop_manager.restore.match_reusable_window",
        lambda entry, _windows, _substitutions, **_kwargs: LiveWindow(
            hwnd=101,
            title=entry.window_title or entry.name,
            process_name=entry.window_process_name,
            desktop_number=1,
        ),
    )
    monkeypatch.setattr(
        "desktop_manager.restore.move_existing_window_to_entry",
        lambda _live_window, _desktop_index, entry: (_ for _ in ()).throw(RuntimeError(f"failed to move {entry.name}")),
    )
    launched: list[str] = []
    monkeypatch.setattr("desktop_manager.restore.launch_entry", lambda entry, _subs: launched.append(entry.name))
    monkeypatch.setattr("desktop_manager.win32.apply_window_placement", lambda *_args, **_kwargs: (True, False))

    actions = restore_workspace_with_options(plan, dry_run=False, diff_existing=True)

    assert any(first_entry.name in action for action in actions)
    assert launched[0] == "Workspace Terminal 1"
