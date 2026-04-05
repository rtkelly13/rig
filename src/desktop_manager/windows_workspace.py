# pyright: reportUnknownArgumentType=false, reportUnknownMemberType=false, reportUnknownVariableType=false, reportUnnecessaryCast=false, reportMissingTypeStubs=false, reportMissingImports=false, reportAttributeAccessIssue=false

from __future__ import annotations

import base64
import ctypes
import json
import os
import subprocess
import time
from collections.abc import Callable
from dataclasses import dataclass, field
from datetime import datetime
from fractions import Fraction
from pathlib import Path
from typing import Any, cast

WINDOW_MARKER_BLOCKS = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "A", "B", "C"]

PLAN_VERSION = 1
MACHINE_PLAN_TEMPLATE_PATH = Path(__file__).resolve().parents[2] / "desktop-manager" / "work-workspace.json"
SAMPLE_PLAN_TEMPLATE_PATH = Path(__file__).resolve().parents[2] / "desktop-manager" / "sample-workspace.json"
SAMPLE_PLAN_SCREEN_COUNT = 2
MACHINE_CHROME_USER_DATA_DIR = r"C:\Users\ryan.kelly\AppData\Local\Google\Chrome\User Data"
MACHINE_CHROME_PATH = r"C:\Program Files\Google\Chrome\Application\chrome.exe"
MACHINE_OBSIDIAN_PATH = r"C:\Users\ryan.kelly\AppData\Local\Programs\Obsidian\Obsidian.exe"
MACHINE_OBSIDIAN_VAULT_PATH = r"C:\code\personal\obsidian-vault\Vault"
MACHINE_VSCODE_PATH = r"C:\Users\ryan.kelly\AppData\Local\Programs\Microsoft VS Code\Code.exe"
MACHINE_VSCODE_WORKSPACE_FILE = r"{workspace}\shared-utilities.code-workspace"
WINDOWS_TERMINAL_PROCESSES = {
    "cmd.exe",
    "conhost.exe",
    "powershell.exe",
    "pwsh.exe",
    "windowsterminal.exe",
    "wt.exe",
}
IGNORED_WINDOW_TITLES = {
    "Program Manager",
}
IGNORED_PROCESS_NAMES = {
    "applicationframehost.exe",
    "lockapp.exe",
    "searchhost.exe",
    "shellexperiencehost.exe",
    "startmenuexperiencehost.exe",
    "textinputhost.exe",
    "widgets.exe",
}


def placement_spec(
    screen: int,
    mode: str,
    slot: int = 1,
    *,
    orientation: str | None = None,
    subdivide_mode: str | None = None,
    subdivide_slot: int = 1,
    subdivide_orientation: str | None = None,
) -> PlacementSpec:
    subdivide = None
    if subdivide_mode is not None:
        subdivide = PlacementLayout(subdivide_mode, subdivide_slot, subdivide_orientation)
    return PlacementSpec(screen=screen, layout=PlacementLayout(mode, slot, orientation), subdivide=subdivide)


def validate_plan(plan: WorkspacePlan) -> list[str]:
    errors: list[str] = []
    monitor_count = 0
    if not plan.desktops:
        errors.append("Workspace plan must define at least one desktop")
    if os.name == "nt":
        try:
            monitor_count = len(monitor_work_areas())
        except Exception:
            monitor_count = 0

    seen_desktop_names: set[str] = set()
    for desktop in plan.desktops:
        if desktop.name in seen_desktop_names:
            errors.append(f"Duplicate desktop name: {desktop.name}")
        seen_desktop_names.add(desktop.name)

        seen_entry_names: set[str] = set()
        for entry in desktop.launch:
            if entry.name in seen_entry_names:
                errors.append(f"{desktop.name}: duplicate launch entry `{entry.name}`")
            seen_entry_names.add(entry.name)

            if entry.type == "terminal":
                if not entry.command:
                    errors.append(f"{desktop.name}/{entry.name}: terminal missing command")
                if not entry.cwd:
                    errors.append(f"{desktop.name}/{entry.name}: terminal missing cwd")
            elif entry.type == "app" and not entry.path:
                errors.append(f"{desktop.name}/{entry.name}: app missing path")
            elif entry.type == "command" and not entry.command:
                errors.append(f"{desktop.name}/{entry.name}: command entry missing command")
            if entry.placement is not None:
                errors.extend(validate_placement_spec(entry.placement, desktop.name, entry.name, monitor_count))
    return errors


def validate_plan_structure(
    plan: WorkspacePlan, expected_screen_count: int | None = None, *, strict: bool = False
) -> list[str]:
    issues: list[str] = []
    screen_count = resolve_screen_count(plan, expected_screen_count)

    for desktop in plan.desktops:
        if not desktop.launch:
            issues.append(f"{desktop.name}: virtual desktop is empty")

        placed_entries = [
            (entry, normalized_placement_rect(entry.placement)) for entry in desktop.launch if entry.placement
        ]
        if not placed_entries:
            continue

        referenced_screens = sorted({entry.placement.screen for entry, _ in placed_entries if entry.placement})
        if screen_count:
            missing_screens = [screen for screen in range(1, screen_count + 1) if screen not in referenced_screens]
            for screen_number in missing_screens:
                issues.append(f"{desktop.name}: screen {screen_number} is empty")
        for screen_number in referenced_screens:
            if screen_count and screen_number > screen_count:
                issues.append(f"{desktop.name}: screen {screen_number} exceeds expected screen count {screen_count}")
                continue
            screen_rects = [
                rect for entry, rect in placed_entries if entry.placement and entry.placement.screen == screen_number
            ]
            if not screen_rects:
                issues.append(f"{desktop.name}: screen {screen_number} is empty")
                continue

            empty_fraction, overlap_fraction = coverage_summary(screen_rects)
            if empty_fraction > 0:
                issues.append(
                    f"{desktop.name}: screen {screen_number} leaves {_format_fraction_percent(empty_fraction)} empty"
                )
            if strict and overlap_fraction > 0:
                issues.append(
                    f"{desktop.name}: screen {screen_number} overlaps {_format_fraction_percent(overlap_fraction)}"
                )

    return issues


def validate_placement_spec(
    placement: PlacementSpec, desktop_name: str, entry_name: str, monitor_count: int = 0
) -> list[str]:
    prefix = f"{desktop_name}/{entry_name}"
    errors: list[str] = []
    if placement.screen < 1:
        errors.append(f"{prefix}: placement screen must be >= 1")
    if monitor_count and placement.screen > monitor_count:
        errors.append(f"{prefix}: placement screen {placement.screen} exceeds detected monitor count {monitor_count}")
    errors.extend(_validate_layout(placement.layout, prefix, allow_orientation=True))
    if placement.subdivide is not None:
        errors.extend(_validate_layout(placement.subdivide, prefix, allow_orientation=True))
    return errors


def _validate_layout(layout: PlacementLayout, prefix: str, allow_orientation: bool) -> list[str]:
    errors: list[str] = []
    valid_modes = {"full", "halves", "thirds", "two-thirds", "quarters"}
    if layout.mode not in valid_modes:
        errors.append(f"{prefix}: invalid layout mode `{layout.mode}`")
        return errors
    if layout.mode == "full":
        return errors
    if layout.mode == "halves":
        if layout.slot not in {1, 2}:
            errors.append(f"{prefix}: halves slot must be 1 or 2")
        if layout.orientation not in {"vertical", "horizontal"}:
            errors.append(f"{prefix}: halves orientation must be vertical or horizontal")
        return errors
    if layout.orientation is not None and allow_orientation:
        errors.append(f"{prefix}: orientation only applies to halves")
    if layout.mode == "thirds" and layout.slot not in {1, 2, 3}:
        errors.append(f"{prefix}: thirds slot must be 1, 2, or 3")
    if layout.mode == "two-thirds" and layout.slot not in {1, 2}:
        errors.append(f"{prefix}: two-thirds slot must be 1 or 2")
    if layout.mode == "quarters" and layout.slot not in {1, 2, 3, 4}:
        errors.append(f"{prefix}: quarters slot must be 1, 2, 3, or 4")
    return errors


def resolve_screen_count(plan: WorkspacePlan, expected_screen_count: int | None = None) -> int:
    if expected_screen_count is not None:
        return max(0, expected_screen_count)

    if os.name == "nt":
        try:
            detected_count = len(monitor_work_areas())
            if detected_count > 0:
                return detected_count
        except Exception:
            pass

    referenced_screens = [
        entry.placement.screen for desktop in plan.desktops for entry in desktop.launch if entry.placement
    ]
    return max(referenced_screens, default=0)


def normalized_placement_rect(placement: PlacementSpec) -> tuple[Fraction, Fraction, Fraction, Fraction]:
    left = Fraction(0)
    top = Fraction(0)
    width = Fraction(1)
    height = Fraction(1)
    left, top, width, height = _normalized_rect_from_layout(left, top, width, height, placement.layout)
    if placement.subdivide is not None:
        left, top, width, height = _normalized_rect_from_layout(left, top, width, height, placement.subdivide)
    return left, top, width, height


def coverage_summary(rects: list[tuple[Fraction, Fraction, Fraction, Fraction]]) -> tuple[Fraction, Fraction]:
    xs = {Fraction(0), Fraction(1)}
    ys = {Fraction(0), Fraction(1)}
    for left, top, width, height in rects:
        xs.add(left)
        xs.add(left + width)
        ys.add(top)
        ys.add(top + height)

    sorted_xs = sorted(xs)
    sorted_ys = sorted(ys)
    empty = Fraction(0)
    overlap = Fraction(0)

    for x0, x1 in zip(sorted_xs, sorted_xs[1:], strict=False):
        for y0, y1 in zip(sorted_ys, sorted_ys[1:], strict=False):
            area = (x1 - x0) * (y1 - y0)
            if area <= 0:
                continue
            coverage_count = sum(
                1
                for left, top, width, height in rects
                if left <= x0 and top <= y0 and left + width >= x1 and top + height >= y1
            )
            if coverage_count == 0:
                empty += area
            elif coverage_count > 1:
                overlap += area

    return empty, overlap


def _format_fraction_percent(value: Fraction) -> str:
    return f"{float(value * 100):.1f}%"


def _normalized_rect_from_layout(
    left: Fraction, top: Fraction, width: Fraction, height: Fraction, layout: PlacementLayout
) -> tuple[Fraction, Fraction, Fraction, Fraction]:
    if layout.mode == "full":
        return left, top, width, height
    if layout.mode == "halves":
        return _normalized_rect_for_halves(left, top, width, height, layout)
    if layout.mode == "thirds":
        x, w = _fractional_horizontal_fraction(left, width, 3, layout.slot)
        return x, top, w, height
    if layout.mode == "two-thirds":
        x, w = _fractional_horizontal_two_thirds(left, width, layout.slot)
        return x, top, w, height
    if layout.mode == "quarters":
        (x, w), (y, h) = _fractional_quarter_rect(left, top, width, height, layout.slot)
        return x, y, w, h
    raise ValueError(f"Unknown layout mode: {layout.mode}")


def _normalized_rect_for_halves(
    left: Fraction, top: Fraction, width: Fraction, height: Fraction, layout: PlacementLayout
) -> tuple[Fraction, Fraction, Fraction, Fraction]:
    orientation = layout.orientation or "vertical"
    if orientation == "vertical":
        x, w = _fractional_horizontal_fraction(left, width, 2, layout.slot)
        return x, top, w, height
    if orientation == "horizontal":
        y, h = _fractional_vertical_fraction(top, height, 2, layout.slot)
        return left, y, width, h
    raise ValueError(f"Unknown halves orientation: {orientation}")


def _fractional_horizontal_fraction(
    left: Fraction, width: Fraction, denominator: int, index: int
) -> tuple[Fraction, Fraction]:
    if index < 1 or index > denominator:
        raise ValueError(f"Horizontal fraction index out of range: {index}/{denominator}")
    slice_width = width / denominator
    return left + slice_width * (index - 1), slice_width


def _fractional_vertical_fraction(
    top: Fraction, height: Fraction, denominator: int, index: int
) -> tuple[Fraction, Fraction]:
    if index < 1 or index > denominator:
        raise ValueError(f"Vertical fraction index out of range: {index}/{denominator}")
    slice_height = height / denominator
    return top + slice_height * (index - 1), slice_height


