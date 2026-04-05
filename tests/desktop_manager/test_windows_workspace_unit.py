import json
import sys
from pathlib import Path
from types import SimpleNamespace
from typing import Any, cast

import pytest

from desktop_manager.windows_workspace import (
    SAMPLE_PLAN_TEMPLATE_PATH,
    DesktopPlan,
    LaunchEntry,
    LiveWindow,
    PlacementLayout,
    PlacementSpec,
    Rect,
    WindowSnapshot,
    WorkspacePlan,
    adjust_rect_for_window_frame,
    apply_second_pass_placements,
    apply_window_placement,
    build_bespoke_machine_plan,
    build_launch_entries_for_desktop,
    build_sample_plan,
    capture_current_desktop_plan,
    captured_window_match_score,
    choose_best_window_handle,
    collect_desktop_plans,
    current_desktop_status,
    current_workspace_status,
    is_window_target_confirmed,
    load_sample_plan_template,
    monitor_work_area_by_number,
    parse_plan_json,
    placement_rect_for,
    primary_monitor_work_area,
    render_planned_workspace_visualizer,
    render_workspace_diff,
    reusable_window_match_score,
    validate_plan,
    validate_plan_structure,
    verify_plan,
)
from tests.assertions import assert_deep_equal


def test_build_sample_plan_creates_workspace_terminals(tmp_path: Path):
    plan = build_sample_plan(tmp_path, terminal_count=2)
    expected = build_sample_plan(tmp_path, terminal_count=2)

    assert_deep_equal(plan, expected)


def test_build_launch_entries_for_first_desktop_converts_terminals(tmp_path: Path):
    windows = [
        WindowSnapshot(title="Open Terminal", process_name="WindowsTerminal.exe", exe_path=r"C:\wt.exe"),
        WindowSnapshot(title="Obsidian", process_name="Obsidian.exe", exe_path=r"C:\Obsidian.exe"),
    ]

    entries = build_launch_entries_for_desktop(windows, desktop_number=1, workspace=tmp_path)
    expected = [
        LaunchEntry(
            name="Workspace Terminal 1",
            type="terminal",
            cwd="{workspace}",
            command="opencode",
            shell="wt-pwsh",
            window_title="Workspace Terminal 1",
            placement=PlacementSpec(screen=2, layout=PlacementLayout(mode="thirds", slot=1)),
            window_process_name="WindowsTerminal.exe",
            notes="Generated from captured terminal window: Open Terminal",
        ),
        LaunchEntry(
            name="Obsidian",
            type="app",
            path=r"C:\Obsidian.exe",
            notes=("Captured from the current desktop state. Add args if this app needs a project, URL, or profile."),
        ),
    ]

    assert_deep_equal(entries, expected)


