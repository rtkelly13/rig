"""Carry out a slot plan against the live terminal, one session at a time, verifying each."""

from __future__ import annotations

import time
from collections.abc import Callable, Sequence
from dataclasses import dataclass
from pathlib import Path

from desktop_manager.claude_sessions.discovery import LivenessCheck, read_live_sessions
from desktop_manager.claude_sessions.plan import Slot, resume_command, shell_kind_for_title
from desktop_manager.claude_sessions.wt_uia import (
    TerminalAutomationError,
    WindowsTerminalUia,
    foreground_window,
    restore_foreground,
)


@dataclass(frozen=True)
class Outcome:
    slot: Slot
    ok: bool
    detail: str
    pid: int | None = None


def wait_until_live(
    session_id: str, *, sessions_dir: Path, is_alive: LivenessCheck, timeout: float, poll: float = 1.0
) -> int | None:
    """The pid once the session re-registers as running, or None on timeout."""
    deadline = time.monotonic() + timeout
    while True:
        live = read_live_sessions(sessions_dir, is_alive).get(session_id)
        if live is not None:
            return live.pid
        if time.monotonic() >= deadline:
            return None
        time.sleep(poll)


#: Claude asks before it runs in a directory nobody has trusted yet (a fresh worktree,
#: say), and registers the session only after the answer. The answer is the user's.
_TRUST_PROMPT = "trust this folder"


def _why_not_running(uia: WindowsTerminalUia, hwnd: int, waited: float) -> str:
    try:
        screen = uia.selected_text(hwnd)
    except Exception:  # noqa: BLE001 - a diagnosis only; COM errors must not mask the outcome
        screen = ""
    if _TRUST_PROMPT in screen.lower():
        return f"waiting at Claude's folder-trust prompt in window {hwnd}; answer it there"
    return f"typed, but not running after {waited:.0f}s"


def execute(
    slots: Sequence[Slot],
    *,
    uia: WindowsTerminalUia,
    sessions_dir: Path,
    is_alive: LivenessCheck,
    claude_args: Sequence[str] = (),
    stagger_seconds: float = 5.0,
    verify_timeout: float = 60.0,
    max_tabs_per_window: int = 8,
    on_event: Callable[[str], None] = lambda _: None,
) -> list[Outcome]:
    """Resume each slot's session in turn, then give focus back to whatever had it.

    Stops at the first automation failure: the terminal is in a state the plan did not
    expect, and typing on regardless is how commands land in the wrong prompt.
    """
    original_foreground = foreground_window()
    outcomes: list[Outcome] = []
    overflow: tuple[int, int] | None = None  # (hwnd, tabs used) of the window opened for spill-over
    try:
        for position, slot in enumerate(slots):
            if position and stagger_seconds > 0:
                time.sleep(stagger_seconds)
            label = f"{slot.session.session_id[:8]} {slot.session.label[:50]}"
            try:
                if slot.window is not None:
                    hwnd = slot.window
                    tab = uia.select_tab(hwnd, slot.tab) if slot.tab is not None else uia.new_tab(hwnd)
                elif overflow is not None and overflow[1] < max_tabs_per_window:
                    hwnd = overflow[0]
                    overflow = (hwnd, overflow[1] + 1)
                    tab = uia.new_tab(hwnd)
                else:
                    hwnd = uia.open_window()
                    overflow = (hwnd, 1)
                    uia.wait_for_prompt(hwnd)
                    tab = uia.selected_tab(hwnd)
                    if tab is None:
                        raise TerminalAutomationError("the new window has no selected tab")
                uia.wait_for_prompt(hwnd)
                title = next((t.title for t in uia.tabs(hwnd) if t.runtime_id == tab.runtime_id), tab.title)
                command = resume_command(
                    slot.session,
                    shell=shell_kind_for_title(title),  # nosec B604 - a terminal shell kind, not subprocess
                    claude_args=claude_args,
                )
                on_event(f"{label}: typing into '{title}' (window {hwnd})")
                uia.type_line(hwnd, tab.runtime_id, command)
            except TerminalAutomationError as error:
                outcomes.append(Outcome(slot, ok=False, detail=str(error)))
                on_event(f"{label}: stopped, {error}")
                break
            pid = wait_until_live(
                slot.session.session_id, sessions_dir=sessions_dir, is_alive=is_alive, timeout=verify_timeout
            )
            if pid is None:
                detail = _why_not_running(uia, hwnd, verify_timeout)
                outcomes.append(Outcome(slot, ok=False, detail=detail))
                on_event(f"{label}: {detail}")
            else:
                outcomes.append(Outcome(slot, ok=True, detail="running", pid=pid))
                on_event(f"{label}: running (pid {pid})")
    finally:
        restore_foreground(original_foreground)
    return outcomes