def _fractional_horizontal_two_thirds(left: Fraction, width: Fraction, index: int) -> tuple[Fraction, Fraction]:
    third_width = width / 3
    if index == 1:
        return left, third_width * 2
    if index == 2:
        return left + third_width, third_width * 2
    raise ValueError(f"Two-thirds index out of range: {index}")


def _fractional_quarter_rect(
    left: Fraction, top: Fraction, width: Fraction, height: Fraction, index: int
) -> tuple[tuple[Fraction, Fraction], tuple[Fraction, Fraction]]:
    if index == 1:
        return _fractional_horizontal_fraction(left, width, 2, 1), _fractional_vertical_fraction(top, height, 2, 1)
    if index == 2:
        return _fractional_horizontal_fraction(left, width, 2, 2), _fractional_vertical_fraction(top, height, 2, 1)
    if index == 3:
        return _fractional_horizontal_fraction(left, width, 2, 2), _fractional_vertical_fraction(top, height, 2, 2)
    if index == 4:
        return _fractional_horizontal_fraction(left, width, 2, 1), _fractional_vertical_fraction(top, height, 2, 2)
    raise ValueError(f"Quarter index out of range: {index}")


def _optional_str(value: object) -> str | None:
    if value is None:
        return None
    return str(value)


def _coerce_dict(value: object) -> dict[str, Any]:
    if not isinstance(value, dict):
        raise ValueError("Workspace plan entries must be JSON objects.")
    return cast(dict[str, Any], value)


def _coerce_string_list(value: object) -> list[str]:
    if not isinstance(value, list):
        return []
    return [str(item) for item in value]


def _empty_string_list() -> list[str]:
    return []


def _empty_launch_entry_list() -> list[LaunchEntry]:
    return []


def _empty_window_snapshot_list() -> list[WindowSnapshot]:
    return []


def _empty_desktop_plan_list() -> list[DesktopPlan]:
    return []


@dataclass(slots=True)
class Rect:
    left: int
    top: int
    width: int
    height: int

    @property
    def right(self) -> int:
        return self.left + self.width

    @property
    def bottom(self) -> int:
        return self.top + self.height

    @property
    def center_x(self) -> int:
        return self.left + self.width // 2

    @property
    def center_y(self) -> int:
        return self.top + self.height // 2

    def to_dict(self) -> dict[str, int]:
        return {
            "left": self.left,
            "top": self.top,
            "width": self.width,
            "height": self.height,
        }

    @classmethod
    def from_dict(cls, data: dict[str, object]) -> Rect:
        return cls(
            left=int(cast(int | str, data["left"])),
            top=int(cast(int | str, data["top"])),
            width=int(cast(int | str, data["width"])),
            height=int(cast(int | str, data["height"])),
        )


@dataclass(slots=True)
class DisplayArea:
    screen_number: int
    bounds: Rect


@dataclass(slots=True)
class WindowSnapshot:
    title: str
    process_name: str | None = None
    exe_path: str | None = None
    class_name: str | None = None
    screen_number: int | None = None
    inferred_placement: PlacementSpec | None = None
    bounds: Rect | None = None

    def to_dict(self) -> dict[str, Any]:
        data: dict[str, Any] = {"title": self.title}
        if self.process_name:
            data["process_name"] = self.process_name
        if self.exe_path:
            data["exe_path"] = self.exe_path
        if self.class_name:
            data["class_name"] = self.class_name
        if self.screen_number is not None:
            data["screen_number"] = self.screen_number
        if self.inferred_placement is not None:
            data["inferred_placement"] = self.inferred_placement.to_dict()
        if self.bounds is not None:
            data["bounds"] = self.bounds.to_dict()
        return data

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> WindowSnapshot:
        raw_inferred_placement = data.get("inferred_placement")
        raw_bounds = data.get("bounds")
        return cls(
            title=str(data["title"]),
            process_name=_optional_str(data.get("process_name")),
            exe_path=_optional_str(data.get("exe_path")),
            class_name=_optional_str(data.get("class_name")),
            screen_number=_optional_int(data.get("screen_number")),
            inferred_placement=(
                PlacementSpec.from_dict(_coerce_dict(raw_inferred_placement))
                if isinstance(raw_inferred_placement, dict)
                else None
            ),
            bounds=_optional_rect(raw_bounds),
        )


@dataclass(slots=True)
class LiveWindow:
    hwnd: int
    title: str
    process_name: str | None = None
    exe_path: str | None = None
    class_name: str | None = None
    desktop_number: int | None = None
    screen_number: int | None = None
    inferred_placement: PlacementSpec | None = None
    bounds: Rect | None = None


@dataclass(slots=True)
class PlacementLayout:
    mode: str
    slot: int = 1
    orientation: str | None = None

    def to_dict(self) -> dict[str, Any]:
        data: dict[str, Any] = {"mode": self.mode, "slot": self.slot}
        if self.orientation:
            data["orientation"] = self.orientation
        return data

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> PlacementLayout:
        return cls(
            mode=str(data["mode"]),
            slot=int(data.get("slot", 1)),
            orientation=_optional_str(data.get("orientation")),
        )


@dataclass(slots=True)
class PlacementSpec:
    screen: int
    layout: PlacementLayout
    subdivide: PlacementLayout | None = None

    def to_dict(self) -> dict[str, Any]:
        data: dict[str, Any] = {"screen": self.screen, "layout": self.layout.to_dict()}
        if self.subdivide:
            data["subdivide"] = self.subdivide.to_dict()
        return data

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> PlacementSpec:
        subdivide = data.get("subdivide")
        return cls(
            screen=int(data["screen"]),
            layout=PlacementLayout.from_dict(_coerce_dict(data["layout"])),
            subdivide=PlacementLayout.from_dict(_coerce_dict(subdivide)) if isinstance(subdivide, dict) else None,
        )


@dataclass(slots=True)
class LaunchEntry:
    name: str
    type: str = "app"
    path: str | None = None
    args: list[str] = field(default_factory=_empty_string_list)
    command: str | None = None
    cwd: str | None = None
    shell: str | None = None
    delay_ms: int = 900
    placement: PlacementSpec | None = None
    window_title: str | None = None
    window_process_name: str | None = None
    summary: str | None = None
    notes: str | None = None

    def to_dict(self) -> dict[str, Any]:
        data: dict[str, Any] = {
            "name": self.name,
            "type": self.type,
            "delay_ms": self.delay_ms,
        }
        if self.shell:
            data["shell"] = self.shell
        if self.path:
            data["path"] = self.path
        if self.args:
            data["args"] = self.args
        if self.command:
            data["command"] = self.command
        if self.cwd:
            data["cwd"] = self.cwd
        if self.summary:
            data["summary"] = self.summary
        if self.notes:
            data["notes"] = self.notes
        if self.placement:
            data["placement"] = self.placement.to_dict()
        if self.window_title:
            data["window_title"] = self.window_title
        if self.window_process_name:
            data["window_process_name"] = self.window_process_name
        return data

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> LaunchEntry:
        args = _coerce_string_list(data.get("args", []))
        raw_type = str(data.get("type", "app"))
        raw_shell = _optional_str(data.get("shell"))
        shell = raw_shell or ("wt-pwsh" if raw_type == "terminal" else None)
        raw_placement = data.get("placement")
        return cls(
            name=str(data["name"]),
            type=raw_type,
            path=_optional_str(data.get("path")),
            args=args,
            command=_optional_str(data.get("command")),
            cwd=_optional_str(data.get("cwd")),
            shell=shell,  # nosec B604
            delay_ms=int(data.get("delay_ms", 900)),
            placement=PlacementSpec.from_dict(_coerce_dict(raw_placement)) if isinstance(raw_placement, dict) else None,
            window_title=_optional_str(data.get("window_title")),
            window_process_name=_optional_str(data.get("window_process_name")),
            summary=_optional_str(data.get("summary")),
            notes=_optional_str(data.get("notes")),
        )


@dataclass(slots=True)
class DesktopPlan:
    name: str
    launch: list[LaunchEntry] = field(default_factory=_empty_launch_entry_list)
    captured_windows: list[WindowSnapshot] = field(default_factory=_empty_window_snapshot_list)

    def to_dict(self) -> dict[str, Any]:
        data: dict[str, Any] = {
            "name": self.name,
            "launch": [entry.to_dict() for entry in self.launch],
        }
        if self.captured_windows:
            data["captured_windows"] = [window.to_dict() for window in self.captured_windows]
        return data

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> DesktopPlan:
        raw_launch: object = data.get("launch", [])
        raw_windows: object = data.get("captured_windows", [])
        launch: list[LaunchEntry] = []
        captured_windows: list[WindowSnapshot] = []
        if isinstance(raw_launch, list):
            launch = [LaunchEntry.from_dict(_coerce_dict(item)) for item in cast(list[object], raw_launch)]
        if isinstance(raw_windows, list):
            captured_windows = [
                WindowSnapshot.from_dict(_coerce_dict(item)) for item in cast(list[object], raw_windows)
            ]
        return cls(name=str(data["name"]), launch=launch, captured_windows=captured_windows)


@dataclass(slots=True)
class WorkspacePlan:
    version: int = PLAN_VERSION
    workspace: str | None = None
    switch_delay_ms: int = 650
    desktops: list[DesktopPlan] = field(default_factory=_empty_desktop_plan_list)
    notes: list[str] = field(default_factory=_empty_string_list)

    def to_dict(self) -> dict[str, Any]:
        data: dict[str, Any] = {
            "version": self.version,
            "switch_delay_ms": self.switch_delay_ms,
            "desktops": [desktop.to_dict() for desktop in self.desktops],
        }
        if self.workspace:
            data["workspace"] = self.workspace
        if self.notes:
            data["notes"] = self.notes
        return data

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> WorkspacePlan:
        raw_desktops: object = data.get("desktops", [])
        desktops = _coerce_desktop_plan_list(raw_desktops)
        notes = _coerce_string_list(data.get("notes", []))
        return cls(
            version=int(data.get("version", PLAN_VERSION)),
            workspace=_optional_str(data.get("workspace")),
            switch_delay_ms=int(data.get("switch_delay_ms", 650)),
            desktops=desktops,
            notes=notes,
        )


@dataclass(slots=True)
class RestoreRunLogger:
    run_log_path: Path
    latest_log_path: Path
    lines: list[str] = field(default_factory=_empty_string_list)

    def log(self, message: str) -> str:
        line = f"[{datetime.now().isoformat(timespec='seconds')}] {message}"
        self.run_log_path.parent.mkdir(parents=True, exist_ok=True)
        self.lines.append(line)
        with self.run_log_path.open("a", encoding="utf-8") as handle:
            handle.write(line + "\n")
        self.latest_log_path.write_text("\n".join(self.lines) + "\n", encoding="utf-8")
        return line


@dataclass(slots=True)
class WindowHandleCollector:
    handles: list[int] = field(default_factory=list)

    def add(self, hwnd: int) -> None:
        self.handles.append(hwnd)


def _coerce_desktop_plan_list(value: object) -> list[DesktopPlan]:
    if not isinstance(value, list):
        return []
    return [DesktopPlan.from_dict(_coerce_dict(item)) for item in value]


def default_plan_path() -> Path:
    if os.name == "nt":
        appdata = os.environ.get("APPDATA")
        if appdata:
            return Path(appdata) / "workspace-manager" / "windows-workspace.json"
    return Path.home() / ".config" / "workspace-manager" / "windows-workspace.json"


def startup_folder_path() -> Path:
    appdata = os.environ.get("APPDATA")
    if appdata:
        return Path(appdata) / "Microsoft" / "Windows" / "Start Menu" / "Programs" / "Startup"
    return Path.home() / "AppData" / "Roaming" / "Microsoft" / "Windows" / "Start Menu" / "Programs" / "Startup"


def workspace_logs_dir(config_path: Path) -> Path:
    return config_path.parent / "logs"


def restore_log_paths(config_path: Path, now: datetime | None = None) -> tuple[Path, Path]:
    timestamp = (now or datetime.now()).strftime("%Y%m%d-%H%M%S")
    log_dir = workspace_logs_dir(config_path)
    return log_dir / f"workspace-restore-{timestamp}.log", log_dir / "workspace-restore-latest.log"


