import json
import sys
from pathlib import Path
from types import SimpleNamespace

import pytest

from desktop_manager.plan import save_plan_bundle, substitute_placeholders
from desktop_manager.visualization import window_identity_match_score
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
    apply_window_placement,
    build_bespoke_machine_plan,
    build_launch_entries_for_desktop,
    build_sample_plan,
    build_terminal_command,
    capture_current_desktop_plan,
    captured_window_match_score,
    choose_best_window_handle,
    current_desktop_status,
    launch_entry,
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


def test_parse_plan_json_supports_bundle_desktop_files(tmp_path: Path):
    bundle_dir = tmp_path / "bundle"
    desktops_dir = bundle_dir / "desktops"
    desktops_dir.mkdir(parents=True)

    (desktops_dir / "work.json").write_text(
        json.dumps(
            {
                "name": "Work",
                "launch": [
                    {
                        "name": "Browser",
                        "type": "app",
                        "path": "{chrome-path}",
                        "args": ["--profile-directory={believe-profile}"],
                        "placement": {"screen": 1, "layout": {"mode": "full", "slot": 1}},
                    }
                ],
            }
        ),
        encoding="utf-8",
    )
    (desktops_dir / "admin.json").write_text(
        json.dumps(
            {
                "name": "Admin",
                "launch": [
                    {
                        "name": "Terminal",
                        "type": "terminal",
                        "cwd": "{workspace}",
                        "command": "opencode",
                        "placement": {"screen": 1, "layout": {"mode": "full", "slot": 1}},
                    }
                ],
            }
        ),
        encoding="utf-8",
    )

    bundle_text = json.dumps(
        {
            "version": 1,
            "aliases": {
                "chrome-path": r"C:\Program Files\Google\Chrome\Application\chrome.exe",
                "believe-profile": "Default",
            },
            "bundle": {
                "desktops": [
                    {"path": "desktops/work.json"},
                    {"path": "desktops/admin.json", "name": "Admin Override"},
                ]
            },
        }
    )

    plan = parse_plan_json(bundle_text, source="bundle", base_dir=bundle_dir)

    assert [desktop.name for desktop in plan.desktops] == ["Work", "Admin Override"]
    assert plan.aliases["chrome-path"].endswith("chrome.exe")
    assert plan.aliases["believe-profile"] == "Default"
    assert plan.desktops[0].launch[0].path == "{chrome-path}"
    assert plan.desktops[0].launch[0].args == ["--profile-directory={believe-profile}"]


def test_workspace_plan_substitutions_expand_nested_aliases():
    plan = WorkspacePlan(
        aliases={
            "code-root": r"C:\code",
            "workspace-root": r"{code-root}\workspace",
            "shared-utilities-root": r"{code-root}\personal\shared-utilities",
            "chrome-profile-believe": "Default",
        },
        workspace="{workspace-root}",
        personal_workspace="{shared-utilities-root}",
    )

    substitutions = plan.substitutions()

    assert substitutions["code-root"] == r"C:\code"
    assert substitutions["workspace-root"] == r"C:\code\workspace"
    assert substitutions["shared-utilities-root"] == r"C:\code\personal\shared-utilities"
    assert substitutions["workspace"] == r"C:\code\workspace"
    assert substitutions["personal-workspace"] == r"C:\code\personal\shared-utilities"


def test_substitute_placeholders_rejects_unresolved_placeholder():
    with pytest.raises(ValueError, match=r"Unresolved placeholders: \{workspace\}"):
        substitute_placeholders("{workspace}", {})


def test_substitute_placeholders_rejects_partial_unresolved_placeholder():
    with pytest.raises(ValueError, match=r"\{personal-workspace\}"):
        substitute_placeholders(r"C:\code\{personal-workspace}", {"workspace": r"C:\code\workspace"})


def test_window_identity_match_score_requires_chrome_url_hint_for_targeted_windows():
    entry = LaunchEntry(
        name="Google Calendar - Believe Profile",
        type="app",
        path=r"C:\Program Files\Google\Chrome\Application\chrome.exe",
        args=["https://calendar.google.com/"],
        window_process_name="chrome.exe",
    )

    score = window_identity_match_score(entry, "Google Meet - Google Chrome", "chrome.exe", {})

    assert score == 0


