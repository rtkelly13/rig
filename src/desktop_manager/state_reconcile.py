"""Declarative state reconciliation and drift detection for virtual desktops and windows (IaC).

Segregates:
1. Where things should be placed (DesiredWorkspaceState)
2. Where things are currently (ObservedWorkspaceState)
3. Detection of items that have changed (WorkspaceDrift)
4. How to align them (WorkspaceReconciliationPlan)
"""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import dataclass, field, replace

from desktop_manager.align import AlignContext, AlignDecision, AlignOutcome, decide, match_plan_windows
from desktop_manager.desktop_reconcile import (
    DesktopCreationAction,
    DesktopItem,
    DesktopReconciliationPlan,
    DesktopReconciliationResult,
    DesktopRenameAction,
    plan_virtual_desktops,
)
from desktop_manager.display_guard import ShowState
from desktop_manager.models import DesktopPlan, LaunchEntry, LiveWindow, PlacementSpec, Rect, WorkspacePlan
from desktop_manager.placement import format_placement

__all__ = [
    "DesktopCreationAction",
    "DesktopItem",
    "DesktopReconciliationPlan",
    "DesktopReconciliationResult",
    "DesktopRenameAction",
    "DesiredDesktop",
    "DesiredWindowEntry",
    "DesiredWorkspaceState",
    "ObservedDesktop",
    "ObservedWorkspaceState",
    "WindowDrift",
    "WorkspaceDrift",
    "WorkspaceReconciliationPlan",
    "detect_workspace_drift",
    "plan_virtual_desktops",
    "plan_workspace_reconciliation",
    "simulate_alignment_convergence",
]


# --- 1. Desired State (Where things should be placed) ---


@dataclass(frozen=True, slots=True)
class DesiredDesktop:
    """Declared virtual desktop specification."""

    index: int
    name: str


@dataclass(frozen=True, slots=True)
class DesiredWindowEntry:
    """Declared window/application placement specification."""

    desktop_index: int
    desktop_name: str
    entry_name: str
    placement: PlacementSpec | None = None
    process_name: str | None = None
    window_title: str | None = None
    entry_type: str = "app"
    disabled: bool = False


@dataclass(frozen=True, slots=True)
class DesiredWorkspaceState:
    """Declarative specification of where desktops and windows should be placed."""

    desktops: list[DesiredDesktop]
    windows: list[DesiredWindowEntry]
    retired_desktops: list[str] = field(default_factory=list)

    @classmethod
    def from_plan(cls, plan: WorkspacePlan) -> DesiredWorkspaceState:
        desktops: list[DesiredDesktop] = []
        windows: list[DesiredWindowEntry] = []
        for index, desktop in enumerate(plan.desktops, start=1):
            desktops.append(DesiredDesktop(index=index, name=desktop.name))
            for entry in desktop.launch:
                windows.append(
                    DesiredWindowEntry(
                        desktop_index=index,
                        desktop_name=desktop.name,
                        entry_name=entry.name,
                        placement=entry.placement,
                        process_name=entry.window_process_name,
                        window_title=entry.window_title,
                        entry_type=entry.type,
                        disabled=entry.disabled,
                    )
                )
        return cls(desktops=desktops, windows=windows, retired_desktops=list(plan.retired_desktop_names))

    def to_plan(self) -> WorkspacePlan:
        desktop_map: dict[str, list[LaunchEntry]] = {d.name: [] for d in self.desktops}
        for w in self.windows:
            if w.desktop_name in desktop_map:
                desktop_map[w.desktop_name].append(
                    LaunchEntry(
                        name=w.entry_name,
                        path=r"C:\Windows\notepad.exe",
                        window_process_name=w.process_name or "",
                        window_title=w.window_title,
                        placement=w.placement,
                        type=w.entry_type,
                        disabled=w.disabled,
                    )
                )
        return WorkspacePlan(
            desktops=[DesktopPlan(name=d.name, launch=desktop_map[d.name]) for d in self.desktops],
            retired_desktop_names=self.retired_desktops,
        )


# --- 2. Observed State (Where things are currently) ---


@dataclass(frozen=True, slots=True)
class ObservedDesktop:
    """Observed live virtual desktop."""

    index: int
    name: str


