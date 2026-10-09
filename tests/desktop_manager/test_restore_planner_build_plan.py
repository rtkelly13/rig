"""Unit tests for build_restore_execution_plan() edge cases in restore_planner.py.

The existing test_restore_planner.py covers basic reuse and target-desktop
filtering.  These tests cover the remaining branches:

- close_existing=True  → reuse is skipped even when reusable windows are present
- diff_existing=False  → reuse is skipped (all entries are "launch")
- multiple desktops with no target  → all desktops included with 1-based indexes
- target_desktop metadata is propagated to the returned plan
- remaining_reusable_windows accounting (consumed vs. unmatched windows)
"""

from __future__ import annotations

import pytest

from desktop_manager.models import DesktopPlan, LaunchEntry, LiveWindow, PlacementLayout, PlacementSpec, WorkspacePlan
from desktop_manager.restore_planner import build_restore_execution_plan

# ---------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------


def _app_entry(name: str, *, process_name: str | None = None) -> LaunchEntry:
    """Return a minimal 'app' LaunchEntry with optional process name for matching."""
    return LaunchEntry(
        name=name,
        type="app",
        path=rf"C:\{name}.exe",
        window_process_name=process_name,
        placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="full", slot=1)),
    )


def _live_window(hwnd: int, *, process_name: str, desktop_number: int = 1) -> LiveWindow:
    return LiveWindow(
        hwnd=hwnd,
        title=process_name,
        process_name=process_name,
        desktop_number=desktop_number,
        screen_number=1,
    )


# ---------------------------------------------------------------------------
# close_existing=True suppresses reuse
# ---------------------------------------------------------------------------


class TestBuildPlanCloseExisting:
    def test_action_is_launch_when_close_existing_true(self) -> None:
        entry = _app_entry("Slack", process_name="slack.exe")
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[entry])])
        window = _live_window(55, process_name="slack.exe")

        execution_plan = build_restore_execution_plan(
            plan,
            close_existing=True,
            diff_existing=True,
            target_desktop=None,
            reusable_windows=[window],
        ).execution_plan

        assert execution_plan.desktops[0].entry_steps[0].action_kind == "launch"

    def test_close_existing_flag_propagated_to_desktop_step(self) -> None:
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[_app_entry("App")])])

        execution_plan = build_restore_execution_plan(
            plan,
            close_existing=True,
            diff_existing=False,
            target_desktop=None,
            reusable_windows=[],
        ).execution_plan

        assert execution_plan.desktops[0].close_existing is True

    def test_window_not_consumed_when_close_existing_true(self) -> None:
        entry = _app_entry("Slack", process_name="slack.exe")
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[entry])])
        window = _live_window(55, process_name="slack.exe")

        remaining = build_restore_execution_plan(
            plan,
            close_existing=True,
            diff_existing=True,
            target_desktop=None,
            reusable_windows=[window],
        ).remaining_windows

        assert remaining == [window]


# ---------------------------------------------------------------------------
# diff_existing=False suppresses reuse
# ---------------------------------------------------------------------------


class TestBuildPlanDiffExistingFalse:
    def test_action_is_launch_when_diff_existing_false(self) -> None:
        entry = _app_entry("Slack", process_name="slack.exe")
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[entry])])
        window = _live_window(55, process_name="slack.exe")

        execution_plan = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=False,
            target_desktop=None,
            reusable_windows=[window],
        ).execution_plan

        assert execution_plan.desktops[0].entry_steps[0].action_kind == "launch"

    def test_window_not_consumed_when_diff_existing_false(self) -> None:
        entry = _app_entry("Slack", process_name="slack.exe")
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[entry])])
        window = _live_window(55, process_name="slack.exe")

        remaining = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=False,
            target_desktop=None,
            reusable_windows=[window],
        ).remaining_windows

        assert remaining == [window]

    def test_close_existing_false_propagated_to_desktop_step(self) -> None:
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[_app_entry("App")])])

        execution_plan = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=False,
            target_desktop=None,
            reusable_windows=[],
        ).execution_plan

        assert execution_plan.desktops[0].close_existing is False


# ---------------------------------------------------------------------------
# Multiple desktops, no target filter
# ---------------------------------------------------------------------------