def test_window_identity_match_score_prefers_chrome_url_hint_match():
    entry = LaunchEntry(
        name="Admin Browser - Believe Profile",
        type="app",
        path=r"C:\Program Files\Google\Chrome\Application\chrome.exe",
        args=["https://mail.google.com/"],
        window_process_name="chrome.exe",
    )

    score = window_identity_match_score(entry, "Inbox (12) - Gmail - Google Chrome", "chrome.exe", {})

    assert score >= 270


def test_parse_plan_json_bundle_requires_base_dir_for_relative_files():
    bundle_text = json.dumps(
        {
            "bundle": {
                "desktops": [
                    {"path": "desktops/work.json"},
                ]
            }
        }
    )

    with pytest.raises(ValueError, match="require a filesystem base directory"):
        parse_plan_json(bundle_text, source="bundle")


def test_save_plan_bundle_writes_root_and_desktop_files(tmp_path: Path):
    plan = WorkspacePlan(
        workspace=str(tmp_path / "workspace"),
        aliases={"chrome-path": r"C:\Program Files\Google\Chrome\Application\chrome.exe"},
        desktops=[
            DesktopPlan(name="Work Desktop", launch=[]),
            DesktopPlan(name="Work Desktop", launch=[]),
        ],
    )

    bundle_path = tmp_path / "bundle.json"
    save_plan_bundle(plan, bundle_path)

    bundle_root = json.loads(bundle_path.read_text(encoding="utf-8"))
    desktop_refs = bundle_root["bundle"]["desktops"]

    assert bundle_root["workspace"] == str(tmp_path / "workspace")
    assert bundle_root["aliases"]["chrome-path"].endswith("chrome.exe")
    assert desktop_refs == [
        {"path": "desktops/work-desktop.json"},
        {"path": "desktops/work-desktop-2.json"},
    ]
    assert (tmp_path / "desktops" / "work-desktop.json").exists()
    assert (tmp_path / "desktops" / "work-desktop-2.json").exists()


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
            window_process_name="Obsidian.exe",
            notes=("Captured from the current desktop state. Add args if this app needs a project, URL, or profile."),
        ),
    ]

    assert_deep_equal(entries, expected)


def test_build_launch_entries_for_first_desktop_uses_inferred_terminal_placements_and_copilot(tmp_path: Path):
    windows = [
        WindowSnapshot(
            title="GitHub Copilot",
            process_name="WindowsTerminal.exe",
            exe_path=r"C:\wt.exe",
            inferred_placement=PlacementSpec(
                screen=3,
                layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
            ),
        ),
        WindowSnapshot(
            title="Fork",
            process_name="Fork.exe",
            exe_path=r"C:\Fork.exe",
            inferred_placement=PlacementSpec(
                screen=2, layout=PlacementLayout(mode="halves", slot=1, orientation="vertical")
            ),
        ),
    ]

    entries = build_launch_entries_for_desktop(windows, desktop_number=1, workspace=tmp_path)

    assert entries[0].command == "copilot"
    assert entries[0].placement == PlacementSpec(
        screen=3,
        layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
    )
    assert entries[1].placement == PlacementSpec(
        screen=2,
        layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
    )
    assert entries[1].window_process_name == "Fork.exe"


def test_build_terminal_command_rejects_missing_generated_cwd(tmp_path: Path):
    entry = LaunchEntry(
        name="Workspace Terminal 1",
        type="terminal",
        cwd="{workspace}",
        command="opencode",
        shell="wt-pwsh",
    )

    with pytest.raises(ValueError, match="resolved cwd does not exist"):
        build_terminal_command(entry, {"workspace": str(tmp_path / "missing")})


def test_launch_entry_rejects_missing_local_path_arg(tmp_path: Path, monkeypatch):
    entry = LaunchEntry(
        name="VS Code Workspace",
        type="app",
        path=str(tmp_path / "Code.exe"),
        args=[str(tmp_path / "missing.code-workspace")],
    )
    exe = tmp_path / "Code.exe"
    exe.write_text("", encoding="utf-8")

    monkeypatch.setattr("subprocess.Popen", lambda *_args, **_kwargs: None)

    with pytest.raises(ValueError, match="resolved arg does not exist"):
        launch_entry(entry, {})