def test_current_workspace_status_collects_windows(monkeypatch):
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

    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.switch_leftmost", lambda _steps: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.move_right", lambda _steps: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.time.sleep", lambda _seconds: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.is_window_on_current_desktop", lambda _hwnd: True)

    def fake_list_current_desktop_windows():
        value = windows_by_desktop[index["value"]]
        index["value"] += 1
        return value

    monkeypatch.setattr(
        "desktop_manager.windows_workspace.list_current_desktop_windows", fake_list_current_desktop_windows
    )

    plan = current_workspace_status(desktop_count=2)
    expected = parse_plan_json(
        json.dumps(
            {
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
        )
    )

    assert [desktop.to_dict() for desktop in plan.desktops] == [desktop.to_dict() for desktop in expected.desktops]


def test_collect_desktop_plans_walks_desktops_once_and_builds_each(monkeypatch):
    built: list[int] = []

    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.switch_leftmost", lambda _steps: built.append(0))
    monkeypatch.setattr("desktop_manager.windows_workspace.move_right", lambda _steps: built.append(-1))
    monkeypatch.setattr("desktop_manager.windows_workspace.time.sleep", lambda _seconds: None)

    desktops = collect_desktop_plans(3, lambda desktop_number: DesktopPlan(name=f"Desktop {desktop_number}"))

    assert [desktop.name for desktop in desktops] == ["Desktop 1", "Desktop 2", "Desktop 3"]
    assert built == [0, -1, -1, 0]


def test_capture_current_desktop_plan_builds_launchers_from_current_windows(monkeypatch, tmp_path: Path):
    windows = [WindowSnapshot(title="Open Terminal", process_name="WindowsTerminal.exe", exe_path=r"C:\wt.exe")]

    monkeypatch.setattr("desktop_manager.windows_workspace.list_current_desktop_windows", lambda: windows)

    desktop = capture_current_desktop_plan(1, tmp_path, desktop_name="Work")

    assert desktop.name == "Work"
    assert desktop.captured_windows == windows
    assert [entry.name for entry in desktop.launch] == ["Workspace Terminal 1"]


def test_current_desktop_status_uses_current_windows(monkeypatch):
    windows = [WindowSnapshot(title="Slack", process_name="slack.exe")]

    monkeypatch.setattr("desktop_manager.windows_workspace.list_current_desktop_windows", lambda: windows)

    desktop = current_desktop_status(desktop_name="Admin")

    assert desktop == DesktopPlan(name="Admin", captured_windows=windows)


def test_list_current_desktop_windows_filters_other_desktops(monkeypatch):
    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)

    fake_win32gui = SimpleNamespace(
        EnumWindows=lambda callback, lparam: (callback(10, lparam), callback(20, lparam)),
        IsWindowVisible=lambda _hwnd: True,
        GetWindowText=lambda hwnd: {10: "Chrome", 20: "Slack"}[hwnd],
        GetWindowLong=lambda _hwnd, _index: 0,
        GetClassName=lambda _hwnd: "Window",
        GetWindowRect=lambda hwnd: {10: (100, 0, 200, 100), 20: (0, 0, 100, 100)}[hwnd],
    )

    fake_win32process = SimpleNamespace(GetWindowThreadProcessId=lambda hwnd: (1, {10: 100, 20: 200}[hwnd]))
    fake_win32con = SimpleNamespace(GWL_EXSTYLE=0, WS_EX_TOOLWINDOW=1)

    monkeypatch.setitem(__import__("sys").modules, "win32gui", fake_win32gui)
    monkeypatch.setitem(__import__("sys").modules, "win32process", fake_win32process)
    monkeypatch.setitem(__import__("sys").modules, "win32con", fake_win32con)
    monkeypatch.setattr("desktop_manager.windows_workspace.is_window_on_current_desktop", lambda hwnd: hwnd == 10)
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.get_process_details",
        lambda pid: ({100: ("chrome.exe", r"C:\chrome.exe"), 200: ("slack.exe", r"C:\slack.exe")}[pid]),
    )
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.monitor_display_areas",
        lambda: [
            SimpleNamespace(screen_number=1, bounds=Rect(left=0, top=0, width=100, height=100)),
            SimpleNamespace(screen_number=2, bounds=Rect(left=100, top=0, width=100, height=100)),
            SimpleNamespace(screen_number=3, bounds=Rect(left=200, top=0, width=100, height=100)),
        ],
    )

    from desktop_manager.windows_workspace import list_current_desktop_windows

    windows = list_current_desktop_windows()

    assert [window.title for window in windows] == ["Chrome"]
    assert windows[0].screen_number == 2


def test_screen_number_for_window_uses_window_center(monkeypatch):
    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.monitor_display_areas",
        lambda: [
            SimpleNamespace(screen_number=1, bounds=Rect(left=0, top=0, width=100, height=100)),
            SimpleNamespace(screen_number=2, bounds=Rect(left=100, top=0, width=100, height=100)),
            SimpleNamespace(screen_number=3, bounds=Rect(left=200, top=0, width=100, height=100)),
        ],
    )

    fake_win32gui = SimpleNamespace(GetWindowRect=lambda _hwnd: (120, 10, 180, 90))
    monkeypatch.setitem(__import__("sys").modules, "win32gui", fake_win32gui)

    from desktop_manager.windows_workspace import screen_number_for_window

    assert screen_number_for_window(10) == 2


def test_infer_placement_for_window_matches_known_layout(monkeypatch):
    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.monitor_display_areas",
        lambda: [SimpleNamespace(screen_number=1, bounds=Rect(left=0, top=0, width=300, height=120))],
    )

    fake_win32gui = SimpleNamespace(GetWindowRect=lambda _hwnd: (100, 0, 200, 120))
    monkeypatch.setitem(__import__("sys").modules, "win32gui", fake_win32gui)

    from desktop_manager.windows_workspace import infer_placement_for_window

    placement = infer_placement_for_window(10)

    assert placement is not None
    assert placement.to_dict() == {"screen": 1, "layout": {"mode": "thirds", "slot": 2}}