def create_restore_run_logger(config_path: Path, now: datetime | None = None) -> RestoreRunLogger:
    run_log_path, latest_log_path = restore_log_paths(config_path, now=now)
    return RestoreRunLogger(run_log_path=run_log_path, latest_log_path=latest_log_path)


def legacy_startup_script_paths(base_startup_folder: Path | None = None) -> list[Path]:
    startup_dir = base_startup_folder or startup_folder_path()
    return [startup_dir / "OpenCode Workspace Restore.cmd"]


def load_plan(path: Path) -> WorkspacePlan:
    plan = parse_plan_json(path.read_text(encoding="utf-8"), source=str(path))
    return verify_plan(plan, source=str(path))


def save_plan(plan: WorkspacePlan, path: Path) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(plan.to_dict(), indent=2) + "\n", encoding="utf-8")


def load_machine_plan_template(workspace: Path) -> WorkspacePlan:
    return load_plan_template(MACHINE_PLAN_TEMPLATE_PATH, workspace)


def load_sample_plan_template(workspace: Path) -> WorkspacePlan:
    return load_plan_template(SAMPLE_PLAN_TEMPLATE_PATH, workspace, expected_screen_count=SAMPLE_PLAN_SCREEN_COUNT)


def load_plan_template(
    template_path: Path, workspace: Path, *, expected_screen_count: int | None = None
) -> WorkspacePlan:
    plan = parse_plan_json(template_path.read_text(encoding="utf-8"), source=str(template_path))
    plan.workspace = str(workspace)
    verify_plan(plan, source=str(template_path), expected_screen_count=expected_screen_count)
    return plan


def parse_plan_json(raw_text: str, *, source: str = "<memory>") -> WorkspacePlan:
    raw_data: object = json.loads(raw_text)
    del source
    return WorkspacePlan.from_dict(_coerce_dict(raw_data))


def verify_plan(
    plan: WorkspacePlan, *, source: str = "<memory>", expected_screen_count: int | None = None
) -> WorkspacePlan:
    errors = validate_plan(plan)
    if errors:
        joined = "; ".join(errors)
        raise ValueError(f"Invalid workspace plan {source}: {joined}")
    structure_issues = validate_plan_structure(plan, expected_screen_count=expected_screen_count, strict=False)
    if structure_issues:
        joined = "; ".join(structure_issues)
        raise ValueError(f"Structurally invalid workspace plan {source}: {joined}")
    return plan


def build_sample_plan(workspace: Path, terminal_count: int = 3) -> WorkspacePlan:
    terminals = [
        LaunchEntry(
            name=f"Workspace Terminal {index + 1}",
            type="terminal",
            cwd="{workspace}",
            command="opencode",
            shell="wt-pwsh",  # nosec B604
            window_title=f"Workspace Terminal {index + 1}",
            placement=placement_spec(
                2,
                "thirds",
                min(index + 1, 3),
                subdivide_mode="halves" if index + 1 in {2, 3} else None,
                subdivide_slot=1 if index + 1 == 2 else 2,
                subdivide_orientation="horizontal" if index + 1 in {2, 3} else None,
            )
            if index + 1 in {2, 3}
            else placement_spec(2, "thirds", index + 1),
            window_process_name="WindowsTerminal.exe",
            notes="Desktop 1 terminal that opens the workspace and starts the default coding command.",
        )
        for index in range(max(1, terminal_count))
    ]
    return WorkspacePlan(
        workspace=str(workspace),
        notes=[
            "Desktop 1 terminals launch the default coding command from the configured workspace.",
            "Adjust app paths and arguments for browsers, Slack, Obsidian, or IDE windows before restoring.",
            "Run `uv run utils workspace install-startup` after you are happy with the plan.",
        ],
        desktops=[
            DesktopPlan(name="Work", launch=terminals),
            DesktopPlan(
                name="Admin",
                launch=[
                    LaunchEntry(
                        name="Obsidian",
                        type="app",
                        path=r"C:\Users\%USERNAME%\AppData\Local\Programs\Obsidian\Obsidian.exe",
                        notes="Replace this path if Obsidian is installed elsewhere.",
                    ),
                    LaunchEntry(
                        name="Browser",
                        type="app",
                        path=r"C:\Program Files\Google\Chrome\Application\chrome.exe",
                        notes="Add URLs or profile flags in `args` if you want a specific browser window.",
                    ),
                ],
            ),
        ],
    )


def build_launch_entries_for_desktop(
    windows: list[WindowSnapshot], desktop_number: int, workspace: Path | None
) -> list[LaunchEntry]:
    entries: list[LaunchEntry] = []
    terminal_index = 0
    for window in windows:
        process_name = (window.process_name or "").lower()
        if desktop_number == 1 and workspace is not None and process_name in WINDOWS_TERMINAL_PROCESSES:
            terminal_index += 1
            entries.append(
                LaunchEntry(
                    name=f"Workspace Terminal {terminal_index}",
                    type="terminal",
                    cwd="{workspace}",
                    command="opencode",
                    shell="wt-pwsh",  # nosec B604
                    window_title=f"Workspace Terminal {terminal_index}",
                    placement=placement_spec(
                        2,
                        "thirds",
                        min(terminal_index, 3),
                        subdivide_mode="halves" if terminal_index in {2, 3} else None,
                        subdivide_slot=1 if terminal_index == 2 else 2,
                        subdivide_orientation="horizontal" if terminal_index in {2, 3} else None,
                    )
                    if terminal_index in {2, 3}
                    else placement_spec(2, "thirds", terminal_index),
                    window_process_name="WindowsTerminal.exe",
                    notes=f"Generated from captured terminal window: {window.title}",
                )
            )
            continue

        if window.exe_path:
            entries.append(
                LaunchEntry(
                    name=window.title,
                    type="app",
                    path=window.exe_path,
                    notes=(
                        "Captured from the current desktop state. Add args if this app needs a "
                        "project, URL, or profile."
                    ),
                )
            )
    return entries


def capture_workspace_plan(desktop_count: int | None = None, workspace: Path | None = None) -> WorkspacePlan:
    ensure_windows()
    resolved_count = desktop_count if desktop_count is not None else get_virtual_desktop_count()
    if resolved_count < 1:
        raise ValueError("Desktop count must be at least 1.")

    desktops = collect_desktop_plans(
        resolved_count,
        lambda desktop_number: capture_current_desktop_plan(
            desktop_number,
            workspace,
            desktop_name=f"Desktop {desktop_number}",
        ),
    )
    notes = [
        (
            "Captured launch commands are a draft. Review browser paths, URLs, and profile-specific "
            "arguments before using restore."
        ),
        "Desktop 1 terminal windows are converted into workspace terminal launchers when a workspace is supplied.",
    ]
    return WorkspacePlan(
        workspace=str(workspace) if workspace is not None else None,
        desktops=desktops,
        notes=notes,
    )


def current_workspace_status(desktop_count: int | None = None) -> WorkspacePlan:
    ensure_windows()
    resolved_count = desktop_count if desktop_count is not None else get_virtual_desktop_count()
    if resolved_count < 1:
        raise ValueError("Desktop count must be at least 1.")

    desktops = collect_desktop_plans(
        resolved_count,
        lambda desktop_number: current_desktop_status(desktop_name=f"Desktop {desktop_number}"),
    )
    return WorkspacePlan(desktops=desktops)


def collect_desktop_plans(
    desktop_count: int,
    build_desktop: Callable[[int], DesktopPlan],
    *,
    settle_seconds: float = 0.35,
) -> list[DesktopPlan]:
    ensure_windows()
    if desktop_count < 1:
        raise ValueError("Desktop count must be at least 1.")

    switch_leftmost(desktop_count + 2)
    time.sleep(0.25)

    desktops: list[DesktopPlan] = []
    for index in range(desktop_count):
        desktop_number = index + 1
        desktops.append(build_desktop(desktop_number))
        if index < desktop_count - 1:
            move_right(1)
            time.sleep(settle_seconds)

    switch_leftmost(desktop_count + 2)
    return desktops


def capture_current_desktop_plan(
    desktop_number: int,
    workspace: Path | None,
    *,
    desktop_name: str | None = None,
) -> DesktopPlan:
    windows = list_current_desktop_windows()
    return DesktopPlan(
        name=desktop_name or f"Desktop {desktop_number}",
        launch=build_launch_entries_for_desktop(windows, desktop_number, workspace),
        captured_windows=windows,
    )


def current_desktop_status(*, desktop_name: str | None = None) -> DesktopPlan:
    return DesktopPlan(name=desktop_name or "Current Desktop", captured_windows=list_current_desktop_windows())


def render_workspace_visualizer(plan: WorkspacePlan, *, width: int = 84) -> str:
    screens = monitor_display_areas()
    if not screens:
        return "No monitors detected."

    min_left = min(screen.bounds.left for screen in screens)
    min_top = min(screen.bounds.top for screen in screens)
    max_right = max(screen.bounds.right for screen in screens)
    max_bottom = max(screen.bounds.bottom for screen in screens)
    total_width = max(1, max_right - min_left)
    total_height = max(1, max_bottom - min_top)
    scale_x = width / total_width
    height = max(12, round(total_height * scale_x * 0.35))

    lines = ["Monitors"]
    for screen in screens:
        lines.append(
            f"- Screen {screen.screen_number}: left={screen.bounds.left}, top={screen.bounds.top}, "
            f"width={screen.bounds.width}, height={screen.bounds.height}"
        )
    lines.extend(
        [
            "",
            "Monitor Map",
            _render_monitor_map(screens, min_left, min_top, total_width, total_height, width, height),
        ]
    )
    for desktop in plan.desktops:
        lines.append("")
        lines.append(desktop.name)
        lines.extend(_render_desktop_summary(desktop, screens))
        lines.append("")
        lines.append(_render_desktop_map(desktop, screens, min_left, min_top, total_width, total_height, width, height))
    return "\n".join(lines)


def render_planned_workspace_visualizer(plan: WorkspacePlan, *, width: int = 84) -> str:
    screens = monitor_display_areas()
    if not screens:
        return "No monitors detected."

    min_left = min(screen.bounds.left for screen in screens)
    min_top = min(screen.bounds.top for screen in screens)
    max_right = max(screen.bounds.right for screen in screens)
    max_bottom = max(screen.bounds.bottom for screen in screens)
    total_width = max(1, max_right - min_left)
    total_height = max(1, max_bottom - min_top)
    scale_x = width / total_width
    height = max(12, round(total_height * scale_x * 0.35))

    lines = ["Planned Monitors"]
    for screen in screens:
        lines.append(
            f"- Screen {screen.screen_number}: left={screen.bounds.left}, top={screen.bounds.top}, "
            f"width={screen.bounds.width}, height={screen.bounds.height}"
        )
    lines.extend(
        [
            "",
            "Planned Monitor Map",
            _render_monitor_map(screens, min_left, min_top, total_width, total_height, width, height),
        ]
    )
    for desktop in plan.desktops:
        lines.append("")
        lines.append(f"{desktop.name} (planned)")
        lines.extend(_render_planned_desktop_summary(desktop, screens))
        lines.append("")
        lines.append(
            _render_planned_desktop_map(desktop, screens, min_left, min_top, total_width, total_height, width, height)
        )
    return "\n".join(lines)


