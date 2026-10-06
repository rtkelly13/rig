"""The chrome-tabs installer's rendered artefacts: task XML, command shim, checkout discovery."""

from __future__ import annotations

import xml.etree.ElementTree as ET
from datetime import datetime
from pathlib import Path

import pytest

from desktop_manager.chrome.install import TASK_NAME, find_checkout, first_run_at, render_shim, render_task_xml

pytestmark = pytest.mark.ci

_NS = {"t": "http://schemas.microsoft.com/windows/2004/02/mit/task"}


def test_task_repeats_forever_as_the_interactive_user_without_overlapping():
    xml = render_task_xml(
        Path(r"C:\Users\me\AppData\Local\shared-utilities\chrome-tabs\venv\Scripts\pythonw.exe"),
        user_id=r"CORP\me & you",
        every_minutes=60,
        start=datetime(2026, 9, 30, 14, 5, 59),
    )
    root = ET.fromstring(xml.split("\n", 1)[1])

    def text(path: str) -> str | None:
        return root.findtext(path, namespaces=_NS)

    assert {
        "uri": text("t:RegistrationInfo/t:URI"),
        "start": text("t:Triggers/t:TimeTrigger/t:StartBoundary"),
        "interval": text("t:Triggers/t:TimeTrigger/t:Repetition/t:Interval"),
        "duration": text("t:Triggers/t:TimeTrigger/t:Repetition/t:Duration"),
        "user": text("t:Principals/t:Principal/t:UserId"),
        "logon": text("t:Principals/t:Principal/t:LogonType"),
        "instances": text("t:Settings/t:MultipleInstancesPolicy"),
        "limit": text("t:Settings/t:ExecutionTimeLimit"),
        "hidden": text("t:Settings/t:Hidden"),
        "command": text("t:Actions/t:Exec/t:Command"),
        "arguments": text("t:Actions/t:Exec/t:Arguments"),
    } == {
        "uri": f"\\{TASK_NAME}",
        "start": "2026-09-30T14:05:59",
        "interval": "PT60M",
        "duration": None,
        "user": r"CORP\me & you",
        "logon": "InteractiveToken",
        "instances": "IgnoreNew",
        "limit": "PT55M",
        "hidden": "true",
        "command": r"C:\Users\me\AppData\Local\shared-utilities\chrome-tabs\venv\Scripts\pythonw.exe",
        "arguments": "-m desktop_manager.chrome.scheduled",
    }


def test_shim_forwards_every_argument_to_the_snapshot():
    shim = render_shim(Path(r"C:\x y\Scripts\desktop-manager.exe"))
    assert shim == '@echo off\r\n"C:\\x y\\Scripts\\desktop-manager.exe" chrome-tabs %*\r\n'


def test_checkout_is_the_nearest_shared_utilities_project(tmp_path: Path):
    (tmp_path / "pyproject.toml").write_text('[project]\nname = "shared-utilities"\n', encoding="utf-8")
    nested = tmp_path / "src" / "desktop_manager" / "chrome"
    nested.mkdir(parents=True)
    (tmp_path / "src" / "pyproject.toml").write_text('[project]\nname = "other"\n', encoding="utf-8")
    assert find_checkout(nested) == tmp_path


def test_no_checkout_when_installed(tmp_path: Path):
    assert find_checkout(tmp_path) is None


@pytest.mark.parametrize(
    ("now", "every", "expected"),
    [
        (datetime(2026, 10, 6, 15, 7, 42), 60, datetime(2026, 10, 6, 16, 0)),
        (datetime(2026, 10, 6, 15, 0, 0), 60, datetime(2026, 10, 6, 16, 0)),
        (datetime(2026, 10, 6, 15, 7, 42), 15, datetime(2026, 10, 6, 15, 15)),
        (datetime(2026, 10, 6, 23, 30, 0), 60, datetime(2026, 10, 7, 0, 0)),
    ],
)
def test_first_run_lands_on_the_next_clock_boundary(now: datetime, every: int, expected: datetime):
    assert first_run_at(now, every) == expected