def test_load_sample_plan_template_creates_generic_layout(tmp_path: Path):
    plan = load_sample_plan_template(tmp_path)

    assert {
        "desktop_names": [desktop.name for desktop in plan.desktops],
        "work_entries": [entry.name for entry in plan.desktops[0].launch],
        "work_entry_types": [entry.type for entry in plan.desktops[0].launch],
        "admin_entries": [entry.name for entry in plan.desktops[1].launch],
        "browser_profile": plan.desktops[0].launch[1].args,
        "workspace": plan.workspace,
    } == {
        "desktop_names": ["Work", "Admin"],
        "work_entries": ["Terminal A", "Browser", "Editor"],
        "work_entry_types": ["terminal", "app", "app"],
        "admin_entries": ["Mail", "Chat"],
        "browser_profile": ["--profile-directory=Default"],
        "workspace": str(tmp_path),
    }


def test_build_bespoke_machine_plan_loads_repo_template(tmp_path: Path):
    plan = build_bespoke_machine_plan(tmp_path)

    chrome_entries = [entry for entry in plan.desktops[0].launch if entry.name.startswith("Chrome - ")]
    assert {
        "desktop_names": [desktop.name for desktop in plan.desktops],
        "work_terminal_names": [entry.name for entry in plan.desktops[0].launch if entry.type == "terminal"],
        "admin_entries": [entry.name for entry in plan.desktops[1].launch],
        "personal_entries": [entry.name for entry in plan.desktops[2].launch],
        "chrome_entries": [{"name": entry.name, "profile": entry.args[-1]} for entry in chrome_entries],
    } == {
        "desktop_names": ["Work", "Admin", "Personal"],
        "work_terminal_names": [
            "Workspace Terminal 1",
            "Workspace Terminal 2",
            "Workspace Terminal 3",
            "Workspace Terminal 4",
            "Workspace Terminal 5",
        ],
        "admin_entries": [
            "1Password",
            "Microsoft Teams Standup",
            "Slack",
            "Chrome - Work Profile",
            "Chrome - Work Profile 2",
        ],
        "personal_entries": ["Obsidian Vault", "Personal Terminal", "Personal Browser", "VS Code Workspace"],
        "chrome_entries": [
            {"name": "Chrome - Default Profile", "profile": "--profile-directory=Default"},
            {"name": "Chrome - Ryan Profile", "profile": "--profile-directory=Profile 1"},
        ],
    }


def test_apply_window_placement_uses_title_lookup(monkeypatch):
    from desktop_manager.windows_workspace import LaunchEntry

    calls: list[tuple[int, Rect]] = []

    def fake_wait_for_window_by_title(title: str, timeout_seconds: float = 10.0, *, exact: bool = False) -> int:
        del title, timeout_seconds, exact
        return 42

    def fake_placement_rect_for(placement: PlacementSpec) -> Rect:
        del placement
        return Rect(left=0, top=0, width=100, height=200)

    def fake_move_window(hwnd: int, rect: Rect) -> None:
        calls.append((hwnd, rect))

    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.wait_for_window_by_title", fake_wait_for_window_by_title)
    monkeypatch.setattr("desktop_manager.windows_workspace.placement_rect_for", fake_placement_rect_for)
    monkeypatch.setattr("desktop_manager.windows_workspace.move_window", fake_move_window)

    entry = LaunchEntry(
        name="Workspace Terminal 1",
        type="terminal",
        shell="pwsh",
        window_title="Workspace Terminal 1",
        placement=PlacementSpec(screen=2, layout=PlacementLayout(mode="thirds", slot=1)),
    )

    result = apply_window_placement(entry)

    assert result is True
    assert calls == [(42, Rect(left=0, top=0, width=100, height=200))]


def test_adjust_rect_for_window_frame_compensates_extended_frame(monkeypatch):
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.window_bounds",
        lambda _hwnd: Rect(left=100, top=100, width=800, height=600),
    )
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.extended_frame_bounds",
        lambda _hwnd: Rect(left=108, top=108, width=784, height=584),
    )

    adjusted = adjust_rect_for_window_frame(10, Rect(left=0, top=0, width=1920, height=1080))

    assert adjusted == Rect(left=-8, top=-8, width=1936, height=1096)


