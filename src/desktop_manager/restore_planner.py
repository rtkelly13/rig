from __future__ import annotations

from dataclasses import dataclass

from desktop_manager.models import LiveWindow, WorkspacePlan
from desktop_manager.restore_models import PlannedDesktopExecution, PlannedEntryExecution, RestoreExecutionPlan


def resolve_target_desktop_index(plan: WorkspacePlan, target_desktop: str | None) -> int | None:
    if target_desktop is None:
        return None
    for idx, desktop in enumerate(plan.desktops, start=1):
        if desktop.name.casefold() == target_desktop.casefold():
            return idx
    available = ", ".join(d.name for d in plan.desktops)
    raise ValueError(f"Desktop '{target_desktop}' not found in plan. Available: {available}")


@dataclass(frozen=True, slots=True)
class BuiltRestorePlan:
    """The planned restore plus the live windows no entry claimed for reuse."""

    execution_plan: RestoreExecutionPlan
    remaining_windows: list[LiveWindow]


def build_restore_execution_plan(
    plan: WorkspacePlan,
    *,
    close_existing: bool,
    diff_existing: bool,
    target_desktop: str | None,
    reusable_windows: list[LiveWindow],
) -> BuiltRestorePlan:
    from desktop_manager.visualization import competing_sibling_titles
    from desktop_manager.window_reuse import claim_reusable_window, describe_launch

    target_desktop_index = resolve_target_desktop_index(plan, target_desktop)
    substitutions = plan.substitutions()
    remaining_reusable_windows = list(reusable_windows)
    planned_desktops: list[PlannedDesktopExecution] = []

    for desktop_index, desktop in enumerate(plan.desktops, start=1):
        if target_desktop_index is not None and desktop_index != target_desktop_index:
            continue
        entry_steps: list[PlannedEntryExecution] = []
        for entry in desktop.launch:
            if entry.disabled:
                continue
            description = describe_launch(entry, substitutions)
            reusable_window = None
            if diff_existing and not close_existing:
                claim = claim_reusable_window(
                    entry,
                    remaining_reusable_windows,
                    substitutions,
                    target_desktop_number=desktop_index,
                    competing_titles=competing_sibling_titles(desktop.launch, entry),
                )
                reusable_window, remaining_reusable_windows = claim.window, claim.remaining
            if reusable_window is not None:
                entry_steps.append(
                    PlannedEntryExecution(
                        desktop=desktop,
                        desktop_index=desktop_index,
                        entry=entry,
                        description=description,
                        action_kind="reuse",
                        reusable_window=reusable_window,
                    )
                )
                continue
            entry_steps.append(
                PlannedEntryExecution(
                    desktop=desktop,
                    desktop_index=desktop_index,
                    entry=entry,
                    description=description,
                    action_kind="launch",
                )
            )
        planned_desktops.append(
            PlannedDesktopExecution(
                desktop=desktop,
                desktop_index=desktop_index,
                close_existing=close_existing,
                entry_steps=entry_steps,
            )
        )

    return BuiltRestorePlan(
        RestoreExecutionPlan(
            desktops=planned_desktops,
            target_desktop=target_desktop,
            target_desktop_index=target_desktop_index,
        ),
        remaining_reusable_windows,
    )