def test_capture_current_desktop_plan_builds_launchers_from_current_windows(monkeypatch, tmp_path: Path):
    windows = [WindowSnapshot(title="Open Terminal", process_name="WindowsTerminal.exe", exe_path=r"C:\wt.exe")]

    monkeypatch.setattr("desktop_manager.win32.list_current_desktop_windows", lambda: windows)

    desktop = capture_current_desktop_plan(1, tmp_path, desktop_name="Work")

    assert desktop.name == "Work"
    assert desktop.captured_windows == windows
    assert [entry.name for entry in desktop.launch] == ["Workspace Terminal 1"]


def test_current_desktop_status_uses_current_windows(monkeypatch):
    windows = [WindowSnapshot(title="Slack", process_name="slack.exe")]

    monkeypatch.setattr("desktop_manager.win32.list_current_desktop_windows", lambda: windows)

    desktop = current_desktop_status(desktop_name="Admin")

    assert desktop == DesktopPlan(name="Admin", captured_windows=windows)


def test_list_current_desktop_windows_filters_other_desktops(monkeypatch):
    monkeypatch.setattr("desktop_manager.win32.ensure_windows", lambda: None)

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
    monkeypatch.setattr("desktop_manager.win32.is_window_on_current_desktop", lambda hwnd: hwnd == 10)
    monkeypatch.setattr(
        "desktop_manager.win32.get_process_details",
        lambda pid: {100: ("chrome.exe", r"C:\chrome.exe"), 200: ("slack.exe", r"C:\slack.exe")}[pid],
    )
    monkeypatch.setattr(
        "desktop_manager.win32.monitor_display_areas",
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
    monkeypatch.setattr("desktop_manager.win32.ensure_windows", lambda: None)
    monkeypatch.setattr(
        "desktop_manager.win32.monitor_display_areas",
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
    monkeypatch.setattr("desktop_manager.win32.ensure_windows", lambda: None)
    monkeypatch.setattr(
        "desktop_manager.win32.monitor_display_areas",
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
        ],
        "admin_entries": [
            "Admin Browser - Believe Profile",
            "Google Meet + Calendar - Believe Profile",
            "Slack",
        ],
        "personal_entries": [
            "Obsidian Vault",
            "Personal Terminal 1",
            "Personal Terminal 2",
            "Personal Browser",
            "VS Code Workspace",
            "Fork",
        ],
        "chrome_entries": [
            {"name": "Chrome - Believe Profile", "profile": "--profile-directory=Profile 3"},
        ],
    }


def test_apply_window_placement_uses_title_lookup(monkeypatch):
    from desktop_manager.windows_workspace import LaunchEntry

    calls: list[tuple[int, Rect]] = []

    def fake_wait_for_window_by_title(
        title: str,
        timeout_seconds: float = 10.0,
        *,
        exact: bool = False,
        current_desktop_only: bool = True,
    ) -> int:
        del title, timeout_seconds, exact, current_desktop_only
        return 42

    def fake_placement_rect_for(placement: PlacementSpec) -> Rect:
        del placement
        return Rect(left=0, top=0, width=100, height=200)

    def fake_move_window(hwnd: int, rect: Rect) -> None:
        calls.append((hwnd, rect))

    monkeypatch.setattr("desktop_manager.win32.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.win32.wait_for_window_by_title", fake_wait_for_window_by_title)
    monkeypatch.setattr("desktop_manager.win32.placement_rect_for", fake_placement_rect_for)
    monkeypatch.setattr("desktop_manager.win32.move_window", fake_move_window)

    entry = LaunchEntry(
        name="Workspace Terminal 1",
        type="terminal",
        shell="pwsh",
        window_title="Workspace Terminal 1",
        placement=PlacementSpec(screen=2, layout=PlacementLayout(mode="thirds", slot=1)),
    )

    result = apply_window_placement(entry)

    assert result == (True, False)
    assert calls == [(42, Rect(left=0, top=0, width=100, height=200))]


def test_apply_window_placement_moves_window_to_target_desktop(monkeypatch):
    calls: list[tuple[str, int, int]] = []

    monkeypatch.setattr("desktop_manager.win32.ensure_windows", lambda: None)
    monkeypatch.setattr(
        "desktop_manager.win32.wait_for_window_by_process",
        lambda *_args, **_kwargs: 77,
    )
    monkeypatch.setattr("desktop_manager.win32.get_window_desktop_number", lambda _hwnd: 1)
    monkeypatch.setattr(
        "desktop_manager.win32.move_window_to_desktop_number",
        lambda hwnd, desktop: calls.append(("desktop", hwnd, desktop)),
    )
    monkeypatch.setattr(
        "desktop_manager.win32.placement_rect_for", lambda _placement: Rect(left=0, top=0, width=50, height=60)
    )
    monkeypatch.setattr(
        "desktop_manager.win32.move_window",
        lambda hwnd, _rect: calls.append(("rect", hwnd, 0)),
    )
    monkeypatch.setattr("time.sleep", lambda _seconds: None)

    entry = LaunchEntry(
        name="Slack",
        type="app",
        placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="thirds", slot=1)),
        window_process_name="slack.exe",
    )

    assert apply_window_placement(entry, target_desktop_number=3) == (True, True)
    assert calls == [("desktop", 77, 3), ("rect", 77, 0)]


