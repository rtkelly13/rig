# pyright: reportUnknownArgumentType=false, reportUnknownMemberType=false, reportUnknownVariableType=false, reportUnnecessaryCast=false, reportMissingTypeStubs=false, reportMissingImports=false, reportAttributeAccessIssue=false

from __future__ import annotations

import re
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path
from typing import Any, cast

WINDOW_MARKER_BLOCKS = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "A", "B", "C"]
PLACEHOLDER_PATTERN = re.compile(r"\{([^{}]+)\}")

PLAN_VERSION = 1
MACHINE_PLAN_TEMPLATE_PATH = Path(__file__).resolve().parents[2] / "desktop-manager" / "workspace-plan.bundle.json"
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


def _optional_str(value: object) -> str | None:
    if value is None:
        return None
    return str(value)


def coerce_dict(value: object) -> dict[str, Any]:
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


def _empty_string_map() -> dict[str, str]:
    return {}


def _empty_feature_map() -> dict[str, bool]:
    return {}


def _coerce_feature_map(value: object) -> dict[str, bool]:
    """Coerce the plan-level ``features`` block into name -> default-enabled.

    JSON booleans are the intended form; strings are accepted so a hand-edited
    plan saying ``"off"`` does not silently read as enabled (every non-empty
    string is truthy in Python).
    """
    if not isinstance(value, dict):
        return {}
    result: dict[str, bool] = {}
    for key, item in cast(dict[object, object], value).items():
        if isinstance(item, str):
            result[str(key)] = item.strip().casefold() in {"1", "on", "true", "yes"}
        else:
            result[str(key)] = bool(item)
    return result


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


def _coerce_string_map(value: object) -> dict[str, str]:
    if not isinstance(value, dict):
        return {}
    return {str(key): str(item) for key, item in cast(dict[object, object], value).items()}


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
    pid: int | None = None
    process_name: str | None = None
    exe_path: str | None = None
    class_name: str | None = None
    screen_number: int | None = None
    inferred_placement: PlacementSpec | None = None
    bounds: Rect | None = None

    def to_dict(self) -> dict[str, Any]:
        data: dict[str, Any] = {"title": self.title}
        if self.pid is not None:
            data["pid"] = self.pid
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
            pid=_optional_int(data.get("pid")),
            process_name=_optional_str(data.get("process_name")),
            exe_path=_optional_str(data.get("exe_path")),
            class_name=_optional_str(data.get("class_name")),
            screen_number=_optional_int(data.get("screen_number")),
            inferred_placement=(
                PlacementSpec.from_dict(coerce_dict(raw_inferred_placement))
                if isinstance(raw_inferred_placement, dict)
                else None
            ),
            bounds=_optional_rect(raw_bounds),
        )


@dataclass(slots=True)
class LiveWindow:
    hwnd: int
    title: str
    pid: int | None = None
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
            layout=PlacementLayout.from_dict(coerce_dict(data["layout"])),
            subdivide=PlacementLayout.from_dict(coerce_dict(subdivide)) if isinstance(subdivide, dict) else None,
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
    window_wait_timeout_ms: int | None = None
    single_instance: bool = False
    summary: str | None = None
    notes: str | None = None
    disabled: bool = False
    feature: str | None = None

    def to_dict(self) -> dict[str, Any]:
        data: dict[str, Any] = {
            "name": self.name,
            "type": self.type,
            "delay_ms": self.delay_ms,
        }
        if self.disabled:
            data["disabled"] = True
        if self.feature:
            data["feature"] = self.feature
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
        if self.window_wait_timeout_ms is not None:
            data["window_wait_timeout_ms"] = self.window_wait_timeout_ms
        if self.single_instance:
            data["single_instance"] = True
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
            placement=PlacementSpec.from_dict(coerce_dict(raw_placement)) if isinstance(raw_placement, dict) else None,
            window_title=_optional_str(data.get("window_title")),
            window_process_name=_optional_str(data.get("window_process_name")),
            window_wait_timeout_ms=(
                int(data["window_wait_timeout_ms"]) if data.get("window_wait_timeout_ms") is not None else None
            ),
            single_instance=bool(data.get("single_instance", False)),
            summary=_optional_str(data.get("summary")),
            notes=_optional_str(data.get("notes")),
            disabled=bool(data.get("disabled", False)),
            feature=_optional_str(data.get("feature")),
        )