def render_workspace_diff(plan: WorkspacePlan, actual_plan: WorkspacePlan) -> str:
    lines = ["Workspace Diff"]
    for index, planned_desktop in enumerate(plan.desktops):
        actual_desktop = (
            actual_plan.desktops[index]
            if index < len(actual_plan.desktops)
            else DesktopPlan(name=f"Desktop {index + 1}")
        )
        lines.append("")
        lines.append(f"{planned_desktop.name}")
        matches_by_entry, matches_by_window = _match_desktop_entries_to_windows(
            planned_desktop, actual_desktop, plan.workspace
        )
        planned_by_screen = _planned_names_by_screen(planned_desktop)
        actual_by_screen = _actual_names_by_screen(actual_desktop)
        all_screens = sorted(set(planned_by_screen) | set(actual_by_screen))
        for screen_number in all_screens:
            lines.append(f"Screen {screen_number}")
            planned_names = planned_by_screen.get(screen_number, [])
            actual_names = actual_by_screen.get(screen_number, [])
            screen_entry_indexes = [
                entry_index
                for entry_index, entry in enumerate(planned_desktop.launch)
                if entry.placement is not None and entry.placement.screen == screen_number
            ]
            screen_window_indexes = [
                window_index
                for window_index, window in enumerate(actual_desktop.captured_windows)
                if window.screen_number == screen_number
            ]
            matched = [
                _format_entry_window_match(
                    planned_desktop.launch[entry_index], actual_desktop.captured_windows[window_index]
                )
                for entry_index in screen_entry_indexes
                for window_index in [matches_by_entry.get(entry_index)]
                if window_index is not None
                and actual_desktop.captured_windows[window_index].screen_number == screen_number
            ]
            misplaced = [
                _format_screen_mismatch(
                    planned_desktop.launch[entry_index], actual_desktop.captured_windows[window_index], screen_number
                )
                for entry_index in screen_entry_indexes
                for window_index in [matches_by_entry.get(entry_index)]
                if window_index is not None
                and actual_desktop.captured_windows[window_index].screen_number != screen_number
            ]
            missing = [
                planned_desktop.launch[entry_index].name
                for entry_index in screen_entry_indexes
                if entry_index not in matches_by_entry
            ]
            borrowed: list[str] = []
            for window_index in screen_window_indexes:
                if window_index not in matches_by_window:
                    continue
                matched_entry = planned_desktop.launch[matches_by_window[window_index]]
                if matched_entry.placement is None or matched_entry.placement.screen == screen_number:
                    continue
                borrowed.append(_format_borrowed_window(actual_desktop.captured_windows[window_index], matched_entry))
            extra = [
                _actual_window_label(actual_desktop.captured_windows[window_index])
                for window_index in screen_window_indexes
                if window_index not in matches_by_window
            ]
            lines.append(f"  planned: {', '.join(planned_names) or '-'}")
            lines.append(f"  actual:  {', '.join(actual_names) or '-'}")
            if matched:
                lines.append(f"  matched: {', '.join(matched)}")
            if misplaced:
                lines.append(f"  misplaced: {', '.join(misplaced)}")
            if borrowed:
                lines.append(f"  borrowed: {', '.join(borrowed)}")
            if not missing and not extra and not misplaced and not borrowed:
                lines.append("  status:  ok")
            else:
                if missing:
                    lines.append(f"  missing: {', '.join(missing)}")
                if extra:
                    lines.append(f"  extra:   {', '.join(extra)}")
    return "\n".join(lines)


def _planned_names_by_screen(desktop: DesktopPlan) -> dict[int, list[str]]:
    result: dict[int, list[str]] = {}
    for entry in desktop.launch:
        if entry.placement is None:
            continue
        result.setdefault(entry.placement.screen, []).append(entry.name)
    return result


def _actual_names_by_screen(desktop: DesktopPlan) -> dict[int, list[str]]:
    result: dict[int, list[str]] = {}
    for window in desktop.captured_windows:
        if window.screen_number is None:
            continue
        result.setdefault(window.screen_number, []).append(_actual_window_label(window))
    return result


def _actual_window_label(window: WindowSnapshot) -> str:
    process_label = Path(window.process_name).stem if window.process_name else None
    if window.title and process_label:
        return truncate_text(f"{window.title} [{process_label}]", 48)
    if window.title:
        return truncate_text(window.title, 48)
    if process_label:
        return process_label
    return "<unknown window>"


def _match_desktop_entries_to_windows(
    planned_desktop: DesktopPlan,
    actual_desktop: DesktopPlan,
    workspace: str | None,
) -> tuple[dict[int, int], dict[int, int]]:
    scored_matches: list[tuple[int, int, int]] = []
    for entry_index, entry in enumerate(planned_desktop.launch):
        for window_index, window in enumerate(actual_desktop.captured_windows):
            score = captured_window_match_score(entry, window, workspace)
            if score > 0:
                scored_matches.append((score, entry_index, window_index))

    scored_matches.sort(reverse=True)
    matches_by_entry: dict[int, int] = {}
    matches_by_window: dict[int, int] = {}
    for _score, entry_index, window_index in scored_matches:
        if entry_index in matches_by_entry or window_index in matches_by_window:
            continue
        matches_by_entry[entry_index] = window_index
        matches_by_window[window_index] = entry_index
    return matches_by_entry, matches_by_window


def _format_entry_window_match(entry: LaunchEntry, window: WindowSnapshot) -> str:
    return f"{entry.name} <- {_actual_window_label(window)}"


def _format_screen_mismatch(entry: LaunchEntry, window: WindowSnapshot, planned_screen: int) -> str:
    actual_screen = window.screen_number if window.screen_number is not None else "?"
    return f"{entry.name} -> {_actual_window_label(window)} on screen {actual_screen} (planned {planned_screen})"


def _format_borrowed_window(window: WindowSnapshot, entry: LaunchEntry) -> str:
    planned_screen = entry.placement.screen if entry.placement is not None else "?"
    return f"{_actual_window_label(window)} -> {entry.name} on screen {planned_screen}"


def _render_planned_desktop_summary(desktop: DesktopPlan, screens: list[DisplayArea]) -> list[str]:
    lines: list[str] = []
    entries_by_screen: dict[int, list[LaunchEntry]] = {screen.screen_number: [] for screen in screens}
    unplaced_entries: list[LaunchEntry] = []
    for entry in desktop.launch:
        if entry.placement is None or entry.placement.screen not in entries_by_screen:
            unplaced_entries.append(entry)
            continue
        entries_by_screen[entry.placement.screen].append(entry)

    legend = _planned_desktop_legend(desktop)
    for screen in screens:
        screen_entries = entries_by_screen[screen.screen_number]
        lines.append(f"Screen {screen.screen_number} ({len(screen_entries)} planned)")
        if not screen_entries:
            lines.append("  - empty")
            continue
        for entry in screen_entries:
            lines.append(f"  - {_planned_entry_summary(entry, legend)}")
    if unplaced_entries:
        lines.append(f"Unplaced ({len(unplaced_entries)} planned)")
        for entry in unplaced_entries:
            lines.append(f"  - {_planned_entry_summary(entry, legend)}")
    lines.append("Legend")
    for marker, label in legend.items():
        lines.append(f"  {marker}: {label}")
    return lines


def _render_planned_desktop_map(
    desktop: DesktopPlan,
    screens: list[DisplayArea],
    min_left: int,
    min_top: int,
    total_width: int,
    total_height: int,
    width: int,
    height: int,
) -> str:
    canvas = _blank_canvas(width, height)
    for screen in screens:
        _draw_rect(
            canvas,
            _scale_rect(screen.bounds, min_left, min_top, total_width, total_height, width, height),
            str(screen.screen_number),
        )
    marker_map = _marker_map_for_entries(desktop.launch)
    for entry in desktop.launch:
        if entry.placement is None:
            continue
        rect = placement_rect_for(entry.placement)
        marker = marker_map[id(entry)]
        _fill_rect(canvas, _scale_rect(rect, min_left, min_top, total_width, total_height, width, height), marker)
    return _canvas_to_text(canvas)


def _planned_desktop_legend(desktop: DesktopPlan) -> dict[str, str]:
    legend: dict[str, str] = {}
    marker_map = _marker_map_for_entries(desktop.launch)
    for entry in desktop.launch:
        legend[marker_map[id(entry)]] = entry.name
    return dict(sorted(legend.items()))


def _planned_entry_summary(entry: LaunchEntry, legend: dict[str, str]) -> str:
    marker = _marker_for_entry(entry, legend)
    parts = [marker, truncate_text(entry.name, 42), entry.type]
    if entry.placement is not None:
        parts.append(format_placement(entry.placement))
    summary = _entry_visual_summary(entry)
    if summary:
        parts.append(summary)
    return " | ".join(parts)


def _entry_visual_summary(entry: LaunchEntry) -> str | None:
    if entry.summary:
        return entry.summary
    if entry.type == "terminal":
        command = entry.command or entry.name
        if entry.cwd:
            return f"opens `{command}` in {entry.cwd}"
        return f"opens `{command}`"
    process_name = (entry.window_process_name or "").casefold()
    path = (entry.path or "").casefold()
    if process_name == "chrome.exe" or path.endswith("chrome.exe"):
        profile = _chrome_profile_label(entry.args)
        if profile:
            return f"opens Chrome profile {profile}"
        return "opens Chrome"
    return None


def _chrome_profile_label(args: list[str]) -> str | None:
    for arg in args:
        if arg.startswith("--profile-directory="):
            return arg.split("=", 1)[1]
    return None


def _marker_map_for_entries(entries: list[LaunchEntry]) -> dict[int, str]:
    return {id(entry): _styled_marker(index) for index, entry in enumerate(entries)}


def _marker_for_entry(entry: LaunchEntry, legend: dict[str, str]) -> str:
    for marker, label in legend.items():
        if label == entry.name:
            return marker
    return "?"


def _render_desktop_summary(desktop: DesktopPlan, screens: list[DisplayArea]) -> list[str]:
    lines: list[str] = []
    windows_by_screen: dict[int, list[WindowSnapshot]] = {screen.screen_number: [] for screen in screens}
    unplaced_windows: list[WindowSnapshot] = []
    for window in desktop.captured_windows:
        if window.screen_number is None or window.screen_number not in windows_by_screen:
            unplaced_windows.append(window)
            continue
        windows_by_screen[window.screen_number].append(window)

    legend = _desktop_legend(desktop)
    for screen in screens:
        screen_windows = windows_by_screen[screen.screen_number]
        lines.append(f"Screen {screen.screen_number} ({len(screen_windows)} windows)")
        if not screen_windows:
            lines.append("  - empty")
            continue
        for window in screen_windows:
            summary = _window_summary(window, legend)
            lines.append(f"  - {summary}")
    if unplaced_windows:
        lines.append(f"Unplaced ({len(unplaced_windows)} windows)")
        for window in unplaced_windows:
            lines.append(f"  - {_window_summary(window, legend)}")
    lines.append("Legend")
    for marker, label in legend.items():
        lines.append(f"  {marker}: {label}")
    return lines


def _window_summary(window: WindowSnapshot, legend: dict[str, str]) -> str:
    marker = _marker_for_window(window, legend)
    parts = [marker, truncate_text(window.title, 42)]
    if window.process_name:
        parts.append(Path(window.process_name).stem)
    if window.inferred_placement is not None:
        parts.append(format_placement(window.inferred_placement))
    return " | ".join(parts)


def _desktop_legend(desktop: DesktopPlan) -> dict[str, str]:
    legend: dict[str, str] = {}
    marker_map = _marker_map_for_windows(desktop.captured_windows)
    for window in desktop.captured_windows:
        legend[marker_map[id(window)]] = window.process_name or truncate_text(window.title, 32)
    return dict(sorted(legend.items()))


def truncate_text(value: str, limit: int) -> str:
    if len(value) <= limit:
        return value
    return value[: limit - 3] + "..."


def _render_monitor_map(
    screens: list[DisplayArea],
    min_left: int,
    min_top: int,
    total_width: int,
    total_height: int,
    width: int,
    height: int,
) -> str:
    canvas = _blank_canvas(width, height)
    for screen in screens:
        _draw_rect(
            canvas,
            _scale_rect(screen.bounds, min_left, min_top, total_width, total_height, width, height),
            str(screen.screen_number),
        )
    return _canvas_to_text(canvas)


def _render_desktop_map(
    desktop: DesktopPlan,
    screens: list[DisplayArea],
    min_left: int,
    min_top: int,
    total_width: int,
    total_height: int,
    width: int,
    height: int,
) -> str:
    canvas = _blank_canvas(width, height)
    for screen in screens:
        _draw_rect(
            canvas,
            _scale_rect(screen.bounds, min_left, min_top, total_width, total_height, width, height),
            str(screen.screen_number),
        )
    marker_map = _marker_map_for_windows(desktop.captured_windows)
    for window in desktop.captured_windows:
        if window.bounds is None:
            continue
        marker = marker_map[id(window)]
        _fill_rect(
            canvas, _scale_rect(window.bounds, min_left, min_top, total_width, total_height, width, height), marker
        )
    return _canvas_to_text(canvas)


