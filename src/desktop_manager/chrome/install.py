"""Install `chrome-tabs` as a command and an hourly unattended organise.

The install is a snapshot: a private virtual environment under
`%LOCALAPPDATA%\\shared-utilities\\chrome-tabs\\venv` with the package installed
non-editably from a checkout, so switching branches or deleting a worktree never
breaks the command or the schedule. Re-run the install to pick up new code.

Run from a copy that `desktop-manager runtime install` built, the install builds
nothing: the shim and task point at the runtime's `current` copy, so later runtime
installs and rollbacks move them with it.

Two things point at it:

- a `chrome-tabs.cmd` shim in `~/.local/bin`, instead of `uv tool install`,
  because the package's other entry points (`help`, `workspace`, ...) would
  collide with tools already there;
- a Task Scheduler task that runs `scheduled.py` under `pythonw.exe` every
  `every_minutes`, as the logged-on user only (it needs their desktop).
"""

from __future__ import annotations

import subprocess
import tempfile
from dataclasses import dataclass
from datetime import datetime, timedelta
from pathlib import Path

from desktop_manager.chrome.install_location import TIME_LIMIT_MINUTES, install_root

TASK_NAME = "Chrome Tabs Organise"
#: Earlier names of the task, removed by install and uninstall.
RETIRED_TASK_NAMES = ("Chrome Tabs Prune",)
SHIM_NAME = "chrome-tabs.cmd"
PYTHON_VERSION = "3.13"


@dataclass(frozen=True, slots=True)
class InstallPaths:
    root: Path
    venv: Path
    shim: Path

    @property
    def pythonw(self) -> Path:
        return self.venv / "Scripts" / "pythonw.exe"

    @property
    def python(self) -> Path:
        return self.venv / "Scripts" / "python.exe"

    @property
    def desktop_manager(self) -> Path:
        return self.venv / "Scripts" / "desktop-manager.exe"


def default_paths() -> InstallPaths:
    root = install_root()
    return InstallPaths(root=root, venv=root / "venv", shim=Path.home() / ".local" / "bin" / SHIM_NAME)


def runtime_paths() -> InstallPaths:
    """Paths that follow `desktop-manager runtime`'s `current` copy instead of a private snapshot."""
    from desktop_manager import runtime

    paths = default_paths()
    return InstallPaths(root=paths.root, venv=runtime.current_link() / ".venv", shim=paths.shim)


def find_checkout(start: Path) -> Path | None:
    """The shared-utilities checkout containing `start`, or None when running from an installed copy."""
    for directory in (start, *start.parents):
        pyproject = directory / "pyproject.toml"
        if pyproject.is_file():
            text = pyproject.read_text(encoding="utf-8")
            if 'name = "rig"' in text or 'name = "shared-utilities"' in text:
                return directory
    return None


def render_shim(desktop_manager: Path) -> str:
    return f'@echo off\r\n"{desktop_manager}" chrome-tabs %*\r\n'


def _xml_escape(value: str) -> str:
    return value.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace('"', "&quot;")


