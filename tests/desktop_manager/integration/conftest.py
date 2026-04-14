"""Shared fixtures for integration tests that exercise desktop-switching orchestration.

Every test in this package needs the win32 desktop navigation layer faked out so
that no real virtual-desktop switches happen.  The ``fake_desktop_navigation``
autouse fixture patches the common set of functions once, and individual tests
can layer on additional patches (e.g. ``inventory_reusable_windows``) as needed.
"""

from __future__ import annotations

from collections.abc import Generator
from typing import Any

import pytest


@pytest.fixture(autouse=True)
def fake_desktop_navigation(monkeypatch: pytest.MonkeyPatch) -> Generator[dict[str, list[Any]]]:
    """Patch all win32 desktop-switching helpers so tests never touch real desktops.

    Yields a *tracking dict* that tests can inspect to verify navigation calls:

    * ``"switch_leftmost"`` – list of step counts passed to ``switch_leftmost``
    * ``"move_right"``      – list of step counts passed to ``move_right``
    * ``"go_to_desktop"``   – list of desktop numbers passed to ``go_to_desktop_number``
    * ``"sleeps"``          – list of sleep durations
    """
    tracker: dict[str, list[Any]] = {
        "switch_leftmost": [],
        "move_right": [],
        "go_to_desktop": [],
        "sleeps": [],
    }

    monkeypatch.setattr("desktop_manager.win32.ensure_windows", lambda: None)
    monkeypatch.setattr("desktop_manager.win32.ensure_desktop_count", lambda _count, _delay: None)
    monkeypatch.setattr("desktop_manager.win32.ensure_current_desktop_number", lambda *_args, **_kwargs: True)
    monkeypatch.setattr("desktop_manager.win32.switch_leftmost", tracker["switch_leftmost"].append)
    monkeypatch.setattr("desktop_manager.win32.move_right", tracker["move_right"].append)
    monkeypatch.setattr("desktop_manager.win32.go_to_desktop_number", tracker["go_to_desktop"].append)
    monkeypatch.setattr("time.sleep", tracker["sleeps"].append)

    yield tracker