def _styled_marker(index: int) -> str:
    return WINDOW_MARKER_BLOCKS[index % len(WINDOW_MARKER_BLOCKS)]


def _marker_map_for_windows(windows: list[WindowSnapshot]) -> dict[int, str]:
    return {id(window): _styled_marker(index) for index, window in enumerate(windows)}


def _marker_for_window(window: WindowSnapshot, legend: dict[str, str]) -> str:
    target = window.process_name or truncate_text(window.title, 32)
    for marker, label in legend.items():
        if label == target:
            return marker
    return "?"


def _blank_canvas(width: int, height: int) -> list[list[str]]:
    return [[" " for _ in range(width)] for _ in range(height)]


def _scale_rect(
    rect: Rect,
    min_left: int,
    min_top: int,
    total_width: int,
    total_height: int,
    width: int,
    height: int,
) -> Rect:
    scaled_left = max(0, round(((rect.left - min_left) / total_width) * (width - 1)))
    scaled_top = max(0, round(((rect.top - min_top) / total_height) * (height - 1)))
    scaled_width = max(2, round((rect.width / total_width) * (width - 1)))
    scaled_height = max(2, round((rect.height / total_height) * (height - 1)))
    return Rect(left=scaled_left, top=scaled_top, width=scaled_width, height=scaled_height)


def _draw_rect(canvas: list[list[str]], rect: Rect, label: str) -> None:
    left = rect.left
    top = rect.top
    width = rect.width
    height = rect.height
    max_y = len(canvas) - 1
    max_x = len(canvas[0]) - 1
    right = min(max_x, left + width - 1)
    bottom = min(max_y, top + height - 1)
    for x in range(left, right + 1):
        canvas[top][x] = "-"
        canvas[bottom][x] = "-"
    for y in range(top, bottom + 1):
        canvas[y][left] = "|"
        canvas[y][right] = "|"
    canvas[top][left] = "+"
    canvas[top][right] = "+"
    canvas[bottom][left] = "+"
    canvas[bottom][right] = "+"
    if top + 1 <= max_y and left + 1 <= max_x:
        for offset, char in enumerate(label[: max(0, right - left - 1)]):
            if left + 1 + offset < right:
                canvas[top + 1][left + 1 + offset] = char


def _fill_rect(canvas: list[list[str]], rect: Rect, marker: str) -> None:
    left = rect.left
    top = rect.top
    width = rect.width
    height = rect.height
    max_y = len(canvas) - 1
    max_x = len(canvas[0]) - 1
    right = min(max_x, left + width - 1)
    bottom = min(max_y, top + height - 1)
    for y in range(max(0, top + 1), max(0, bottom)):
        for x in range(max(0, left + 1), max(0, right)):
            canvas[y][x] = marker


def _canvas_to_text(canvas: list[list[str]]) -> str:
    return "\n".join("".join(row).rstrip() for row in canvas)


def monitor_display_areas() -> list[DisplayArea]:
    ensure_windows()
    import win32api

    monitors = win32api.EnumDisplayMonitors()
    areas: list[DisplayArea] = []
    for monitor in monitors:
        handle = monitor[0]
        get_monitor_info = cast(Callable[[Any], dict[str, Any]], win32api.GetMonitorInfo)
        info = get_monitor_info(handle)
        raw_work = cast(tuple[int, int, int, int], info["Work"])
        left, top, right, bottom = raw_work
        areas.append(
            DisplayArea(
                screen_number=0,
                bounds=Rect(left=left, top=top, width=right - left, height=bottom - top),
            )
        )
    areas.sort(key=lambda area: (area.bounds.left, area.bounds.top))
    for index, area in enumerate(areas, start=1):
        area.screen_number = index
    return areas


def build_bespoke_machine_plan(workspace: Path) -> WorkspacePlan:
    return load_machine_plan_template(workspace)


def restore_workspace(plan: WorkspacePlan, dry_run: bool = False, logger: RestoreRunLogger | None = None) -> list[str]:
    return restore_workspace_with_options(
        plan, dry_run=dry_run, close_existing=False, diff_existing=True, logger=logger
    )


def restore_workspace_with_options(
    plan: WorkspacePlan,
    *,
    dry_run: bool = False,
    close_existing: bool = False,
    diff_existing: bool = False,
    logger: RestoreRunLogger | None = None,
) -> list[str]:
    actions: list[str] = []
    pending_second_pass_entries: dict[int, list[LaunchEntry]] = {}
    if not plan.desktops:
        return ["No desktops configured."]

    if logger is not None:
        logger.log(
            f"Starting restore dry_run={dry_run} close_existing={close_existing} diff_existing={diff_existing} "
            f"desktops={len(plan.desktops)} workspace={plan.workspace}"
        )

    preserved_hwnds: set[int] = set()
    reusable_windows: list[LiveWindow] = []
    if not dry_run:
        ensure_windows()
        if logger is not None:
            logger.log("Ensured Windows environment is available")
        ensure_desktop_count(len(plan.desktops), plan.switch_delay_ms / 1000)
        if logger is not None:
            logger.log(f"Ensured desktop count is at least {len(plan.desktops)}")
        preserved_hwnds = current_window_handles_to_preserve()
        if logger is not None and preserved_hwnds:
            logger.log(f"Preserving {len(preserved_hwnds)} invoking window(s) from reuse/close handling")
        if close_existing:
            pass
        if diff_existing:
            reusable_windows = inventory_reusable_windows(excluded_hwnds=preserved_hwnds)
            if logger is not None:
                logger.log(f"Inventory collected {len(reusable_windows)} reusable window(s)")
        switch_leftmost(len(plan.desktops) + 2)
        if logger is not None:
            logger.log("Switched to the leftmost desktop")
        time.sleep(plan.switch_delay_ms / 1000)

    for desktop_index, desktop in enumerate(plan.desktops, start=1):
        if desktop_index > 1 and not dry_run:
            move_right(1)
            if logger is not None:
                logger.log(f"Moved to desktop {desktop_index}")
            time.sleep(plan.switch_delay_ms / 1000)

        current_desktop = None
        if not dry_run:
            current_desktop = current_desktop_status(desktop_name=desktop.name)
            if logger is not None:
                logger.log(
                    f"Captured desktop {desktop_index} status before restore: "
                    f"{len(current_desktop.captured_windows)} visible window(s)"
                )

        desktop_actions, reusable_windows, desktop_pending_second_pass_entries = restore_desktop_with_options(
            desktop,
            desktop_index,
            workspace=plan.workspace,
            dry_run=dry_run,
            close_existing=close_existing,
            diff_existing=diff_existing,
            logger=logger,
            preserved_hwnds=preserved_hwnds,
            reusable_windows=reusable_windows,
            current_desktop=current_desktop,
        )
        actions.extend(desktop_actions)
        if desktop_pending_second_pass_entries:
            pending_second_pass_entries[desktop_index] = desktop_pending_second_pass_entries

    if not dry_run:
        if pending_second_pass_entries:
            switch_leftmost(len(plan.desktops) + 2)
            if logger is not None:
                logger.log("Returned to the leftmost desktop")
                logger.log(
                    "Second pass needed for "
                    f"{sum(len(entries) for entries in pending_second_pass_entries.values())} entry(s)"
                )
            time.sleep(plan.switch_delay_ms / 1000)
            second_pass_actions = apply_second_pass_placements(
                plan,
                logger=logger,
                entries_by_desktop=pending_second_pass_entries,
            )
            actions.extend(second_pass_actions)
        elif logger is not None:
            logger.log("First pass fully successful; skipped second-pass placement")

    if logger is not None:
        logger.log("Restore finished successfully")

    return actions


def restore_desktop_with_options(
    desktop: DesktopPlan,
    desktop_index: int,
    *,
    workspace: str | None,
    dry_run: bool,
    close_existing: bool,
    diff_existing: bool,
    logger: RestoreRunLogger | None,
    preserved_hwnds: set[int],
    reusable_windows: list[LiveWindow],
    current_desktop: DesktopPlan | None = None,
) -> tuple[list[str], list[LiveWindow], list[LaunchEntry]]:
    del current_desktop
    actions = [f"Desktop {desktop_index}: {desktop.name}"]
    pending_second_pass_entries: list[LaunchEntry] = []
    if logger is not None:
        logger.log(f"Processing desktop {desktop_index}: {desktop.name}")

    if close_existing:
        if dry_run:
            actions.append("  - close existing windows on this desktop")
        else:
            closed_count = close_current_desktop_windows(preserved_hwnds=preserved_hwnds)
            actions.append(f"  - close existing windows on this desktop ({closed_count} requested)")
            if logger is not None:
                logger.log(f"Requested close for {closed_count} existing window(s) on {desktop.name}")
            time.sleep(0.5)

    for entry in desktop.launch:
        action = describe_launch(entry, workspace)
        reusable_window = None
        if diff_existing and not close_existing:
            reusable_window = match_reusable_window(
                entry,
                reusable_windows,
                workspace,
                target_desktop_number=desktop_index,
            )

        if reusable_window is not None:
            reuse_note = f"reuse window `{entry.name}`"
            if reusable_window.desktop_number is not None:
                reuse_note += f" from desktop {reusable_window.desktop_number}"
            actions.append(f"  - {reuse_note}")
            if logger is not None:
                logger.log(f"Reusing window {reusable_window.hwnd} for {entry.name}")
            if not dry_run:
                try:
                    move_existing_window_to_entry(reusable_window, desktop_index, entry)
                    reusable_windows = [window for window in reusable_windows if window.hwnd != reusable_window.hwnd]
                    if entry.placement is not None and entry.type != "terminal":
                        if is_window_target_confirmed(reusable_window.hwnd, desktop_index, entry):
                            if logger is not None:
                                logger.log(f"First-pass placement verified for {entry.name}")
                        else:
                            pending_second_pass_entries.append(entry)
                            if logger is not None:
                                logger.log(f"Deferred second-pass placement for {entry.name}")
                    continue
                except Exception as err:
                    if logger is not None:
                        logger.log(f"FAILED reuse {entry.name}: {err}; falling back to relaunch")
            else:
                continue

        actions.append(f"  - {action}")
        if logger is not None:
            logger.log(action)
        if not dry_run:
            try:
                launch_entry(entry, workspace)
            except Exception as err:
                if logger is not None:
                    logger.log(f"FAILED {entry.name}: {err}")
                raise
            time.sleep(max(entry.delay_ms, 0) / 1000)
            if entry.placement:
                try:
                    apply_window_placement(entry)
                    if logger is not None:
                        logger.log(f"Applied placement {entry.placement.to_dict()} to {entry.name}")
                    if entry.type != "terminal":
                        if is_entry_target_confirmed(entry, desktop_index, timeout_seconds=0.35):
                            if logger is not None:
                                logger.log(f"First-pass placement verified for {entry.name}")
                        else:
                            pending_second_pass_entries.append(entry)
                            if logger is not None:
                                logger.log(f"Deferred second-pass placement for {entry.name}")
                except Exception as err:
                    if logger is not None:
                        logger.log(f"FAILED placement {entry.name}: {err}")

    if logger is not None:
        if pending_second_pass_entries:
            logger.log(
                f"Desktop {desktop_index} first pass incomplete; "
                f"{len(pending_second_pass_entries)} entry(s) queued for second pass"
            )
        else:
            logger.log(f"Desktop {desktop_index} first pass fully successful")

    return actions, reusable_windows, pending_second_pass_entries


def find_launch_entry(plan: WorkspacePlan, desktop_name: str, entry_name: str) -> tuple[int, DesktopPlan, LaunchEntry]:
    for desktop_index, desktop in enumerate(plan.desktops, start=1):
        if desktop.name != desktop_name:
            continue
        for entry in desktop.launch:
            if entry.name == entry_name:
                return desktop_index, desktop, entry
        raise ValueError(f"Entry not found on desktop `{desktop_name}`: {entry_name}")
    raise ValueError(f"Desktop not found: {desktop_name}")


