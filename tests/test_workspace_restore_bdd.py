from __future__ import annotations

from pathlib import Path

from pytest_bdd import given, scenario, then, when

from desktop_manager.commands.workspace_commands import WorkspaceCommands
from desktop_manager.handlers.restore_handler import restore_workspace_with_options
from desktop_manager.models import DesktopPlan, LaunchEntry, WorkspacePlan
from desktop_manager.queries.workspace_queries import WorkspaceQueries


@scenario("features/workspace_restore_dry_run.feature", "Dry run renders planned actions without invoking commands")
def test_workspace_restore_dry_run() -> None:
    pass


class _NoOpQueries(WorkspaceQueries):
    def current_window_handles_to_preserve(self) -> set[int]:
        return set()

    def inventory_reusable_windows(self, *, excluded_hwnds: set[int]) -> list:
        return []


class _RecordingCommands(WorkspaceCommands):
    def __init__(self) -> None:
        self.invocations: list[str] = []

    def ensure_windows(self) -> None:
        self.invocations.append("ensure_windows")

    def ensure_desktop_count(self, count: int, settle_seconds: float) -> None:
        self.invocations.append("ensure_desktop_count")


@given("a workspace plan with one app entry", target_fixture="workspace_context")
def given_workspace_plan_with_one_app_entry(tmp_path: Path) -> dict[str, object]:
    plan = WorkspacePlan(
        desktops=[
            DesktopPlan(
                name="Work",
                launch=[LaunchEntry(name="Editor", type="app", path=str(tmp_path / "Code.exe"))],
            )
        ]
    )
    return {
        "plan": plan,
        "queries": _NoOpQueries(),
        "commands": _RecordingCommands(),
    }


@when("I run restore in dry-run mode")
def when_i_run_restore_in_dry_run_mode(workspace_context: dict[str, object]) -> None:
    workspace_context["actions"] = restore_workspace_with_options(
        workspace_context["plan"],
        dry_run=True,
        diff_existing=False,
        queries=workspace_context["queries"],
        commands=workspace_context["commands"],
    )


@then("the planned actions are rendered")
def then_the_planned_actions_are_rendered(workspace_context: dict[str, object]) -> None:
    actions = workspace_context["actions"]
    assert actions == ["Desktop 1: Work", f"  - app `Editor` -> {workspace_context['plan'].desktops[0].launch[0].path}"]


@then("no side-effecting command is invoked")
def then_no_side_effecting_command_is_invoked(workspace_context: dict[str, object]) -> None:
    commands = workspace_context["commands"]
    assert commands.invocations == []