def test_apply_window_placement_falls_back_to_process_lookup(monkeypatch):
    from desktop_manager.windows_workspace import LaunchEntry

    calls: list[tuple[int, Rect]] = []

    def fake_wait_for_window_by_title(title: str, timeout_seconds: float = 10.0, *, exact: bool = False) -> None:
        del title, timeout_seconds, exact

    def fake_wait_for_window_by_process(
        process_name: str,
        timeout_seconds: float = 10.0,
        *,
        target_placement: PlacementSpec | None = None,
    ) -> int:
        del process_name, timeout_seconds, target_placement
        return 99

    def fake_rect_for(placement: PlacementSpec) -> Rect:
        del placement
        return Rect(left=1, top=2, width=3, height=4)

    def fake_move(hwnd: int, rect: Rect) -> None:
        calls.append((hwnd, rect))

    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.wait_for_window_by_title", fake_wait_for_window_by_title)
    monkeypatch.setattr("desktop_manager.windows_workspace.wait_for_window_by_process", fake_wait_for_window_by_process)
    monkeypatch.setattr("desktop_manager.windows_workspace.placement_rect_for", fake_rect_for)
    monkeypatch.setattr("desktop_manager.windows_workspace.move_window", fake_move)

    entry = LaunchEntry(
        name="Slack",
        type="app",
        placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="thirds", slot=1)),
        window_process_name="slack.exe",
    )

    assert apply_window_placement(entry) is True
    assert calls == [(99, Rect(left=1, top=2, width=3, height=4))]


def test_choose_best_window_handle_prefers_target_overlap(monkeypatch):
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.window_bounds",
        lambda hwnd: {
            10: Rect(left=0, top=0, width=300, height=300),
            20: Rect(left=300, top=0, width=300, height=300),
        }[hwnd],
    )
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.placement_rect_for",
        lambda _placement: Rect(left=300, top=0, width=300, height=300),
    )

    chosen = choose_best_window_handle([10, 20], PlacementSpec(screen=1, layout=PlacementLayout(mode="full", slot=1)))

    assert chosen == 20


def test_placement_rect_for_terminal_layout(monkeypatch):
    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)

    def fake_monitor_work_area_by_number(*args):
        del args
        return Rect(left=0, top=0, width=1920, height=1080)

    monkeypatch.setattr(
        "desktop_manager.windows_workspace.monitor_work_area_by_number", fake_monitor_work_area_by_number
    )

    assert placement_rect_for(PlacementSpec(screen=2, layout=PlacementLayout(mode="thirds", slot=1))) == Rect(
        left=0,
        top=0,
        width=640,
        height=1080,
    )
    assert placement_rect_for(
        PlacementSpec(
            screen=2,
            layout=PlacementLayout(mode="thirds", slot=2),
            subdivide=PlacementLayout(mode="halves", slot=1, orientation="horizontal"),
        )
    ) == Rect(left=640, top=0, width=640, height=540)
    assert placement_rect_for(
        PlacementSpec(
            screen=2,
            layout=PlacementLayout(mode="thirds", slot=2),
            subdivide=PlacementLayout(mode="halves", slot=2, orientation="horizontal"),
        )
    ) == Rect(left=640, top=540, width=640, height=540)
    assert placement_rect_for(PlacementSpec(screen=2, layout=PlacementLayout(mode="thirds", slot=3))) == Rect(
        left=1280,
        top=0,
        width=640,
        height=1080,
    )
    assert placement_rect_for(PlacementSpec(screen=3, layout=PlacementLayout(mode="quarters", slot=3))) == Rect(
        left=960,
        top=540,
        width=960,
        height=540,
    )
    assert placement_rect_for(
        PlacementSpec(screen=2, layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"))
    ) == Rect(left=0, top=0, width=960, height=1080)
    assert placement_rect_for(
        PlacementSpec(
            screen=1,
            layout=PlacementLayout(mode="thirds", slot=1),
            subdivide=PlacementLayout(mode="halves", slot=2, orientation="horizontal"),
        )
    ) == Rect(left=0, top=540, width=640, height=540)


def test_monitor_work_area_by_number_returns_sorted_screen(monkeypatch):
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.monitor_work_areas",
        lambda: [
            Rect(left=-1600, top=0, width=1600, height=900),
            Rect(left=0, top=0, width=1920, height=1080),
            Rect(left=1920, top=0, width=1920, height=1080),
        ],
    )

    assert monitor_work_area_by_number(1) == Rect(left=-1600, top=0, width=1600, height=900)
    assert monitor_work_area_by_number(2) == Rect(left=0, top=0, width=1920, height=1080)
    assert monitor_work_area_by_number(3) == Rect(left=1920, top=0, width=1920, height=1080)


