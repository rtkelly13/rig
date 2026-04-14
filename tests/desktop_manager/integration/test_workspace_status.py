"""Integration tests for workspace status collection across virtual desktops."""

from __future__ import annotations

from typing import Any

from desktop_manager.windows_workspace import (
    DesktopPlan,
    PlacementLayout,
    PlacementSpec,
    WindowSnapshot,
    collect_desktop_plans,
    current_workspace_status,
)


def test_current_workspace_status_collects_windows(monkeypatch, fake_desktop_navigation: dict[str, list[Any]]):
    windows_by_desktop = [
        [
            WindowSnapshot(
                title="Chrome",
                process_name="chrome.exe",
                screen_number=2,
                inferred_placement=PlacementSpec(screen=2, layout=PlacementLayout(mode="halves", slot=1)),
            )
        ],
        [
            WindowSnapshot(
                title="Slack",
                process_name="slack.exe",
                screen_number=1,
                inferred_placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="thirds", slot=1)),
            )
        ],
    ]
    index = {"value": 0}

    monkeypatch.setattr("desktop_manager.win32.is_window_on_current_desktop", lambda _hwnd: True)

    def fake_list_current_desktop_windows():
        value = windows_by_desktop[index["value"]]
        index["value"] += 1
        return value

    monkeypatch.setattr("desktop_manager.win32.list_current_desktop_windows", fake_list_current_desktop_windows)

    plan = current_workspace_status(desktop_count=2)
    expected = {
        "desktops": [
            {
                "name": "Desktop 1",
                "launch": [],
                "captured_windows": [windows_by_desktop[0][0].to_dict()],
            },
            {
                "name": "Desktop 2",
                "launch": [],
                "captured_windows": [windows_by_desktop[1][0].to_dict()],
            },
        ]
    }

    assert [desktop.to_dict() for desktop in plan.desktops] == expected["desktops"]


def test_collect_desktop_plans_walks_desktops_once_and_builds_each(
    fake_desktop_navigation: dict[str, list[Any]],
):
    desktops = collect_desktop_plans(3, lambda desktop_number: DesktopPlan(name=f"Desktop {desktop_number}"))

    assert [desktop.name for desktop in desktops] == ["Desktop 1", "Desktop 2", "Desktop 3"]
    # switch_leftmost called at start and end; move_right called for desktop 2 and 3
    assert len(fake_desktop_navigation["switch_leftmost"]) == 2
    assert len(fake_desktop_navigation["move_right"]) == 2