class TestBuildPlanMultipleDesktops:
    def test_all_desktops_included_when_no_target(self) -> None:
        plan = WorkspacePlan(
            desktops=[
                DesktopPlan(name="Work", launch=[_app_entry("One")]),
                DesktopPlan(name="Admin", launch=[_app_entry("Two")]),
                DesktopPlan(name="Personal", launch=[_app_entry("Three")]),
            ]
        )

        execution_plan = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=False,
            target_desktop=None,
            reusable_windows=[],
        ).execution_plan

        assert len(execution_plan.desktops) == 3
        assert [d.desktop.name for d in execution_plan.desktops] == ["Work", "Admin", "Personal"]

    def test_desktop_indexes_are_one_based(self) -> None:
        plan = WorkspacePlan(
            desktops=[
                DesktopPlan(name="Work"),
                DesktopPlan(name="Admin"),
                DesktopPlan(name="Personal"),
            ]
        )

        execution_plan = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=False,
            target_desktop=None,
            reusable_windows=[],
        ).execution_plan

        assert execution_plan.desktops[0].desktop_index == 1
        assert execution_plan.desktops[1].desktop_index == 2
        assert execution_plan.desktops[2].desktop_index == 3

    def test_empty_plan_returns_empty_execution_plan(self) -> None:
        plan = WorkspacePlan(desktops=[])

        built = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=False,
            target_desktop=None,
            reusable_windows=[],
        )
        execution_plan = built.execution_plan
        remaining = built.remaining_windows

        assert execution_plan.desktops == []
        assert remaining == []

    def test_desktop_with_no_entries_produces_empty_entry_steps(self) -> None:
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work")])

        execution_plan = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=False,
            target_desktop=None,
            reusable_windows=[],
        ).execution_plan

        assert execution_plan.desktops[0].entry_steps == []


# ---------------------------------------------------------------------------
# target_desktop metadata on the returned plan
# ---------------------------------------------------------------------------


class TestBuildPlanTargetDesktopMetadata:
    def test_target_desktop_and_index_propagated_to_result(self) -> None:
        plan = WorkspacePlan(
            desktops=[
                DesktopPlan(name="Work"),
                DesktopPlan(name="Admin"),
            ]
        )

        execution_plan = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=False,
            target_desktop="Admin",
            reusable_windows=[],
        ).execution_plan

        assert execution_plan.target_desktop == "Admin"
        assert execution_plan.target_desktop_index == 2

    def test_no_target_desktop_leaves_metadata_none(self) -> None:
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work")])

        execution_plan = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=False,
            target_desktop=None,
            reusable_windows=[],
        ).execution_plan

        assert execution_plan.target_desktop is None
        assert execution_plan.target_desktop_index is None

    def test_invalid_target_desktop_raises_value_error(self) -> None:
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work"), DesktopPlan(name="Admin")])

        with pytest.raises(ValueError, match="Desktop 'Missing' not found"):
            build_restore_execution_plan(
                plan,
                close_existing=False,
                diff_existing=False,
                target_desktop="Missing",
                reusable_windows=[],
            )


# ---------------------------------------------------------------------------
# remaining_reusable_windows accounting
# ---------------------------------------------------------------------------


class TestBuildPlanRemainingWindows:
    def test_matched_window_removed_from_remaining(self) -> None:
        entry = _app_entry("Slack", process_name="slack.exe")
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[entry])])
        slack_window = _live_window(55, process_name="slack.exe")
        chrome_window = _live_window(99, process_name="chrome.exe")

        remaining = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=True,
            target_desktop=None,
            reusable_windows=[slack_window, chrome_window],
        ).remaining_windows

        assert remaining == [chrome_window]

    def test_unmatched_window_stays_in_remaining(self) -> None:
        entry = _app_entry("Slack", process_name="slack.exe")
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[entry])])
        unrelated_window = _live_window(77, process_name="notepad.exe")

        remaining = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=True,
            target_desktop=None,
            reusable_windows=[unrelated_window],
        ).remaining_windows

        assert remaining == [unrelated_window]

    def test_multiple_entries_consume_multiple_windows(self) -> None:
        slack_entry = _app_entry("Slack", process_name="slack.exe")
        chrome_entry = _app_entry("Chrome", process_name="chrome.exe")
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[slack_entry, chrome_entry])])
        slack_window = _live_window(55, process_name="slack.exe")
        chrome_window = _live_window(99, process_name="chrome.exe")
        extra_window = _live_window(77, process_name="notepad.exe")

        built = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=True,
            target_desktop=None,
            reusable_windows=[slack_window, chrome_window, extra_window],
        )
        execution_plan = built.execution_plan
        remaining = built.remaining_windows

        assert execution_plan.desktops[0].entry_steps[0].action_kind == "reuse"
        assert execution_plan.desktops[0].entry_steps[1].action_kind == "reuse"
        assert remaining == [extra_window]

    def test_empty_reusable_windows_returns_empty_remaining(self) -> None:
        plan = WorkspacePlan(desktops=[DesktopPlan(name="Work", launch=[_app_entry("App")])])

        remaining = build_restore_execution_plan(
            plan,
            close_existing=False,
            diff_existing=True,
            target_desktop=None,
            reusable_windows=[],
        ).remaining_windows

        assert remaining == []