def test_primary_monitor_work_area_uses_monitor_work_rect(monkeypatch):
    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)

    import sys

    def fake_monitor_from_point(*args):
        del args
        return "monitor-1"

    def fake_get_monitor_info(*args):
        del args
        return {"Work": (100, 50, 2020, 1130)}

    fake_win32api = type(
        "FakeWin32Api",
        (),
        {
            "MonitorFromPoint": staticmethod(fake_monitor_from_point),
            "GetMonitorInfo": staticmethod(fake_get_monitor_info),
        },
    )
    fake_win32con = type("FakeWin32Con", (), {"MONITOR_DEFAULTTOPRIMARY": 1})

    monkeypatch.setitem(sys.modules, "win32api", fake_win32api)
    monkeypatch.setitem(sys.modules, "win32con", fake_win32con)

    assert primary_monitor_work_area() == Rect(left=100, top=50, width=1920, height=1080)


def test_validate_plan_accepts_bespoke_machine_plan(tmp_path: Path):
    plan = build_bespoke_machine_plan(tmp_path)

    assert validate_plan(plan) == []


def test_validate_plan_reports_invalid_entries():
    from desktop_manager.windows_workspace import DesktopPlan, LaunchEntry, WorkspacePlan

    plan = WorkspacePlan(
        desktops=[
            DesktopPlan(
                name="Work",
                launch=[
                    LaunchEntry(name="Broken Terminal", type="terminal", cwd="{workspace}"),
                    LaunchEntry(name="Broken App", type="app"),
                    LaunchEntry(
                        name="Bad Placement",
                        type="app",
                        path=r"C:\tool.exe",
                        placement=PlacementSpec(screen=0, layout=PlacementLayout(mode="halves", slot=3)),
                    ),
                ],
            ),
            DesktopPlan(name="Work", launch=[LaunchEntry(name="Broken App", type="app")]),
        ]
    )

    assert validate_plan(plan) == [
        "Work/Broken Terminal: terminal missing command",
        "Work/Broken App: app missing path",
        "Work/Bad Placement: placement screen must be >= 1",
        "Work/Bad Placement: halves slot must be 1 or 2",
        "Work/Bad Placement: halves orientation must be vertical or horizontal",
        "Duplicate desktop name: Work",
        "Work/Broken App: app missing path",
    ]


def test_validate_plan_structure_accepts_full_coverage(tmp_path: Path):
    plan = build_bespoke_machine_plan(tmp_path)

    assert validate_plan_structure(plan, expected_screen_count=3) == []


def test_validate_plan_structure_reports_empty_space_and_empty_screens():
    from desktop_manager.windows_workspace import DesktopPlan, LaunchEntry, WorkspacePlan

    plan = WorkspacePlan(
        desktops=[
            DesktopPlan(
                name="Sparse",
                launch=[
                    LaunchEntry(
                        name="One Window",
                        type="app",
                        path=r"C:\tool.exe",
                        placement=PlacementSpec(
                            screen=1,
                            layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
                        ),
                    )
                ],
            ),
            DesktopPlan(name="Empty", launch=[]),
        ]
    )

    assert validate_plan_structure(plan, expected_screen_count=2) == [
        "Sparse: screen 2 is empty",
        "Sparse: screen 1 leaves 50.0% empty",
        "Empty: virtual desktop is empty",
    ]


def test_validate_plan_structure_strict_reports_overlap(tmp_path: Path):
    plan = build_bespoke_machine_plan(tmp_path)

    assert validate_plan_structure(plan, expected_screen_count=3, strict=True) == []