@dataclass(frozen=True, slots=True)
class ObservedWorkspaceState:
    """Live snapshot of virtual desktops and windows."""

    desktops: list[ObservedDesktop]
    windows: list[LiveWindow]
    foreground_hwnd: int | None = None
    show_states: dict[int, ShowState] = field(default_factory=dict)

    @property
    def desktop_count(self) -> int:
        return len(self.desktops)

    @property
    def desktop_names(self) -> list[str]:
        return [d.name for d in self.desktops]


# --- 3. Detection of items that have changed (Drift & Diff Detection) ---


@dataclass(frozen=True, slots=True)
class WindowDrift:
    """Segregated drift detection across all window placements."""

    to_move_desktop: list[AlignDecision] = field(default_factory=list)
    to_move_placement: list[AlignDecision] = field(default_factory=list)
    to_move_both: list[AlignDecision] = field(default_factory=list)
    in_place: list[AlignDecision] = field(default_factory=list)
    missing: list[AlignDecision] = field(default_factory=list)
    skipped: list[AlignDecision] = field(default_factory=list)
    unmanaged_windows: list[LiveWindow] = field(default_factory=list)

    @property
    def has_drift(self) -> bool:
        return bool(self.to_move_desktop or self.to_move_placement or self.to_move_both)

    @property
    def total_actionable(self) -> int:
        return len(self.to_move_desktop) + len(self.to_move_placement) + len(self.to_move_both)


@dataclass(frozen=True, slots=True)
class WorkspaceDrift:
    """Itemized detection of all changed components between desired and observed state."""

    desktop_drift: DesktopReconciliationPlan
    window_drift: WindowDrift

    @property
    def has_drift(self) -> bool:
        return self.desktop_drift.has_drift or self.window_drift.has_drift

    @property
    def has_desktop_drift(self) -> bool:
        return self.desktop_drift.has_drift

    @property
    def has_window_drift(self) -> bool:
        return self.window_drift.has_drift

    @property
    def changed_items(self) -> list[str]:
        """Explicit detection list naming each item that has changed or drifted."""
        changes: list[str] = []
        for d in self.desktop_drift.to_retire:
            changes.append(f"Desktop to retire: '{d}'")
        for c in self.desktop_drift.to_create:
            changes.append(f"Desktop to create: index {c.index} '{c.name}'")
        for r in self.desktop_drift.to_rename:
            changes.append(f"Desktop to rename: index {r.index} '{r.current_name}' -> '{r.target_name}'")
        for w in self.window_drift.to_move_both:
            curr_d = str(w.window.desktop_number) if w.window and w.window.desktop_number is not None else "?"
            hwnd = str(w.window.hwnd) if w.window else "?"
            changes.append(
                f"Window to move desktop and slot: '{w.entry.name}' [hwnd {hwnd}] "
                f"(desktop {curr_d} -> {w.desktop_index})"
            )
        for w in self.window_drift.to_move_desktop:
            curr_d = str(w.window.desktop_number) if w.window and w.window.desktop_number is not None else "?"
            hwnd = str(w.window.hwnd) if w.window else "?"
            changes.append(
                f"Window to move desktop: '{w.entry.name}' [hwnd {hwnd}] (desktop {curr_d} -> {w.desktop_index})"
            )
        for w in self.window_drift.to_move_placement:
            hwnd = str(w.window.hwnd) if w.window else "?"
            placement_desc = format_placement(w.entry.placement) if w.entry.placement else "?"
            changes.append(
                f"Window to move slot: '{w.entry.name}' [hwnd {hwnd}] "
                f"on desktop {w.desktop_index} (-> {placement_desc})"
            )
        for m in self.window_drift.missing:
            changes.append(f"Missing window: '{m.entry.name}' on desktop {m.desktop_index} ('{m.desktop_name}')")
        return changes