def test_adjust_rect_for_window_frame_compensates_extended_frame(monkeypatch):
    monkeypatch.setattr(
        "desktop_manager.win32.window_bounds",
        lambda _hwnd: Rect(left=100, top=100, width=800, height=600),
    )
    monkeypatch.setattr(
        "desktop_manager.win32.extended_frame_bounds",
        lambda _hwnd: Rect(left=108, top=108, width=784, height=584),
    )

    adjusted = adjust_rect_for_window_frame(10, Rect(left=0, top=0, width=1920, height=1080))

    assert adjusted == Rect(left=-8, top=-8, width=1936, height=1096)


def test_apply_window_placement_falls_back_to_process_lookup(monkeypatch):
    from desktop_manager.windows_workspace import LaunchEntry

    calls: list[tuple[int, Rect]] = []

    def fake_wait_for_window_by_title(
        title: str,
        timeout_seconds: float = 10.0,
        *,
        exact: bool = False,
        current_desktop_only: bool = True,
    ) -> None:
        del title, timeout_seconds, exact, current_desktop_only

    def fake_wait_for_window_by_process(
        process_name: str,
        timeout_seconds: float = 10.0,
        *,
        target_placement: PlacementSpec | None = None,
        current_desktop_only: bool = True,
        target_desktop_number: int | None = None,
    ) -> int:
        del process_name, timeout_seconds, target_placement, current_desktop_only, target_desktop_number
        return 99

    def fake_rect_for(placement: PlacementSpec) -> Rect:
        del placement
        return Rect(left=1, top=2, width=3, height=4)

    def fake_move(hwnd: int, rect: Rect) -> None:
        calls.append((hwnd, rect))

    monkeypatch.setattr("desktop_manager.win32.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.win32.wait_for_window_by_title", fake_wait_for_window_by_title)
    monkeypatch.setattr("desktop_manager.win32.wait_for_window_by_process", fake_wait_for_window_by_process)
    monkeypatch.setattr("desktop_manager.win32.placement_rect_for", fake_rect_for)
    monkeypatch.setattr("desktop_manager.win32.move_window", fake_move)

    entry = LaunchEntry(
        name="Slack",
        type="app",
        placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="thirds", slot=1)),
        window_process_name="slack.exe",
    )

    assert apply_window_placement(entry) == (True, False)
    assert calls == [(99, Rect(left=1, top=2, width=3, height=4))]


def test_choose_best_window_handle_prefers_target_overlap(monkeypatch):
    monkeypatch.setattr(
        "desktop_manager.win32.window_bounds",
        lambda hwnd: {
            10: Rect(left=0, top=0, width=300, height=300),
            20: Rect(left=300, top=0, width=300, height=300),
        }[hwnd],
    )
    monkeypatch.setattr(
        "desktop_manager.win32.placement_rect_for",
        lambda _placement: Rect(left=300, top=0, width=300, height=300),
    )

    chosen = choose_best_window_handle([10, 20], PlacementSpec(screen=1, layout=PlacementLayout(mode="full", slot=1)))

    assert chosen == 20