def first_run_at(now: datetime, every_minutes: int) -> datetime:
    """The next clock boundary of `every_minutes` past the hour, so an hourly run lands on the hour."""
    midnight = now.replace(hour=0, minute=0, second=0, microsecond=0)
    elapsed = int((now - midnight).total_seconds() // 60)
    return midnight + timedelta(minutes=(elapsed // every_minutes + 1) * every_minutes)


def render_task_xml(pythonw: Path, *, user_id: str, every_minutes: int, start: datetime) -> str:
    """Task Scheduler XML: every `every_minutes` from `start`, forever, while the user is logged on.

    InteractiveToken because UI Automation needs the user's desktop; IgnoreNew so a
    slow run never overlaps the next; a cap just under the hour (the run may wait
    most of it for an idle machine) so a wedged run cannot hold the schedule.
    """
    user = _xml_escape(user_id)
    return (
        '<?xml version="1.0" encoding="UTF-16"?>\n'
        '<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">\n'
        "  <RegistrationInfo>\n"
        "    <Description>Close merged, duplicate and superseded Chrome tabs, and group the rest "
        "while the machine is idle (desktop-manager chrome-tabs organise --unattended).</Description>\n"
        f"    <URI>\\{TASK_NAME}</URI>\n"
        "  </RegistrationInfo>\n"
        "  <Triggers>\n"
        "    <TimeTrigger>\n"
        f"      <StartBoundary>{start.strftime('%Y-%m-%dT%H:%M:%S')}</StartBoundary>\n"
        "      <Enabled>true</Enabled>\n"
        "      <Repetition>\n"
        f"        <Interval>PT{every_minutes}M</Interval>\n"
        "        <StopAtDurationEnd>false</StopAtDurationEnd>\n"
        "      </Repetition>\n"
        "    </TimeTrigger>\n"
        "  </Triggers>\n"
        "  <Principals>\n"
        '    <Principal id="Author">\n'
        f"      <UserId>{user}</UserId>\n"
        "      <LogonType>InteractiveToken</LogonType>\n"
        "      <RunLevel>LeastPrivilege</RunLevel>\n"
        "    </Principal>\n"
        "  </Principals>\n"
        "  <Settings>\n"
        "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\n"
        "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\n"
        "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\n"
        "    <AllowHardTerminate>true</AllowHardTerminate>\n"
        "    <StartWhenAvailable>false</StartWhenAvailable>\n"
        "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\n"
        "    <AllowStartOnDemand>true</AllowStartOnDemand>\n"
        "    <Enabled>true</Enabled>\n"
        "    <Hidden>true</Hidden>\n"
        "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\n"
        "    <WakeToRun>false</WakeToRun>\n"
        f"    <ExecutionTimeLimit>PT{TIME_LIMIT_MINUTES}M</ExecutionTimeLimit>\n"
        "    <Priority>7</Priority>\n"
        "  </Settings>\n"
        '  <Actions Context="Author">\n'
        "    <Exec>\n"
        f"      <Command>{_xml_escape(str(pythonw))}</Command>\n"
        "      <Arguments>-m desktop_manager.chrome.scheduled</Arguments>\n"
        "    </Exec>\n"
        "  </Actions>\n"
        "</Task>\n"
    )


def build_environment(source: Path, paths: InstallPaths) -> None:
    """(Re)create the snapshot environment and install `source` into it, non-editably.

    Dependencies come from the checkout's `uv.lock`, not a fresh resolve, so the
    snapshot runs the versions the tests ran against."""
    paths.root.mkdir(parents=True, exist_ok=True)
    _run(["uv", "venv", "--python", PYTHON_VERSION, "--clear", str(paths.venv)])
    requirements = paths.root / "requirements.txt"
    _run(
        [
            "uv",
            "export",
            "--project",
            str(source),
            "--frozen",
            "--no-dev",
            "--no-emit-project",
            "--no-hashes",
            "--output-file",
            str(requirements),
        ]
    )
    _run(["uv", "pip", "install", "--python", str(paths.python), "-r", str(requirements)])
    _run(["uv", "pip", "install", "--python", str(paths.python), "--no-deps", str(source)])


def write_shim(paths: InstallPaths) -> None:
    paths.shim.parent.mkdir(parents=True, exist_ok=True)
    paths.shim.write_text(render_shim(paths.desktop_manager), encoding="utf-8", newline="")


def register_task(xml: str) -> None:
    with tempfile.TemporaryDirectory() as scratch:
        xml_path = Path(scratch) / "task.xml"
        xml_path.write_text(xml, encoding="utf-16")
        _run(["schtasks", "/Create", "/TN", TASK_NAME, "/XML", str(xml_path), "/F"])
    for retired in RETIRED_TASK_NAMES:
        _delete_task(retired)


def unregister_task() -> bool:
    removed = _delete_task(TASK_NAME)
    for retired in RETIRED_TASK_NAMES:
        removed = _delete_task(retired) or removed
    return removed


def _delete_task(name: str) -> bool:
    result = subprocess.run(["schtasks", "/Delete", "/TN", name, "/F"], capture_output=True, text=True, check=False)
    return result.returncode == 0


def _run(command: list[str]) -> None:
    result = subprocess.run(command, capture_output=True, text=True, check=False)
    if result.returncode != 0:
        raise RuntimeError(
            f"{' '.join(command)} failed ({result.returncode}): {(result.stderr or result.stdout).strip()}"
        )