def detect_workspace_drift(
    desired: DesiredWorkspaceState,
    observed: ObservedWorkspaceState,
    *,
    target_rect_fn: Callable[[PlacementSpec], Rect],
) -> WorkspaceDrift:
    """Pure inspection comparing Desired vs Observed state to detect all items that have changed."""
    target_desktop_names = [d.name for d in desired.desktops]
    desktop_drift = plan_virtual_desktops(
        target_desktop_names,
        retired_names=desired.retired_desktops,
        current_names=observed.desktop_names,
    )

    plan = desired.to_plan()
    context = AlignContext(
        desktop_count=observed.desktop_count,
        target_rect=target_rect_fn,
        show_states=observed.show_states,
        foreground_hwnd=observed.foreground_hwnd,
    )

    matches = match_plan_windows(plan, observed.windows)
    claimed_hwnds = {m.window.hwnd for m in matches if m.window is not None}
    unmanaged_windows = [w for w in observed.windows if w.hwnd not in claimed_hwnds]

    to_move_desktop: list[AlignDecision] = []
    to_move_placement: list[AlignDecision] = []
    to_move_both: list[AlignDecision] = []
    in_place: list[AlignDecision] = []
    missing: list[AlignDecision] = []
    skipped: list[AlignDecision] = []

    for match in matches:
        decision = decide(match, context)
        if decision.outcome is AlignOutcome.IN_PLACE:
            in_place.append(decision)
        elif decision.outcome is AlignOutcome.MISSING:
            missing.append(decision)
        elif decision.outcome is AlignOutcome.SKIPPED:
            skipped.append(decision)
        elif decision.outcome is AlignOutcome.MOVE:
            if decision.move_desktop and decision.move_placement:
                to_move_both.append(decision)
            elif decision.move_desktop:
                to_move_desktop.append(decision)
            elif decision.move_placement:
                to_move_placement.append(decision)

    window_drift = WindowDrift(
        to_move_desktop=to_move_desktop,
        to_move_placement=to_move_placement,
        to_move_both=to_move_both,
        in_place=in_place,
        missing=missing,
        skipped=skipped,
        unmanaged_windows=unmanaged_windows,
    )

    return WorkspaceDrift(desktop_drift=desktop_drift, window_drift=window_drift)


# --- 4. How to align them (Reconciliation Plan & Convergence Simulation) ---


@dataclass(frozen=True, slots=True)
class WorkspaceReconciliationPlan:
    """Ordered, deterministic reconciliation plan to converge observed state to desired state."""

    desired: DesiredWorkspaceState
    observed: ObservedWorkspaceState
    drift: WorkspaceDrift

    @property
    def has_drift(self) -> bool:
        return self.drift.has_drift

    @property
    def changed_items(self) -> list[str]:
        return self.drift.changed_items


def plan_workspace_reconciliation(
    desired: DesiredWorkspaceState,
    observed: ObservedWorkspaceState,
    *,
    target_rect_fn: Callable[[PlacementSpec], Rect],
) -> WorkspaceReconciliationPlan:
    """Calculate the complete reconciliation plan to align observed state with desired state."""
    drift = detect_workspace_drift(desired, observed, target_rect_fn=target_rect_fn)
    return WorkspaceReconciliationPlan(desired=desired, observed=observed, drift=drift)


def simulate_alignment_convergence(
    observed: ObservedWorkspaceState,
    plan: WorkspaceReconciliationPlan,
    *,
    target_rect_fn: Callable[[PlacementSpec], Rect],
) -> ObservedWorkspaceState:
    """Pure simulation of applying the alignment actions to observed state.

    Convergence transitions:
    1. Retires obsolete desktops.
    2. Creates missing desktops up to target count.
    3. Renames desktops to match target names.
    4. Moves actionable windows to their target desktops and target bounds.
    5. Leaves skipped, missing, and unmanaged windows unchanged.
    """
    target_desktops = plan.desired.desktops
    converged_desktops: list[ObservedDesktop] = [ObservedDesktop(index=d.index, name=d.name) for d in target_desktops]

    actionable_moves: dict[int, AlignDecision] = {}
    for d in (
        plan.drift.window_drift.to_move_desktop
        + plan.drift.window_drift.to_move_placement
        + plan.drift.window_drift.to_move_both
    ):
        if d.window is not None:
            actionable_moves[d.window.hwnd] = d

    converged_windows: list[LiveWindow] = []
    for window in observed.windows:
        if window.hwnd in actionable_moves:
            decision = actionable_moves[window.hwnd]
            target_d = decision.desktop_index if decision.move_desktop else window.desktop_number
            target_b = (
                target_rect_fn(decision.entry.placement)
                if decision.move_placement and decision.entry.placement is not None
                else window.bounds
            )
            target_placement = decision.entry.placement if decision.move_placement else window.inferred_placement
            converged_windows.append(
                replace(
                    window,
                    desktop_number=target_d,
                    bounds=target_b,
                    inferred_placement=target_placement,
                )
            )
        else:
            converged_windows.append(window)

    return ObservedWorkspaceState(
        desktops=converged_desktops,
        windows=converged_windows,
        foreground_hwnd=observed.foreground_hwnd,
        show_states=dict(observed.show_states),
    )
