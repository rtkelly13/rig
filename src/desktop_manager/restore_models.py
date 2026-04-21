from __future__ import annotations

from dataclasses import dataclass, field
from typing import Literal

from desktop_manager.models import DesktopPlan, LaunchEntry, LiveWindow


@dataclass(slots=True)
class PlannedEntryExecution:
    desktop: DesktopPlan
    desktop_index: int
    entry: LaunchEntry
    description: str
    action_kind: Literal["launch", "reuse"]
    reusable_window: LiveWindow | None = None


@dataclass(slots=True)
class PlannedDesktopExecution:
    desktop: DesktopPlan
    desktop_index: int
    close_existing: bool
    entry_steps: list[PlannedEntryExecution] = field(default_factory=list[PlannedEntryExecution])


@dataclass(slots=True)
class RestoreExecutionPlan:
    desktops: list[PlannedDesktopExecution] = field(default_factory=list[PlannedDesktopExecution])
    target_desktop: str | None = None
    target_desktop_index: int | None = None

    def render_actions(self) -> list[str]:
        actions: list[str] = []
        for desktop_step in self.desktops:
            actions.append(f"Desktop {desktop_step.desktop_index}: {desktop_step.desktop.name}")
            if desktop_step.close_existing:
                actions.append("  - close existing windows on this desktop")
            for entry_step in desktop_step.entry_steps:
                if entry_step.action_kind == "reuse" and entry_step.reusable_window is not None:
                    reuse_note = f"reuse window `{entry_step.entry.name}`"
                    if entry_step.reusable_window.desktop_number is not None:
                        reuse_note += f" from desktop {entry_step.reusable_window.desktop_number}"
                    actions.append(f"  - {reuse_note}")
                    continue
                actions.append(f"  - {entry_step.description}")
        return actions
