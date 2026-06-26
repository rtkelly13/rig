"""Integration tests for launching and placing a single workspace entry."""

from __future__ import annotations

from pathlib import Path

from desktop_manager.windows_workspace import (
    find_launch_entry,
    launch_single_entry,
    load_machine_plan_template,
)


def test_find_launch_entry_returns_matching_desktop_and_entry(tmp_path: Path):
    plan = load_machine_plan_template(tmp_path)
    expected_index = next(index for index, desktop in enumerate(plan.desktops, start=1) if desktop.name == "Work")

    desktop_index, desktop, entry = find_launch_entry(plan, "Work", "Workspace Terminal 1")

    assert desktop_index == expected_index
    assert desktop.name == "Work"
    assert entry.name == "Workspace Terminal 1"


def test_launch_single_entry_dry_run_reports_action(tmp_path: Path):
    plan = load_machine_plan_template(tmp_path)
    expected_index = next(index for index, desktop in enumerate(plan.desktops, start=1) if desktop.name == "Work")

    actions = launch_single_entry(plan, "Work", "Workspace Terminal 1", dry_run=True)

    assert actions[0] == f"Desktop {expected_index}: Work"
    assert any("Workspace Terminal 1" in action for action in actions)