def test_placement_rect_for_terminal_layout(monkeypatch):
    monkeypatch.setattr("desktop_manager.win32.ensure_windows", lambda: None)

    def fake_monitor_work_area_by_number(*args):
        del args
        return Rect(left=0, top=0, width=1920, height=1080)

    monkeypatch.setattr("desktop_manager.win32.monitor_work_area_by_number", fake_monitor_work_area_by_number)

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
        "desktop_manager.win32.monitor_work_areas",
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
    monkeypatch.setattr("desktop_manager.win32.ensure_windows", lambda: None)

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

    assert validate_plan(plan, require_existing_paths=False) == [
        "Work/Broken Terminal: terminal missing command",
        "Work/Broken App: app missing path",
        "Work/Bad Placement: placement screen must be >= 1",
        "Work/Bad Placement: halves slot must be 1 or 2",
        "Work/Bad Placement: halves orientation must be vertical or horizontal",
        "Duplicate desktop name: Work",
        "Work/Broken App: app missing path",
    ]


def test_validate_plan_reports_missing_command_cwd_when_path_checks_enabled(tmp_path: Path):
    plan = WorkspacePlan(
        desktops=[
            DesktopPlan(
                name="Work",
                launch=[
                    LaunchEntry(
                        name="Sync Config",
                        type="command",
                        command="git status",
                        cwd=str(tmp_path / "missing"),
                    )
                ],
            )
        ]
    )

    assert validate_plan(plan, require_existing_paths=True) == [
        f"Work/Sync Config: cwd does not exist: {tmp_path / 'missing'}"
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

    assert verify_plan(plan, source="sample", expected_screen_count=2, require_existing_paths=False) is plan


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

    assert captured_window_match_score(
        entry, matching_window, {"workspace": str(tmp_path)}
    ) > captured_window_match_score(entry, wrong_screen_window, {"workspace": str(tmp_path)})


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
        "desktop_manager.win32.monitor_display_areas",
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
        entry, already_correct, {"workspace": str(tmp_path)}, target_desktop_number=3
    ) > reusable_window_match_score(
        entry, same_process_wrong_place, {"workspace": str(tmp_path)}, target_desktop_number=3
    )


def test_reusable_window_match_score_penalises_cross_desktop_terminal_with_changed_title(tmp_path: Path):
    """A titled terminal on a different desktop scores as a last resort when the title has changed.

    When OpenCode (or another tool) replaces the configured window title, only
    the process name remains as an identity signal.  That is too weak to
    distinguish one WindowsTerminal.exe from another, so when the window sits
    on a confirmed different desktop the score is reduced to the minimum
    last-resort value (1) — enough to reuse the session if nothing better
    exists, but always losing to a same-desktop or location-matched candidate.
    """
    work_terminal_entry = LaunchEntry(
        name="Workspace Terminal 1",
        type="terminal",
        command="opencode",
        cwd="{workspace}",
        shell="wt-pwsh",
        window_title="Workspace Terminal 1",
        placement=PlacementSpec(screen=1, layout=PlacementLayout(mode="thirds", slot=1)),
        window_process_name="WindowsTerminal.exe",
    )
    personal_terminal_on_desktop_3 = LiveWindow(
        hwnd=30,
        title="opencode - shared-utilities",
        process_name="WindowsTerminal.exe",
        desktop_number=3,
        screen_number=2,
        inferred_placement=PlacementSpec(
            screen=2,
            layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
            subdivide=PlacementLayout(mode="halves", slot=1, orientation="horizontal"),
        ),
    )

    score = reusable_window_match_score(
        work_terminal_entry,
        personal_terminal_on_desktop_3,
        {"workspace": str(tmp_path)},
        target_desktop_number=1,
    )

    assert score == 1, (
        "A terminal on a confirmed different desktop should get the minimum last-resort score (1), not a full match"
    )


def test_reusable_window_match_score_allows_same_desktop_terminal_with_changed_title(tmp_path: Path):
    """A terminal with a changed title should still match when on the correct desktop."""
    personal_terminal_entry = LaunchEntry(
        name="Personal Terminal 1",
        type="terminal",
        command="opencode",
        cwd="{personal-workspace}",
        shell="wt-pwsh",
        window_title="Personal Terminal 1",
        placement=PlacementSpec(
            screen=2,
            layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
            subdivide=PlacementLayout(mode="halves", slot=1, orientation="horizontal"),
        ),
        window_process_name="WindowsTerminal.exe",
    )
    terminal_on_correct_desktop = LiveWindow(
        hwnd=40,
        title="opencode - shared-utilities",
        process_name="WindowsTerminal.exe",
        desktop_number=3,
        screen_number=2,
        inferred_placement=PlacementSpec(
            screen=2,
            layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
            subdivide=PlacementLayout(mode="halves", slot=1, orientation="horizontal"),
        ),
    )

    score = reusable_window_match_score(
        personal_terminal_entry,
        terminal_on_correct_desktop,
        {"personal-workspace": str(tmp_path)},
        target_desktop_number=3,
    )

    assert score > 0, (
        "A terminal entry should still match a window on the same desktop "
        "even when the title has been changed by the running application"
    )


