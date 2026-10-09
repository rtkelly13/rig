from __future__ import annotations

from desktop_manager.models import DesktopPlan, LaunchEntry, LiveWindow, PlacementLayout, PlacementSpec, WorkspacePlan
from desktop_manager.restore_planner import build_restore_execution_plan, resolve_target_desktop_index


def test_resolve_target_desktop_index_returns_matching_desktop() -> None:
    # Arrange
    plan = WorkspacePlan(desktops=[DesktopPlan(name="Work"), DesktopPlan(name="Admin")])

    # Act
    result = resolve_target_desktop_index(plan, "Admin")

    # Assert
    assert result == 2


def test_build_restore_execution_plan_reuses_non_terminal_window() -> None:
    # Arrange
    entry = LaunchEntry(
        name="Slack",
        type="app",
        path=r"C:\Slack.exe",
        window_process_name="slack.exe",
        placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="full", slot=1)),
    )
    plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[entry])])
    reusable_window = LiveWindow(hwnd=55, title="Slack", process_name="slack.exe", desktop_number=1, screen_number=1)

    # Act
    built = build_restore_execution_plan(
        plan,
        close_existing=False,
        diff_existing=True,
        target_desktop=None,
        reusable_windows=[reusable_window],
    )
    execution_plan = built.execution_plan
    remaining_windows = built.remaining_windows

    # Assert
    assert execution_plan.desktops[0].entry_steps[0].action_kind == "reuse"
    assert execution_plan.desktops[0].entry_steps[0].reusable_window == reusable_window
    assert remaining_windows == []


def test_build_restore_execution_plan_reuses_wt_terminal() -> None:
    # Arrange
    entry = LaunchEntry(
        name="Workspace Terminal 1",
        type="terminal",
        cwd="{workspace}",
        command="opencode",
        shell="wt-pwsh",
        window_title="Workspace Terminal 1",
        window_process_name="WindowsTerminal.exe",
        placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="full", slot=1)),
    )
    plan = WorkspacePlan(
        workspace=r"C:\code\personal\shared-utilities", desktops=[DesktopPlan(name="Work", launch=[entry])]
    )
    reusable_window = LiveWindow(
        hwnd=77,
        title="Workspace Terminal 1",
        process_name="WindowsTerminal.exe",
        desktop_number=1,
        screen_number=1,
    )

    # Act
    built = build_restore_execution_plan(
        plan,
        close_existing=False,
        diff_existing=True,
        target_desktop=None,
        reusable_windows=[reusable_window],
    )
    execution_plan = built.execution_plan
    remaining_windows = built.remaining_windows

    # Assert
    assert execution_plan.desktops[0].entry_steps[0].action_kind == "reuse"
    assert execution_plan.desktops[0].entry_steps[0].reusable_window == reusable_window
    assert remaining_windows == []


def test_build_restore_execution_plan_filters_to_target_desktop() -> None:
    # Arrange
    plan = WorkspacePlan(
        desktops=[
            DesktopPlan(name="Work", launch=[LaunchEntry(name="One", type="app", path=r"C:\one.exe")]),
            DesktopPlan(name="Admin", launch=[LaunchEntry(name="Two", type="app", path=r"C:\two.exe")]),
        ]
    )

    # Act
    execution_plan = build_restore_execution_plan(
        plan,
        close_existing=False,
        diff_existing=False,
        target_desktop="Admin",
        reusable_windows=[],
    ).execution_plan

    # Assert
    assert [desktop.desktop.name for desktop in execution_plan.desktops] == ["Admin"]