def launch_single_entry(
    plan: WorkspacePlan,
    desktop_name: str,
    entry_name: str,
    *,
    dry_run: bool = False,
    logger: RestoreRunLogger | None = None,
) -> list[str]:
    desktop_index, desktop, entry = find_launch_entry(plan, desktop_name, entry_name)
    actions = [f"Desktop {desktop_index}: {desktop.name}", f"  - {describe_launch(entry, plan.workspace)}"]

    if logger is not None:
        logger.log(f"Single-entry launch dry_run={dry_run} desktop={desktop.name} entry={entry.name}")

    if dry_run:
        return actions

    launch_entry(entry, plan.workspace)
    if logger is not None:
        logger.log(f"Launched single entry: {entry.name}")
    time.sleep(max(entry.delay_ms, 0) / 1000)
    if entry.placement:
        apply_window_placement(entry)
        if logger is not None:
            logger.log(f"Applied placement {entry.placement.to_dict()} to {entry.name}")
    return actions


def inventory_reusable_windows(*, excluded_hwnds: set[int] | None = None) -> list[LiveWindow]:
    ensure_windows()
    import win32con
    import win32gui
    import win32process

    current_pid = os.getpid()
    excluded = excluded_hwnds or set()
    windows: list[LiveWindow] = []

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if hwnd in excluded:
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True

        title = win32gui.GetWindowText(hwnd).strip()
        if not title or title in IGNORED_WINDOW_TITLES:
            return True

        get_window_long = cast(Callable[[int, int], int], win32gui.GetWindowLong)
        ex_style = get_window_long(hwnd, win32con.GWL_EXSTYLE)
        if ex_style & win32con.WS_EX_TOOLWINDOW:
            return True

        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if pid in {0, current_pid}:
            return True

        process_name, exe_path = get_process_details(pid)
        if process_name and process_name.lower() in IGNORED_PROCESS_NAMES:
            return True

        inferred_placement = infer_placement_for_window(hwnd)
        bounds = window_bounds(hwnd)

        windows.append(
            LiveWindow(
                hwnd=hwnd,
                title=title,
                process_name=process_name,
                exe_path=exe_path,
                class_name=win32gui.GetClassName(hwnd),
                desktop_number=get_window_desktop_number(hwnd),
                screen_number=inferred_placement.screen
                if inferred_placement is not None
                else screen_number_for_window(hwnd),
                inferred_placement=inferred_placement,
                bounds=bounds,
            )
        )
        return True

    win32gui.EnumWindows(callback, 0)
    windows.sort(key=lambda window: ((window.process_name or "").lower(), window.title.lower(), window.hwnd))
    return windows


def match_reusable_window(
    entry: LaunchEntry,
    windows: list[LiveWindow],
    workspace: str | None,
    *,
    target_desktop_number: int | None = None,
) -> LiveWindow | None:
    best_window: LiveWindow | None = None
    best_score = 0
    for window in windows:
        score = reusable_window_match_score(entry, window, workspace, target_desktop_number=target_desktop_number)
        if score > best_score:
            best_score = score
            best_window = window
    return best_window


def reusable_window_match_score(
    entry: LaunchEntry,
    window: LiveWindow,
    workspace: str | None,
    *,
    target_desktop_number: int | None = None,
) -> int:
    score = _window_identity_match_score(entry, window.title, window.process_name, workspace)
    if score <= 0:
        return 0

    if target_desktop_number is not None and window.desktop_number == target_desktop_number:
        score += 120

    if (
        entry.placement is not None
        and window.screen_number is not None
        and entry.placement.screen == window.screen_number
    ):
        score += 80

    if entry.placement is not None and window.inferred_placement is not None:
        if entry.placement.to_dict() == window.inferred_placement.to_dict():
            score += 140
        elif normalized_placement_rect(entry.placement) == normalized_placement_rect(window.inferred_placement):
            score += 90
    elif entry.placement is not None and window.bounds is not None:
        target_bounds = placement_rect_for(entry.placement)
        score += int(_rect_similarity(window.bounds, target_bounds) * 60)

    return score


def captured_window_match_score(entry: LaunchEntry, window: WindowSnapshot, workspace: str | None) -> int:
    score = _window_identity_match_score(entry, window.title, window.process_name, workspace)
    if score <= 0:
        return 0

    if (
        entry.placement is not None
        and window.screen_number is not None
        and entry.placement.screen == window.screen_number
    ):
        score += 80

    if entry.placement is not None and window.inferred_placement is not None:
        if entry.placement.to_dict() == window.inferred_placement.to_dict():
            score += 120
        elif normalized_placement_rect(entry.placement) == normalized_placement_rect(window.inferred_placement):
            score += 80

    return score


def _window_identity_match_score(
    entry: LaunchEntry,
    window_title_value: str,
    window_process_name: str | None,
    workspace: str | None,
) -> int:
    score = 0
    target_title = (entry.window_title or "").strip().casefold()
    window_title = window_title_value.casefold()
    if target_title:
        if window_title == target_title:
            score += 200
        elif target_title in window_title:
            score += 150

    process_target = expected_process_name(entry, workspace)
    if process_target and window_process_name and process_target == window_process_name.casefold():
        score += 100

    entry_name = entry.name.casefold()
    if entry_name and entry_name in window_title:
        score += 25

    return score


def expected_process_name(entry: LaunchEntry, workspace: str | None) -> str | None:
    if entry.window_process_name:
        return entry.window_process_name.casefold()
    resolved_path = substitute_workspace(entry.path, workspace)
    if resolved_path:
        return Path(resolved_path).name.casefold()
    return None


def move_existing_window_to_entry(window: LiveWindow, desktop_index: int, entry: LaunchEntry) -> None:
    current_desktop = get_window_desktop_number(window.hwnd)
    if current_desktop != desktop_index:
        move_window_to_desktop_number(window.hwnd, desktop_index)
    if entry.placement and not window_matches_placement(window.hwnd, entry.placement):
        move_window(window.hwnd, placement_rect_for(entry.placement))


def window_matches_placement(hwnd: int, placement: PlacementSpec, *, minimum_similarity: float = 0.92) -> bool:
    current_bounds = window_bounds(hwnd)
    if current_bounds is None:
        return False
    target_bounds = placement_rect_for(placement)
    return _rect_similarity(current_bounds, target_bounds) >= minimum_similarity


def apply_second_pass_placements(
    plan: WorkspacePlan,
    logger: RestoreRunLogger | None = None,
    *,
    entries_by_desktop: dict[int, list[LaunchEntry]] | None = None,
) -> list[str]:
    actions: list[str] = []
    ensure_windows()
    switch_leftmost(len(plan.desktops) + 2)
    time.sleep(plan.switch_delay_ms / 1000)

    for desktop_index, desktop in enumerate(plan.desktops, start=1):
        if desktop_index > 1:
            move_right(1)
            time.sleep(plan.switch_delay_ms / 1000)
        desktop_entries = (
            entries_by_desktop.get(desktop_index, []) if entries_by_desktop is not None else desktop.launch
        )
        if not desktop_entries:
            continue
        actions.append(f"Desktop {desktop_index}: second-pass placement")
        for entry in desktop_entries:
            if entry.placement is None:
                continue
            if entry.type == "terminal":
                if logger is not None:
                    logger.log(f"Skipped second-pass placement for terminal {entry.name}")
                continue
            try:
                existing_hwnd = None
                if entry.window_title:
                    existing_hwnd = wait_for_window_by_title(entry.window_title, timeout_seconds=0.2)
                if existing_hwnd is None and entry.window_process_name:
                    existing_hwnd = wait_for_window_by_process(entry.window_process_name, timeout_seconds=0.2)
                if existing_hwnd is not None and window_matches_placement(existing_hwnd, entry.placement):
                    continue
                applied = apply_window_placement(entry, timeout_seconds=1.0)
            except Exception as err:
                if logger is not None:
                    logger.log(f"FAILED second-pass placement {entry.name}: {err}")
                continue
            if applied:
                actions.append(f"  - reposition `{entry.name}`")
                if logger is not None:
                    logger.log(f"Second-pass placement applied to {entry.name}")

    switch_leftmost(len(plan.desktops) + 2)
    time.sleep(plan.switch_delay_ms / 1000)
    return actions


def is_entry_target_confirmed(entry: LaunchEntry, desktop_index: int, *, timeout_seconds: float = 0.35) -> bool:
    hwnd = wait_for_window_for_entry(entry, timeout_seconds=timeout_seconds)
    if hwnd is None:
        return False
    return is_window_target_confirmed(hwnd, desktop_index, entry)


def is_window_target_confirmed(hwnd: int, desktop_index: int, entry: LaunchEntry) -> bool:
    current_desktop = get_window_desktop_number(hwnd)
    if current_desktop is not None and current_desktop != desktop_index:
        return False
    if entry.placement is None:
        return True
    return window_matches_placement(hwnd, entry.placement)


def get_window_desktop_number(hwnd: int) -> int | None:
    ensure_windows()
    try:
        import pyvda  # pyright: ignore[reportMissingImports]

        desktop = pyvda.AppView(hwnd=hwnd).desktop
        return cast(int, desktop.number)
    except Exception:
        return None


def move_window_to_desktop_number(hwnd: int, desktop_index: int) -> None:
    ensure_windows()
    import pyvda  # pyright: ignore[reportMissingImports]

    pyvda.AppView(hwnd=hwnd).move(pyvda.VirtualDesktop(number=desktop_index))


def current_window_handles_to_preserve() -> set[int]:
    ensure_windows()
    import win32gui

    handles: set[int] = set()
    foreground = cast(int, win32gui.GetForegroundWindow())
    if foreground:
        handles.add(foreground)

    console = cast(int, ctypes.windll.kernel32.GetConsoleWindow())
    if console:
        handles.add(console)
    return handles


def close_current_desktop_windows(*, preserved_hwnds: set[int] | None = None) -> int:
    handles = list_current_desktop_window_handles(preserved_hwnds=preserved_hwnds)
    for hwnd in handles:
        request_close_window(hwnd)
    return len(handles)


def request_close_window(hwnd: int) -> None:
    ensure_windows()
    import win32con
    import win32gui

    win32gui.PostMessage(hwnd, win32con.WM_CLOSE, 0, 0)


def describe_launch(entry: LaunchEntry, workspace: str | None) -> str:
    if entry.type == "terminal":
        cwd = substitute_workspace(entry.cwd, workspace)
        command = substitute_workspace(entry.command, workspace) or ""
        return f"terminal `{entry.name}` -> {command} (cwd: {cwd})"
    if entry.type == "app":
        path = substitute_workspace(entry.path, workspace) or "<missing path>"
        args = " ".join(filter(None, (substitute_workspace(arg, workspace) for arg in entry.args)))
        return f"app `{entry.name}` -> {path}{(' ' + args) if args else ''}"
    command = substitute_workspace(entry.command, workspace) or "<missing command>"
    cwd = substitute_workspace(entry.cwd, workspace)
    if cwd:
        return f"command `{entry.name}` -> {command} (cwd: {cwd})"
    return f"command `{entry.name}` -> {command}"


def render_startup_script(
    repo_root: Path,
    config_path: Path,
    *,
    close_existing: bool = False,
    strict: bool = False,
    relaunch: bool = False,
) -> str:
    log_dir = workspace_logs_dir(config_path)
    bootstrap_log = log_dir / "startup-bootstrap.log"
    close_arg = " --close" if close_existing else ""
    strict_arg = " --strict" if strict else ""
    relaunch_arg = " --relaunch" if relaunch else ""
    restore_command = (
        f'uv run --no-sync utils workspace restore --config "{config_path}"{close_arg}{strict_arg}{relaunch_arg}'
    )
    return (
        f'@echo off\nsetlocal\nset "LOG_DIR={log_dir}"\n'
        'if not exist "%LOG_DIR%" mkdir "%LOG_DIR%"\n'
        f'echo [%date% %time%] Startup restore begin >> "{bootstrap_log}"\n'
        f'cd /d "{repo_root}"\n'
        f'echo [%date% %time%] Startup restore invoking: {restore_command} >> "{bootstrap_log}"\n'
        f'{restore_command} >> "{bootstrap_log}" 2>&1\n'
        f'echo [%date% %time%] Startup restore end errorlevel=%errorlevel% >> "{bootstrap_log}"\n'
        "endlocal\n"
    )