def test_parse_plan_json_verifies_sample_plan(tmp_path: Path):
    sample_text = SAMPLE_PLAN_TEMPLATE_PATH.read_text(encoding="utf-8")

    plan = parse_plan_json(sample_text, source="sample")
    plan.workspace = str(tmp_path)

    assert verify_plan(plan, source="sample", expected_screen_count=2) is plan


def test_parse_plan_json_rejects_invalid_plan():
    raw_text = json.dumps(
        {
            "desktops": [
                {
                    "name": "Broken",
                    "launch": [
                        {"name": "Terminal", "type": "terminal", "cwd": "{workspace}"},
                    ],
                }
            ]
        }
    )

    try:
        verify_plan(parse_plan_json(raw_text, source="broken"), source="broken")
    except ValueError as err:
        assert "terminal missing command" in str(err)
    else:
        msg = "expected ValueError"
        raise AssertionError(msg)


@pytest.mark.skipif(sys.platform != "win32", reason="Windows path parsing required")
def test_captured_window_match_score_prefers_screen_and_layout_match(tmp_path: Path):
    entry = LaunchEntry(
        name="Chrome - Default Profile",
        type="app",
        path=r"C:\Program Files\Google\Chrome\Application\chrome.exe",
        placement=PlacementSpec(screen=2, layout=PlacementLayout(mode="thirds", slot=2)),
    )
    matching_window = WindowSnapshot(
        title="Docs",
        process_name="chrome.exe",
        screen_number=2,
        inferred_placement=PlacementSpec(screen=2, layout=PlacementLayout(mode="thirds", slot=2)),
    )
    wrong_screen_window = WindowSnapshot(
        title="Docs",
        process_name="chrome.exe",
        screen_number=1,
        inferred_placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="thirds", slot=2)),
    )

    assert captured_window_match_score(entry, matching_window, str(tmp_path)) > captured_window_match_score(
        entry, wrong_screen_window, str(tmp_path)
    )


@pytest.mark.skipif(sys.platform != "win32", reason="Windows path parsing required")
def test_render_workspace_diff_uses_restore_style_matching_labels():
    plan = WorkspacePlan(
        desktops=[
            DesktopPlan(
                name="Work",
                launch=[
                    LaunchEntry(
                        name="Chrome - Default Profile",
                        type="app",
                        path=r"C:\Program Files\Google\Chrome\Application\chrome.exe",
                        placement=PlacementSpec(screen=2, layout=PlacementLayout(mode="thirds", slot=2)),
                    )
                ],
            )
        ]
    )
    actual_plan = WorkspacePlan(
        desktops=[
            DesktopPlan(
                name="Work",
                captured_windows=[
                    WindowSnapshot(
                        title="Docs",
                        process_name="chrome.exe",
                        screen_number=2,
                        inferred_placement=PlacementSpec(screen=2, layout=PlacementLayout(mode="thirds", slot=2)),
                    )
                ],
            )
        ]
    )

    diff = render_workspace_diff(plan, actual_plan)

    assert "matched: Chrome - Default Profile <- Docs [chrome]" in diff
    assert "status:  ok" in diff
    assert "missing:" not in diff
    assert "extra:" not in diff


def test_parse_plan_json_preserves_entry_summary():
    plan = parse_plan_json(
        json.dumps(
            {
                "desktops": [
                    {
                        "name": "Work",
                        "launch": [
                            {
                                "name": "Workspace Terminal 1",
                                "type": "terminal",
                                "command": "opencode",
                                "cwd": "{workspace}",
                                "summary": "Opens OpenCode in the repo root.",
                            }
                        ],
                    }
                ]
            }
        )
    )

    assert plan.desktops[0].launch[0].summary == "Opens OpenCode in the repo root."


def test_render_planned_workspace_visualizer_shows_terminal_and_chrome_summaries(monkeypatch):
    plan = WorkspacePlan(
        desktops=[
            DesktopPlan(
                name="Work",
                launch=[
                    LaunchEntry(
                        name="Workspace Terminal 1",
                        type="terminal",
                        command="opencode",
                        cwd="{workspace}",
                        placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="full", slot=1)),
                    ),
                    LaunchEntry(
                        name="Chrome - Work Profile",
                        type="app",
                        path=r"C:\Program Files\Google\Chrome\Application\chrome.exe",
                        args=["--profile-directory=Default"],
                        placement=PlacementSpec(screen=2, layout=PlacementLayout(mode="full", slot=1)),
                        window_process_name="chrome.exe",
                    ),
                ],
            )
        ]
    )
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.monitor_display_areas",
        lambda: [
            SimpleNamespace(screen_number=1, bounds=Rect(left=0, top=0, width=100, height=100)),
            SimpleNamespace(screen_number=2, bounds=Rect(left=100, top=0, width=100, height=100)),
        ],
    )

    output = render_planned_workspace_visualizer(plan)

    assert "opens `opencode` in {workspace}" in output
    assert "opens Chrome profile Default" in output