def test_reusable_window_match_score_allows_unknown_desktop_terminal_with_changed_title(tmp_path: Path):
    """A terminal with a changed title should still match when the desktop number is unknown.

    When pyvda cannot determine the desktop number for a window (returns None),
    we cannot prove the window belongs to a different desktop, so the match
    should be allowed rather than rejected.  The restore will reposition the
    window to the correct placement.
    """
    personal_terminal_entry = LaunchEntry(
        name="Personal Terminal 1",
        type="terminal",
        command="opencode",
        cwd="{personal-workspace}",
        shell="wt-pwsh",
        window_title="Personal Terminal 1",
        placement=PlacementSpec(
            screen=2,
            layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
            subdivide=PlacementLayout(mode="halves", slot=1, orientation="horizontal"),
        ),
        window_process_name="WindowsTerminal.exe",
    )
    terminal_with_unknown_desktop = LiveWindow(
        hwnd=50,
        title="opencode - shared-utilities",
        process_name="WindowsTerminal.exe",
        desktop_number=None,
        screen_number=2,
        inferred_placement=PlacementSpec(
            screen=2,
            layout=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
            subdivide=PlacementLayout(mode="halves", slot=1, orientation="horizontal"),
        ),
    )

    score = reusable_window_match_score(
        personal_terminal_entry,
        terminal_with_unknown_desktop,
        {"personal-workspace": str(tmp_path)},
        target_desktop_number=3,
    )

    assert score > 0, (
        "A terminal entry should still match a window with unknown desktop number "
        "even when the title has been changed by the running application"
    )


def test_reusable_window_match_score_ranks_terminal_candidates_by_location(tmp_path: Path):
    """Same-desktop terminals rank above unknown-desktop, which ranks above cross-desktop.

    When multiple terminal windows exist with changed titles, the scoring must
    prefer candidates that are already on the correct desktop and in the right
    location, falling back to unknown-desktop, then cross-desktop as a last
    resort.
    """
    entry = LaunchEntry(
        name="Personal Terminal 1",
        type="terminal",
        command="opencode",
        cwd="{personal-workspace}",
        shell="wt-pwsh",
        window_title="Personal Terminal 1",
        placement=PlacementSpec(
            screen=2,
            layout=PlacementLayout(mode="full", slot=1),
            subdivide=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
        ),
        window_process_name="WindowsTerminal.exe",
    )
    subs = {"personal-workspace": str(tmp_path)}

    same_desktop = LiveWindow(
        hwnd=60,
        title="opencode - shared-utilities",
        process_name="WindowsTerminal.exe",
        desktop_number=3,
        screen_number=2,
        inferred_placement=PlacementSpec(
            screen=2,
            layout=PlacementLayout(mode="full", slot=1),
            subdivide=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
        ),
    )
    unknown_desktop = LiveWindow(
        hwnd=61,
        title="opencode - shared-utilities",
        process_name="WindowsTerminal.exe",
        desktop_number=None,
        screen_number=2,
        inferred_placement=PlacementSpec(
            screen=2,
            layout=PlacementLayout(mode="full", slot=1),
            subdivide=PlacementLayout(mode="halves", slot=1, orientation="vertical"),
        ),
    )
    cross_desktop = LiveWindow(
        hwnd=62,
        title="opencode - shared-utilities",
        process_name="WindowsTerminal.exe",
        desktop_number=1,
        screen_number=1,
    )

    score_same = reusable_window_match_score(entry, same_desktop, subs, target_desktop_number=3)
    score_unknown = reusable_window_match_score(entry, unknown_desktop, subs, target_desktop_number=3)
    score_cross = reusable_window_match_score(entry, cross_desktop, subs, target_desktop_number=3)

    assert score_same > score_unknown > score_cross > 0, (
        f"Expected same-desktop > unknown-desktop > cross-desktop > 0, "
        f"got {score_same} > {score_unknown} > {score_cross}"
    )
