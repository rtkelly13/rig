"""Tests for IaC state reconciliation, drift detection, and convergence simulation.

Verifies strict segregation between:
1. Desired State (where things should be placed)
2. Observed State (where things are currently)
3. Detection of items that have changed (drift diff)
4. Reconciliation Plan and convergence simulation
"""

from __future__ import annotations

import pytest

from desktop_manager.display_guard import ShowState
from desktop_manager.models import (
    DesktopPlan,
    LaunchEntry,
    LiveWindow,
    PlacementLayout,
    PlacementSpec,
    Rect,
    WorkspacePlan,
)
from desktop_manager.state_reconcile import (
    DesiredDesktop,
    DesiredWindowEntry,
    DesiredWorkspaceState,
    DesktopCreationAction,
    DesktopItem,
    DesktopRenameAction,
    ObservedDesktop,
    ObservedWorkspaceState,
    detect_workspace_drift,
    plan_virtual_desktops,
    plan_workspace_reconciliation,
    simulate_alignment_convergence,
)

pytestmark = pytest.mark.ci

LEFT = PlacementSpec(screen=1, layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"))
RIGHT = PlacementSpec(screen=1, layout=PlacementLayout(mode="halves", slot=2, orientation="vertical"))
LEFT_RECT = Rect(0, 0, 1000, 1000)
RIGHT_RECT = Rect(1000, 0, 1000, 1000)
FULL_RECT = Rect(0, 0, 2000, 1000)


@pytest.fixture(autouse=True)
def one_monitor(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr("desktop_manager.win32.geometry.monitor_work_areas", lambda: [FULL_RECT])


def fake_target_rect(placement: PlacementSpec) -> Rect:
    return LEFT_RECT if placement.layout.slot == 1 else RIGHT_RECT


def test_desired_workspace_state_round_trip():
    plan = WorkspacePlan(
        desktops=[
            DesktopPlan(
                name="Work",
                launch=[
                    LaunchEntry(
                        name="Editor",
                        path=r"C:\Tools\editor.exe",
                        window_process_name="editor.exe",
                        window_title="Editor",
                        placement=LEFT,
                    )
                ],
            ),
            DesktopPlan(
                name="Admin",
                launch=[
                    LaunchEntry(
                        name="Terminal",
                        path=r"C:\Tools\term.exe",
                        window_process_name="term.exe",
                        placement=RIGHT,
                    )
                ],
            ),
        ],
        retired_desktop_names=["Scratch"],
    )

    desired = DesiredWorkspaceState.from_plan(plan)

    assert len(desired.desktops) == 2
    assert desired.desktops[0] == DesiredDesktop(index=1, name="Work")
    assert desired.desktops[1] == DesiredDesktop(index=2, name="Admin")
    assert len(desired.windows) == 2
    assert desired.windows[0].entry_name == "Editor"
    assert desired.windows[0].desktop_index == 1
    assert desired.windows[0].placement == LEFT
    assert desired.retired_desktops == ["Scratch"]

    rebuilt_plan = desired.to_plan()
    assert [d.name for d in rebuilt_plan.desktops] == ["Work", "Admin"]
    assert rebuilt_plan.retired_desktop_names == ["Scratch"]
    assert rebuilt_plan.desktops[0].launch[0].name == "Editor"


def test_desktop_drift_detection_create_rename_retire():
    target_names = ["Work", "Admin", "Review"]
    current_names = ["OldTemp", "admin", "Extra1", "Extra2"]
    retired_names = ["OldTemp"]

    drift = plan_virtual_desktops(target_names, retired_names=retired_names, current_names=current_names)

    assert drift.has_drift is True
    assert drift.to_retire == ["OldTemp"]
    # After retiring OldTemp: remaining are admin (index 1), Extra1 (index 2), Extra2 (index 3).
    # Desired: Work (1), Admin (2), Review (3).
    assert drift.to_rename == [
        DesktopRenameAction(index=1, current_name="admin", target_name="Work"),
        DesktopRenameAction(index=2, current_name="Extra1", target_name="Admin"),
        DesktopRenameAction(index=3, current_name="Extra2", target_name="Review"),
    ]
    assert drift.to_create == []


def test_desktop_drift_detection_creates_when_fewer():
    target_names = ["One", "Two", "Three"]
    current_names = ["One"]

    drift = plan_virtual_desktops(target_names, current_names=current_names)

    assert drift.has_drift is True
    assert drift.unchanged == [DesktopItem(index=1, name="One")]
    assert drift.to_create == [
        DesktopCreationAction(index=2, name="Two"),
        DesktopCreationAction(index=3, name="Three"),
    ]


def test_workspace_drift_detection_itemized_changes():
    desired = DesiredWorkspaceState(
        desktops=[
            DesiredDesktop(index=1, name="Dev"),
            DesiredDesktop(index=2, name="Comms"),
        ],
        windows=[
            DesiredWindowEntry(
                desktop_index=1,
                desktop_name="Dev",
                entry_name="Code",
                placement=LEFT,
                process_name="code.exe",
                window_title="VSCode",
            ),
            DesiredWindowEntry(
                desktop_index=2,
                desktop_name="Comms",
                entry_name="Chat",
                placement=RIGHT,
                process_name="chat.exe",
                window_title="ChatApp",
            ),
            DesiredWindowEntry(
                desktop_index=2,
                desktop_name="Comms",
                entry_name="Docs",
                placement=LEFT,
                process_name="docs.exe",
                window_title="BrowserDocs",
            ),
        ],
        retired_desktops=["OldDesktop"],
    )

    # Observed state:
    # Desktop 1 is named "OldDesktop" (should retire / rename)
    # Code is on Desktop 2 (wrong desktop) with RIGHT bounds (wrong slot) -> to_move_both
    # Chat is on Desktop 2 (correct desktop) with LEFT bounds (wrong slot) -> to_move_placement
    # Docs is missing
    # Extra unmanaged window exists
    observed = ObservedWorkspaceState(
        desktops=[
            ObservedDesktop(index=1, name="OldDesktop"),
            ObservedDesktop(index=2, name="Comms"),
        ],
        windows=[
            LiveWindow(
                hwnd=101,
                title="VSCode - repo",
                process_name="code.exe",
                desktop_number=2,
                bounds=RIGHT_RECT,
            ),
            LiveWindow(
                hwnd=102,
                title="ChatApp",
                process_name="chat.exe",
                desktop_number=2,
                bounds=LEFT_RECT,
            ),
            LiveWindow(
                hwnd=999,
                title="Spotify",
                process_name="spotify.exe",
                desktop_number=1,
                bounds=LEFT_RECT,
            ),
        ],
    )

    drift = detect_workspace_drift(desired, observed, target_rect_fn=fake_target_rect)

    assert drift.has_drift is True
    assert drift.has_desktop_drift is True
    assert drift.has_window_drift is True

    # Desktops changed
    assert drift.desktop_drift.to_retire == ["OldDesktop"]

    # Windows changed
    assert len(drift.window_drift.to_move_both) == 1
    assert drift.window_drift.to_move_both[0].entry.name == "Code"
    assert drift.window_drift.to_move_both[0].desktop_index == 1

    assert len(drift.window_drift.to_move_placement) == 1
    assert drift.window_drift.to_move_placement[0].entry.name == "Chat"

    assert len(drift.window_drift.missing) == 1
    assert drift.window_drift.missing[0].entry.name == "Docs"

    assert len(drift.window_drift.unmanaged_windows) == 1
    assert drift.window_drift.unmanaged_windows[0].hwnd == 999

    # changed_items property inspection
    changes = drift.changed_items
    assert any("Desktop to retire: 'OldDesktop'" in item for item in changes)
    assert any("Window to move desktop and slot: 'Code'" in item for item in changes)
    assert any("Window to move slot: 'Chat'" in item for item in changes)
    assert any("Missing window: 'Docs'" in item for item in changes)


def test_window_drift_skipped_for_foreground_and_minimized():
    desired = DesiredWorkspaceState(
        desktops=[DesiredDesktop(index=1, name="Work")],
        windows=[
            DesiredWindowEntry(
                desktop_index=1,
                desktop_name="Work",
                entry_name="App1",
                placement=LEFT,
                process_name="app1.exe",
                window_title="App1",
            ),
            DesiredWindowEntry(
                desktop_index=1,
                desktop_name="Work",
                entry_name="App2",
                placement=RIGHT,
                process_name="app2.exe",
                window_title="App2",
            ),
        ],
    )

    observed = ObservedWorkspaceState(
        desktops=[ObservedDesktop(index=1, name="Work")],
        windows=[
            LiveWindow(
                hwnd=201,
                title="App1",
                process_name="app1.exe",
                desktop_number=1,
                bounds=RIGHT_RECT,  # Needs moving, but is foreground
            ),
            LiveWindow(
                hwnd=202,
                title="App2",
                process_name="app2.exe",
                desktop_number=1,
                bounds=LEFT_RECT,  # Needs moving, but is minimized
            ),
        ],
        foreground_hwnd=201,
        show_states={201: ShowState.NORMAL, 202: ShowState.MINIMIZED},
    )

    drift = detect_workspace_drift(desired, observed, target_rect_fn=fake_target_rect)

    assert len(drift.window_drift.skipped) == 2
    assert drift.window_drift.total_actionable == 0


def test_convergence_simulation_invariant_zero_drift():
    """Verify the core IaC invariant: after simulating convergence, drift becomes zero for actionable items."""
    desired = DesiredWorkspaceState(
        desktops=[
            DesiredDesktop(index=1, name="Work"),
            DesiredDesktop(index=2, name="Admin"),
        ],
        windows=[
            DesiredWindowEntry(
                desktop_index=1,
                desktop_name="Work",
                entry_name="Fork",
                placement=LEFT,
                process_name="fork.exe",
                window_title="Fork",
            ),
            DesiredWindowEntry(
                desktop_index=2,
                desktop_name="Admin",
                entry_name="Terminal",
                placement=RIGHT,
                process_name="wt.exe",
                window_title="Terminal",
            ),
        ],
    )

    # Both windows are out of place: Fork is on desktop 2 (LEFT), Terminal is on desktop 1 (LEFT)
    observed = ObservedWorkspaceState(
        desktops=[
            ObservedDesktop(index=1, name="Personal"),
            ObservedDesktop(index=2, name="Admin"),
        ],
        windows=[
            LiveWindow(
                hwnd=10,
                title="Fork",
                process_name="fork.exe",
                desktop_number=2,
                bounds=LEFT_RECT,
            ),
            LiveWindow(
                hwnd=20,
                title="Terminal",
                process_name="wt.exe",
                desktop_number=1,
                bounds=LEFT_RECT,
            ),
        ],
    )

    recon_plan = plan_workspace_reconciliation(desired, observed, target_rect_fn=fake_target_rect)
    assert recon_plan.has_drift is True
    assert len(recon_plan.changed_items) > 0

    converged = simulate_alignment_convergence(observed, recon_plan, target_rect_fn=fake_target_rect)

    # Invariant check: Desktops converged to desired names
    assert [d.name for d in converged.desktops] == ["Work", "Admin"]

    # Invariant check: Re-inspecting converged state against desired state yields ZERO actionable drift
    post_drift = detect_workspace_drift(desired, converged, target_rect_fn=fake_target_rect)
    assert post_drift.has_desktop_drift is False
    assert len(post_drift.window_drift.to_move_desktop) == 0
    assert len(post_drift.window_drift.to_move_placement) == 0
    assert len(post_drift.window_drift.to_move_both) == 0
    assert len(post_drift.window_drift.in_place) == 2
    assert post_drift.window_drift.has_drift is False
    assert post_drift.has_drift is False