def test_reusable_window_match_score_prefers_already_correct_desktop_and_placement(tmp_path: Path):
    entry = LaunchEntry(
        name="Personal Browser",
        type="app",
        path=r"C:\Program Files\Google\Chrome\Application\chrome.exe",
        args=["--profile-directory=Profile 1"],
        placement=PlacementSpec(screen=2, layout=PlacementLayout(mode="halves", slot=2, orientation="vertical")),
        window_process_name="chrome.exe",
    )
    already_correct = LiveWindow(
        hwnd=10,
        title="Inbox - Chrome",
        process_name="chrome.exe",
        desktop_number=3,
        screen_number=2,
        inferred_placement=PlacementSpec(
            screen=2, layout=PlacementLayout(mode="halves", slot=2, orientation="vertical")
        ),
    )
    same_process_wrong_place = LiveWindow(
        hwnd=20,
        title="Inbox - Chrome",
        process_name="chrome.exe",
        desktop_number=1,
        screen_number=1,
        inferred_placement=PlacementSpec(
            screen=1, layout=PlacementLayout(mode="halves", slot=1, orientation="vertical")
        ),
    )

    assert reusable_window_match_score(
        entry, already_correct, str(tmp_path), target_desktop_number=3
    ) > reusable_window_match_score(entry, same_process_wrong_place, str(tmp_path), target_desktop_number=3)


def test_apply_second_pass_placements_skips_terminal_entries(monkeypatch):
    plan = WorkspacePlan(
        desktops=[
            DesktopPlan(
                name="Work",
                launch=[
                    LaunchEntry(
                        name="Workspace Terminal 1",
                        type="terminal",
                        command="opencode",
                        cwd="{workspace}",
                        placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="full", slot=1)),
                        window_title="Workspace Terminal 1",
                        window_process_name="WindowsTerminal.exe",
                    )
                ],
            )
        ]
    )
    logs: list[str] = []

    monkeypatch.setattr("desktop_manager.windows_workspace.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.switch_leftmost", lambda _steps: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.time.sleep", lambda _seconds: None)
    monkeypatch.setattr("desktop_manager.windows_workspace.apply_window_placement", lambda *_args, **_kwargs: True)

    class _Logger:
        def log(self, message: str) -> None:
            logs.append(message)

    actions = apply_second_pass_placements(plan, logger=cast(Any, _Logger()))

    assert actions == ["Desktop 1: second-pass placement"]
    assert any("Skipped second-pass placement for terminal Workspace Terminal 1" in message for message in logs)


def test_is_window_target_confirmed_checks_desktop_and_placement(monkeypatch):
    entry = LaunchEntry(
        name="Chrome - Work Profile",
        type="app",
        path=r"C:\Program Files\Google\Chrome\Application\chrome.exe",
        placement=PlacementSpec(screen=3, layout=PlacementLayout(mode="halves", slot=1, orientation="vertical")),
    )

    monkeypatch.setattr("desktop_manager.windows_workspace.get_window_desktop_number", lambda _hwnd: 2)
    monkeypatch.setattr("desktop_manager.windows_workspace.window_matches_placement", lambda _hwnd, _placement: True)
    assert is_window_target_confirmed(123, 3, entry) is False

    monkeypatch.setattr("desktop_manager.windows_workspace.get_window_desktop_number", lambda _hwnd: 3)
    monkeypatch.setattr("desktop_manager.windows_workspace.window_matches_placement", lambda _hwnd, _placement: False)
    assert is_window_target_confirmed(123, 3, entry) is False

    monkeypatch.setattr("desktop_manager.windows_workspace.window_matches_placement", lambda _hwnd, _placement: True)
    assert is_window_target_confirmed(123, 3, entry) is True
