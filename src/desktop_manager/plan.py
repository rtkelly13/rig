# pyright: reportUnknownArgumentType=false, reportUnknownMemberType=false, reportUnknownVariableType=false, reportUnnecessaryCast=false, reportMissingTypeStubs=false, reportMissingImports=false, reportAttributeAccessIssue=false

from __future__ import annotations

import json
import os
from datetime import datetime
from pathlib import Path

from desktop_manager.models import (
    MACHINE_PLAN_TEMPLATE_PATH,
    SAMPLE_PLAN_SCREEN_COUNT,
    SAMPLE_PLAN_TEMPLATE_PATH,
    DesktopPlan,
    LaunchEntry,
    RestoreRunLogger,
    WindowSnapshot,
    WorkspacePlan,
    coerce_dict,
)
from desktop_manager.placement import (
    placement_spec,
    validate_plan,
    validate_plan_structure,
)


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


def load_machine_plan_template(workspace: Path, *, personal_workspace: Path | None = None) -> WorkspacePlan:
    return load_plan_template(MACHINE_PLAN_TEMPLATE_PATH, workspace, personal_workspace=personal_workspace)


def load_sample_plan_template(workspace: Path) -> WorkspacePlan:
    return load_plan_template(SAMPLE_PLAN_TEMPLATE_PATH, workspace, expected_screen_count=SAMPLE_PLAN_SCREEN_COUNT)


def load_plan_template(
    template_path: Path,
    workspace: Path,
    *,
    personal_workspace: Path | None = None,
    expected_screen_count: int | None = None,
) -> WorkspacePlan:
    plan = parse_plan_json(template_path.read_text(encoding="utf-8"), source=str(template_path))
    plan.workspace = str(workspace)
    if personal_workspace is not None:
        plan.personal_workspace = str(personal_workspace)
    verify_plan(plan, source=str(template_path), expected_screen_count=expected_screen_count)
    return plan


def parse_plan_json(raw_text: str, *, source: str = "<memory>") -> WorkspacePlan:
    raw_data: object = json.loads(raw_text)
    del source
    return WorkspacePlan.from_dict(coerce_dict(raw_data))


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
            "Run `uv run desktop-manager workspace install-startup` after you are happy with the plan.",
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


def build_bespoke_machine_plan(workspace: Path, *, personal_workspace: Path | None = None) -> WorkspacePlan:
    return load_machine_plan_template(workspace, personal_workspace=personal_workspace)


def build_launch_entries_for_desktop(
    windows: list[WindowSnapshot], desktop_number: int, workspace: Path | None
) -> list[LaunchEntry]:
    from desktop_manager.models import WINDOWS_TERMINAL_PROCESSES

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


def substitute_workspace(value: str | None, workspace: str | None) -> str | None:
    if value is None:
        return None
    if workspace:
        value = value.replace("{workspace}", workspace)
    return value


def substitute_placeholders(value: str | None, substitutions: dict[str, str]) -> str | None:
    """Replace all ``{name}`` placeholders using the provided mapping."""
    if value is None:
        return None
    for name, replacement in substitutions.items():
        value = value.replace(f"{{{name}}}", replacement)
    return value