@dataclass(slots=True)
class DesktopPlan:
    name: str
    launch: list[LaunchEntry] = field(default_factory=_empty_launch_entry_list)
    captured_windows: list[WindowSnapshot] = field(default_factory=_empty_window_snapshot_list)
    disabled: bool = False
    feature: str | None = None

    def to_dict(self) -> dict[str, Any]:
        data: dict[str, Any] = {
            "name": self.name,
            "launch": [entry.to_dict() for entry in self.launch],
        }
        if self.disabled:
            data["disabled"] = True
        if self.feature:
            data["feature"] = self.feature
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
            launch = [LaunchEntry.from_dict(coerce_dict(item)) for item in cast(list[object], raw_launch)]
        if isinstance(raw_windows, list):
            captured_windows = [WindowSnapshot.from_dict(coerce_dict(item)) for item in cast(list[object], raw_windows)]
        return cls(
            name=str(data["name"]),
            launch=launch,
            captured_windows=captured_windows,
            disabled=bool(data.get("disabled", False)),
            feature=_optional_str(data.get("feature")),
        )


@dataclass(slots=True)
class WorkspacePlan:
    version: int = PLAN_VERSION
    workspace: str | None = None
    personal_workspace: str | None = None
    switch_delay_ms: int = 650
    desktops: list[DesktopPlan] = field(default_factory=_empty_desktop_plan_list)
    notes: list[str] = field(default_factory=_empty_string_list)
    aliases: dict[str, str] = field(default_factory=_empty_string_map)
    features: dict[str, bool] = field(default_factory=_empty_feature_map)
    # Names of desktops a switched-off feature dropped from ``desktops`` this run.
    # Runtime-only (never serialized): restore uses it to remove a leftover virtual
    # desktop of that name, so switching a desktop's feature off retires it.
    retired_desktop_names: list[str] = field(default_factory=_empty_string_list)

    def to_dict(self) -> dict[str, Any]:
        data: dict[str, Any] = {
            "version": self.version,
            "switch_delay_ms": self.switch_delay_ms,
            "desktops": [desktop.to_dict() for desktop in self.desktops],
        }
        if self.features:
            data["features"] = dict(self.features)
        if self.workspace:
            data["workspace"] = self.workspace
        if self.personal_workspace:
            data["personal-workspace"] = self.personal_workspace
        if self.notes:
            data["notes"] = self.notes
        if self.aliases:
            data["aliases"] = self.aliases
        return data

    def substitutions(self) -> dict[str, str]:
        """Return a mapping of placeholder names to their resolved values."""
        result = dict(self.aliases)
        if self.workspace:
            result["workspace"] = self.workspace
        if self.personal_workspace:
            result["personal-workspace"] = self.personal_workspace
        return _resolve_placeholder_map(result)

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> WorkspacePlan:
        raw_desktops: object = data.get("desktops", [])
        desktops = _coerce_desktop_plan_list(raw_desktops)
        notes = _coerce_string_list(data.get("notes", []))
        return cls(
            version=int(data.get("version", PLAN_VERSION)),
            workspace=_optional_str(data.get("workspace")),
            personal_workspace=_optional_str(data.get("personal-workspace")),
            switch_delay_ms=int(data.get("switch_delay_ms", 650)),
            desktops=desktops,
            notes=notes,
            aliases=_coerce_string_map(data.get("aliases", {})),
            features=_coerce_feature_map(data.get("features", {})),
        )


@dataclass(slots=True)
class RestoreRunLogger:
    run_log_path: Path
    latest_log_path: Path
    lines: list[str] = field(default_factory=_empty_string_list)

    def log(self, message: str) -> str:
        line = f"[{datetime.now().astimezone().isoformat(timespec='seconds')}] {message}"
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
    return [DesktopPlan.from_dict(coerce_dict(item)) for item in value]


def _resolve_placeholder_map(values: dict[str, str]) -> dict[str, str]:
    resolved: dict[str, str] = {}

    def resolve_key(key: str, stack: tuple[str, ...] = ()) -> str:
        if key in resolved:
            return resolved[key]
        raw_value = values.get(key, "")
        if key in stack:
            return raw_value

        def replace(match: re.Match[str]) -> str:
            placeholder = match.group(1)
            if placeholder == key:
                return match.group(0)
            if placeholder not in values:
                return match.group(0)
            return resolve_key(placeholder, (*stack, key))

        value = PLACEHOLDER_PATTERN.sub(replace, raw_value)
        resolved[key] = value
        return value

    for item in values:
        resolve_key(item)
    return resolved