def launch_entry(entry: LaunchEntry, workspace: str | None) -> None:
    if entry.type == "terminal":
        command = build_terminal_command(entry, workspace)
        subprocess.Popen(command, creationflags=_console_creation_flags())
        return

    if entry.type == "app":
        path = substitute_workspace(entry.path, workspace)
        if not path:
            raise ValueError(f"Launch entry `{entry.name}` is missing a path.")
        expanded_path = os.path.expandvars(path)
        resolved_args = [arg for arg in (substitute_workspace(item, workspace) for item in entry.args) if arg]
        subprocess.Popen(
            [expanded_path, *resolved_args],
            creationflags=_detached_creation_flags(),
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        return

    command = substitute_workspace(entry.command, workspace)
    if not command:
        raise ValueError(f"Launch entry `{entry.name}` is missing a command.")
    cwd = substitute_workspace(entry.cwd, workspace)
    subprocess.Popen(
        ["cmd.exe", "/c", command],
        cwd=cwd,
        creationflags=_detached_creation_flags(),
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )


def build_terminal_command(entry: LaunchEntry, workspace: str | None) -> list[str]:
    cwd = substitute_workspace(entry.cwd, workspace)
    command = substitute_workspace(entry.command, workspace)
    if not cwd or not command:
        raise ValueError(f"Terminal entry `{entry.name}` must define both cwd and command.")

    if entry.shell == "wt-pwsh":
        wt_executable = find_windows_terminal_executable()
        title_arg = ["--title", entry.window_title] if entry.window_title else []
        return [
            wt_executable,
            "-w",
            "new",
            "new-tab",
            *title_arg,
            "--startingDirectory",
            cwd,
            "pwsh.exe",
            "-NoLogo",
            "-NoExit",
            "-EncodedCommand",
            _powershell_encoded_command(command),
        ]

    if entry.shell in {"powershell", "pwsh"}:
        shell_executable = "pwsh.exe" if entry.shell == "pwsh" else "powershell.exe"
        title_prefix = f'$Host.UI.RawUI.WindowTitle = "{entry.window_title}"; ' if entry.window_title else ""
        return [
            shell_executable,
            "-NoExit",
            "-Command",
            f'{title_prefix}Set-Location -LiteralPath "{cwd}"; {command}',
        ]

    title_prefix = f"title {entry.window_title} && " if entry.window_title else ""
    return ["cmd.exe", "/k", f'{title_prefix}cd /d "{cwd}" && {command}']


def find_windows_terminal_executable() -> str:
    candidate_paths = [
        Path.home() / "AppData" / "Local" / "Microsoft" / "WindowsApps" / "wt.exe",
        Path(r"C:\Users\ryan.kelly\AppData\Local\Microsoft\WindowsApps\wt.exe"),
    ]
    for candidate in candidate_paths:
        if candidate.exists():
            return str(candidate)
    return "wt.exe"


def _powershell_encoded_command(command: str) -> str:
    encoded_bytes = command.encode("utf-16le")
    return base64.b64encode(encoded_bytes).decode("ascii")


def monitor_work_areas() -> list[Rect]:
    return [area.bounds for area in monitor_display_areas()]


def monitor_work_area_by_slot(slot: str) -> Rect:
    areas = monitor_work_areas()
    if not areas:
        raise RuntimeError("No monitor work areas detected")

    if slot == "left":
        return areas[0]
    if slot == "right":
        return areas[-1]
    if slot == "center":
        return areas[len(areas) // 2]
    raise ValueError(f"Unknown monitor slot: {slot}")


def monitor_work_area_by_number(screen_number: int) -> Rect:
    areas = monitor_work_areas()
    if screen_number < 1 or screen_number > len(areas):
        raise ValueError(f"Screen number out of range: {screen_number}")
    return areas[screen_number - 1]


def apply_window_placement(entry: LaunchEntry, timeout_seconds: float = 10.0) -> bool:
    if not entry.placement:
        return False

    hwnd = wait_for_window_for_entry(entry, timeout_seconds=timeout_seconds)
    if hwnd is None:
        raise RuntimeError(f"Could not find window for placement: {entry.name}")

    rect = placement_rect_for(entry.placement)
    move_window(hwnd, rect)
    return True


def wait_for_window_for_entry(entry: LaunchEntry, timeout_seconds: float = 10.0) -> int | None:
    if entry.window_title:
        hwnd = wait_for_window_by_title(entry.window_title, timeout_seconds=timeout_seconds, exact=True)
        if hwnd is not None:
            return hwnd
        if entry.type == "terminal":
            return None

    if entry.window_process_name:
        hwnd = wait_for_window_by_process(
            entry.window_process_name,
            timeout_seconds=timeout_seconds,
            target_placement=entry.placement,
        )
        if hwnd is not None:
            return hwnd

    title = entry.window_title or entry.name
    return wait_for_window_by_title(title, timeout_seconds=timeout_seconds)


def wait_for_window_by_title(title: str, timeout_seconds: float = 10.0, *, exact: bool = False) -> int | None:
    ensure_windows()
    deadline = time.monotonic() + timeout_seconds
    target = title.casefold()

    while time.monotonic() < deadline:
        matches = collect_matching_windows(target, exact=exact)
        if matches:
            return matches[0]
        time.sleep(0.15)

    return None


def wait_for_window_by_process(
    process_name: str,
    timeout_seconds: float = 10.0,
    *,
    target_placement: PlacementSpec | None = None,
) -> int | None:
    ensure_windows()
    target = process_name.casefold()
    deadline = time.monotonic() + timeout_seconds

    while time.monotonic() < deadline:
        matches = collect_windows_matching_process(target)
        if matches:
            return choose_best_window_handle(matches, target_placement)
        time.sleep(0.15)

    return None


def collect_matching_windows(target: str, *, exact: bool = False) -> list[int]:
    ensure_windows()
    import win32gui

    collector = WindowHandleCollector()

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if not is_window_on_current_desktop(hwnd):
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True
        window_title = win32gui.GetWindowText(hwnd).strip()
        normalized = window_title.casefold()
        if window_title and ((exact and normalized == target) or (not exact and target in normalized)):
            collector.add(hwnd)
        return True

    win32gui.EnumWindows(callback, 0)
    return collector.handles


def collect_windows_matching_process(target_process_name: str) -> list[int]:
    ensure_windows()
    import win32gui
    import win32process

    collector = WindowHandleCollector()

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if not is_window_on_current_desktop(hwnd):
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True
        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if pid == 0:
            return True
        process_name, _ = get_process_details(pid)
        if process_name and process_name.casefold() == target_process_name:
            collector.add(hwnd)
        return True

    win32gui.EnumWindows(callback, 0)
    return collector.handles


def choose_best_window_handle(handles: list[int], placement: PlacementSpec | None) -> int:
    if not handles:
        raise ValueError("Expected at least one window handle")
    if placement is None:
        return handles[0]

    best_hwnd = handles[0]
    best_score = -1.0
    target_bounds = placement_rect_for(placement)
    for hwnd in handles:
        bounds = window_bounds(hwnd)
        if bounds is None:
            continue
        score = _rect_similarity(bounds, target_bounds)
        if score > best_score:
            best_score = score
            best_hwnd = hwnd
    return best_hwnd


def placement_rect_for(placement: PlacementSpec) -> Rect:
    rect = monitor_work_area_by_number(placement.screen)
    rect = _rect_from_layout(rect, placement.layout)
    if placement.subdivide:
        rect = _rect_from_layout(rect, placement.subdivide)
    return rect


def _rect_from_layout(rect: Rect, layout: PlacementLayout) -> Rect:
    if layout.mode == "full":
        return rect
    if layout.mode == "halves":
        return _rect_for_halves(rect, layout)
    if layout.mode == "thirds":
        x, w = _horizontal_fraction(rect.left, rect.width, 3, layout.slot)
        return Rect(left=x, top=rect.top, width=w, height=rect.height)
    if layout.mode == "two-thirds":
        x, w = _horizontal_two_thirds(rect.left, rect.width, layout.slot)
        return Rect(left=x, top=rect.top, width=w, height=rect.height)
    if layout.mode == "quarters":
        (x, w), (y, h) = _quarter_rect(rect.left, rect.top, rect.width, rect.height, layout.slot)
        return Rect(left=x, top=y, width=w, height=h)
    raise ValueError(f"Unknown layout mode: {layout.mode}")


def _rect_for_halves(rect: Rect, layout: PlacementLayout) -> Rect:
    orientation = layout.orientation or "vertical"
    if orientation == "vertical":
        x, w = _horizontal_fraction(rect.left, rect.width, 2, layout.slot)
        return Rect(left=x, top=rect.top, width=w, height=rect.height)
    if orientation == "horizontal":
        y, h = _vertical_fraction(rect.top, rect.height, 2, layout.slot)
        return Rect(left=rect.left, top=y, width=rect.width, height=h)
    raise ValueError(f"Unknown halves orientation: {orientation}")


def _horizontal_fraction(left: int, width: int, denominator: int, index: int) -> tuple[int, int]:
    if index < 1 or index > denominator:
        raise ValueError(f"Horizontal fraction index out of range: {index}/{denominator}")
    slice_width = max(1, width // denominator)
    x = left + slice_width * (index - 1)
    if index == denominator:
        return x, width - slice_width * (denominator - 1)
    return x, slice_width


def _vertical_fraction(top: int, height: int, denominator: int, index: int) -> tuple[int, int]:
    if index < 1 or index > denominator:
        raise ValueError(f"Vertical fraction index out of range: {index}/{denominator}")
    slice_height = max(1, height // denominator)
    y = top + slice_height * (index - 1)
    if index == denominator:
        return y, height - slice_height * (denominator - 1)
    return y, slice_height


def _horizontal_two_thirds(left: int, width: int, index: int) -> tuple[int, int]:
    third_width = max(1, width // 3)
    if index == 1:
        return left, third_width * 2
    if index == 2:
        return left + third_width, width - third_width
    raise ValueError(f"Two-thirds index out of range: {index}")


def _quarter_rect(left: int, top: int, width: int, height: int, index: int) -> tuple[tuple[int, int], tuple[int, int]]:
    if index == 1:
        return _horizontal_fraction(left, width, 2, 1), _vertical_fraction(top, height, 2, 1)
    if index == 2:
        return _horizontal_fraction(left, width, 2, 2), _vertical_fraction(top, height, 2, 1)
    if index == 3:
        return _horizontal_fraction(left, width, 2, 2), _vertical_fraction(top, height, 2, 2)
    if index == 4:
        return _horizontal_fraction(left, width, 2, 1), _vertical_fraction(top, height, 2, 2)
    raise ValueError(f"Quarter index out of range: {index}")


def primary_monitor_work_area() -> Rect:
    ensure_windows()
    import win32api
    import win32con

    monitor = win32api.MonitorFromPoint((0, 0), win32con.MONITOR_DEFAULTTOPRIMARY)
    monitor_info = win32api.GetMonitorInfo(monitor)
    left, top, right, bottom = cast(tuple[int, int, int, int], monitor_info["Work"])
    return Rect(left=left, top=top, width=right - left, height=bottom - top)


def move_window(hwnd: int, rect: Rect) -> None:
    ensure_windows()
    import win32con
    import win32gui

    adjusted_rect = adjust_rect_for_window_frame(hwnd, rect)
    win32gui.ShowWindow(hwnd, win32con.SW_RESTORE)
    win32gui.MoveWindow(hwnd, adjusted_rect.left, adjusted_rect.top, adjusted_rect.width, adjusted_rect.height, True)
    set_window_pos = cast(Callable[..., Any], win32gui.SetWindowPos)
    set_window_pos(
        hwnd,
        win32con.HWND_TOPMOST,
        0,
        0,
        0,
        0,
        win32con.SWP_NOMOVE | win32con.SWP_NOSIZE | win32con.SWP_NOACTIVATE,
    )
    set_window_pos(
        hwnd,
        win32con.HWND_NOTOPMOST,
        0,
        0,
        0,
        0,
        win32con.SWP_NOMOVE | win32con.SWP_NOSIZE | win32con.SWP_NOACTIVATE,
    )


def adjust_rect_for_window_frame(hwnd: int, target_rect: Rect) -> Rect:
    frame_rect = extended_frame_bounds(hwnd)
    window_rect = window_bounds(hwnd)
    if frame_rect is None or window_rect is None:
        return target_rect

    left_adjust = frame_rect.left - window_rect.left
    top_adjust = frame_rect.top - window_rect.top
    right_adjust = window_rect.right - frame_rect.right
    bottom_adjust = window_rect.bottom - frame_rect.bottom
    return Rect(
        left=target_rect.left - left_adjust,
        top=target_rect.top - top_adjust,
        width=target_rect.width + left_adjust + right_adjust,
        height=target_rect.height + top_adjust + bottom_adjust,
    )


def ensure_desktop_count(target_count: int, switch_delay_seconds: float) -> None:
    current_count = get_virtual_desktop_count()
    if current_count >= target_count:
        return

    switch_leftmost(current_count + 2)
    time.sleep(switch_delay_seconds)
    for _ in range(target_count - current_count):
        send_hotkey("create")
        time.sleep(switch_delay_seconds)


def get_virtual_desktop_count() -> int:
    ensure_windows()
    import winreg

    registry_paths = [
        r"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops",
    ]
    for registry_path in registry_paths:
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, registry_path) as key:
                value, _ = winreg.QueryValueEx(key, "VirtualDesktopIDs")
        except FileNotFoundError:
            continue

        if isinstance(value, bytes) and value:
            return max(1, len(value) // 16)

    return 1


def list_current_desktop_windows() -> list[WindowSnapshot]:
    ensure_windows()
    import win32con
    import win32gui
    import win32process

    current_pid = os.getpid()
    snapshots: list[WindowSnapshot] = []

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if not is_window_on_current_desktop(hwnd):
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True

        title = win32gui.GetWindowText(hwnd).strip()
        if not title or title in IGNORED_WINDOW_TITLES:
            return True

        get_window_long = cast(Callable[[int, int], int], win32gui.GetWindowLong)
        ex_style = get_window_long(hwnd, win32con.GWL_EXSTYLE)
        if ex_style & win32con.WS_EX_TOOLWINDOW:
            return True

        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if pid in {0, current_pid}:
            return True

        process_name, exe_path = get_process_details(pid)
        if process_name and process_name.lower() in IGNORED_PROCESS_NAMES:
            return True

        inferred_placement = infer_placement_for_window(hwnd)
        bounds = window_bounds(hwnd)
        snapshots.append(
            WindowSnapshot(
                title=title,
                process_name=process_name,
                exe_path=exe_path,
                class_name=win32gui.GetClassName(hwnd),
                screen_number=inferred_placement.screen
                if inferred_placement is not None
                else screen_number_for_window(hwnd),
                inferred_placement=inferred_placement,
                bounds=bounds,
            )
        )
        return True

    win32gui.EnumWindows(callback, 0)
    snapshots.sort(key=lambda snapshot: (snapshot.process_name or "", snapshot.title.lower()))
    return snapshots


def list_current_desktop_window_handles(*, preserved_hwnds: set[int] | None = None) -> list[int]:
    ensure_windows()
    import win32con
    import win32gui
    import win32process

    current_pid = os.getpid()
    handles: list[int] = []
    preserved = preserved_hwnds or set()

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if hwnd in preserved:
            return True
        if not is_window_on_current_desktop(hwnd):
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True

        title = win32gui.GetWindowText(hwnd).strip()
        if not title or title in IGNORED_WINDOW_TITLES:
            return True

        get_window_long = cast(Callable[[int, int], int], win32gui.GetWindowLong)
        ex_style = get_window_long(hwnd, win32con.GWL_EXSTYLE)
        if ex_style & win32con.WS_EX_TOOLWINDOW:
            return True

        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if pid in {0, current_pid}:
            return True

        process_name, _exe_path = get_process_details(pid)
        if process_name and process_name.lower() in IGNORED_PROCESS_NAMES:
            return True

        handles.append(hwnd)
        return True

    win32gui.EnumWindows(callback, 0)
    return handles


def get_process_details(pid: int) -> tuple[str | None, str | None]:
    ensure_windows()
    import win32api
    import win32con
    import win32process

    access = win32con.PROCESS_QUERY_INFORMATION | win32con.PROCESS_VM_READ
    try:
        handle = win32api.OpenProcess(access, False, pid)
    except Exception:
        try:
            handle = win32api.OpenProcess(win32con.PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
        except Exception:
            return None, None

    try:
        get_module_filename = cast(Callable[[int, int], str], win32process.GetModuleFileNameEx)
        exe_path = get_module_filename(handle, 0)
        process_name = Path(exe_path).name if exe_path else None
        return process_name, exe_path or None
    except Exception:
        return None, None
    finally:
        win32api.CloseHandle(handle)


def is_window_on_current_desktop(hwnd: int) -> bool:
    ensure_windows()
    try:
        import pyvda  # pyright: ignore[reportMissingImports]

        return cast(bool, pyvda.AppView(hwnd=hwnd).is_on_current_desktop())
    except Exception:
        return True


def screen_number_for_window(hwnd: int) -> int | None:
    ensure_windows()
    bounds = window_bounds(hwnd)
    if bounds is None:
        return None

    for screen in monitor_display_areas():
        if (
            screen.bounds.left <= bounds.center_x < screen.bounds.right
            and screen.bounds.top <= bounds.center_y < screen.bounds.bottom
        ):
            return screen.screen_number
    return None


def infer_placement_for_window(hwnd: int) -> PlacementSpec | None:
    rect = window_bounds(hwnd)
    if rect is None:
        return None
    best_match: PlacementSpec | None = None
    best_score = 0.0

    for screen in monitor_display_areas():
        screen_match = _infer_layout_for_rect(rect, screen.bounds)
        if screen_match is None:
            continue
        placement, score = screen_match
        if score > best_score:
            best_score = score
            best_match = PlacementSpec(screen=screen.screen_number, layout=placement)

        for subdivide in _candidate_subdivide_layouts():
            base_rect = _rect_from_layout(screen.bounds, placement)
            inferred_rect = _rect_from_layout(base_rect, subdivide)
            score = _rect_similarity(rect, inferred_rect)
            if score > best_score:
                best_score = score
                best_match = PlacementSpec(screen=screen.screen_number, layout=placement, subdivide=subdivide)

    return best_match if best_score >= 0.82 else None


def _infer_layout_for_rect(rect: Rect, screen_rect: Rect) -> tuple[PlacementLayout, float] | None:
    best_layout: PlacementLayout | None = None
    best_score = 0.0
    for layout in _candidate_layouts():
        candidate_rect = _rect_from_layout(screen_rect, layout)
        score = _rect_similarity(rect, candidate_rect)
        if score > best_score:
            best_score = score
            best_layout = layout
    if best_layout is None:
        return None
    return best_layout, best_score


def _candidate_layouts() -> list[PlacementLayout]:
    layouts = [PlacementLayout(mode="full", slot=1)]
    layouts.extend(PlacementLayout(mode="halves", slot=slot, orientation="vertical") for slot in (1, 2))
    layouts.extend(PlacementLayout(mode="halves", slot=slot, orientation="horizontal") for slot in (1, 2))
    layouts.extend(PlacementLayout(mode="thirds", slot=slot) for slot in (1, 2, 3))
    layouts.extend(PlacementLayout(mode="two-thirds", slot=slot) for slot in (1, 2))
    layouts.extend(PlacementLayout(mode="quarters", slot=slot) for slot in (1, 2, 3, 4))
    return layouts


def _candidate_subdivide_layouts() -> list[PlacementLayout]:
    return [
        PlacementLayout(mode="halves", slot=1, orientation="horizontal"),
        PlacementLayout(mode="halves", slot=2, orientation="horizontal"),
        PlacementLayout(mode="halves", slot=1, orientation="vertical"),
        PlacementLayout(mode="halves", slot=2, orientation="vertical"),
    ]


def _rect_similarity(left: Rect, right: Rect) -> float:
    inter_left = max(left.left, right.left)
    inter_top = max(left.top, right.top)
    inter_right = min(left.right, right.right)
    inter_bottom = min(left.bottom, right.bottom)
    if inter_right <= inter_left or inter_bottom <= inter_top:
        return 0.0
    intersection = (inter_right - inter_left) * (inter_bottom - inter_top)
    union = left.width * left.height + right.width * right.height - intersection
    if union <= 0:
        return 0.0
    return intersection / union


def format_placement(placement: PlacementSpec) -> str:
    text = f"screen {placement.screen}: {placement.layout.mode}#{placement.layout.slot}"
    if placement.layout.orientation:
        text += f"/{placement.layout.orientation}"
    if placement.subdivide is not None:
        text += f" -> {placement.subdivide.mode}#{placement.subdivide.slot}"
        if placement.subdivide.orientation:
            text += f"/{placement.subdivide.orientation}"
    return text


def _optional_int(value: object) -> int | None:
    if value is None:
        return None
    if isinstance(value, bool):
        return int(value)
    if isinstance(value, int):
        return value
    if isinstance(value, str):
        return int(value)
    return None


def _optional_rect(value: object) -> Rect | None:
    if isinstance(value, dict):
        try:
            return Rect.from_dict(cast(dict[str, object], value))
        except Exception:
            return None
    if not isinstance(value, list) or len(value) != 4:
        return None
    converted = [_optional_int(item) for item in value]
    if any(item is None for item in converted):
        return None
    return Rect(
        left=cast(int, converted[0]),
        top=cast(int, converted[1]),
        width=cast(int, converted[2]),
        height=cast(int, converted[3]),
    )


def window_bounds(hwnd: int) -> Rect | None:
    ensure_windows()
    import win32gui

    try:
        raw_rect = cast(tuple[int, int, int, int], win32gui.GetWindowRect(hwnd))
    except Exception:
        return None
    left, top, right, bottom = raw_rect
    return Rect(left=left, top=top, width=right - left, height=bottom - top)


def extended_frame_bounds(hwnd: int) -> Rect | None:
    ensure_windows()
    try:
        import ctypes.wintypes

        dwmwa_extended_frame_bounds = 9
        rect = ctypes.wintypes.RECT()
        result = ctypes.windll.dwmapi.DwmGetWindowAttribute(
            hwnd,
            dwmwa_extended_frame_bounds,
            ctypes.byref(rect),
            ctypes.sizeof(rect),
        )
        if result != 0:
            return None
        return Rect(left=rect.left, top=rect.top, width=rect.right - rect.left, height=rect.bottom - rect.top)
    except Exception:
        return None


def switch_leftmost(steps: int) -> None:
    for _ in range(max(1, steps)):
        send_hotkey("left")
        time.sleep(0.08)


def move_right(steps: int) -> None:
    for _ in range(max(1, steps)):
        send_hotkey("right")
        time.sleep(0.08)


def send_hotkey(direction: str) -> None:
    ensure_windows()
    import win32api
    import win32con

    combos = {
        "left": [win32con.VK_LCONTROL, win32con.VK_LWIN, win32con.VK_LEFT],
        "right": [win32con.VK_LCONTROL, win32con.VK_LWIN, win32con.VK_RIGHT],
        "create": [win32con.VK_LCONTROL, win32con.VK_LWIN, 0x44],
    }
    keys = combos[direction]
    keybd_event = cast(Callable[[int, int, int, int], None], win32api.keybd_event)
    for key in keys:
        keybd_event(cast(int, key), 0, 0, 0)
    for key in reversed(keys):
        keybd_event(cast(int, key), 0, win32con.KEYEVENTF_KEYUP, 0)


def substitute_workspace(value: str | None, workspace: str | None) -> str | None:
    if value is None:
        return None
    if workspace:
        return value.replace("{workspace}", workspace)
    return value


def ensure_windows() -> None:
    if os.name != "nt":
        raise RuntimeError("Windows virtual desktop automation is only available on Windows.")


def _detached_creation_flags() -> int:
    detached = getattr(subprocess, "DETACHED_PROCESS", 0)
    new_group = getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
    return detached | new_group


def _console_creation_flags() -> int:
    new_group = getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
    new_console = getattr(subprocess, "CREATE_NEW_CONSOLE", 0)
    return new_group | new_console
