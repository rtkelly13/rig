"""Decide which terminal tab each recovered session goes into. Pure: no UIA, no processes.

Order of preference, so recovered work lands where the user already has terminals:

1. **Idle shell tabs** in existing windows: a tab whose title is a bare shell's,
   i.e. nothing is running in it. Claude sets the tab title to a status glyph plus the
   session title (`✳ Fix the build`), so a Claude tab never matches.
2. **New tabs in existing windows**, each going to the window with the fewest tabs,
   so they spread out rather than piling into one window, up to `max_tabs_per_window`.
3. **New windows**, only once every existing window is full.
"""

from __future__ import annotations

import re
import shlex
from collections.abc import Sequence
from dataclasses import dataclass, field
from typing import Literal

from desktop_manager.claude_sessions.discovery import SessionRecord
from desktop_manager.claude_sessions.terminal import TerminalWindow

ShellKind = Literal["powershell", "cmd", "posix"]

_IDLE_SHELL_TITLE = re.compile(
    r"""^(?:Administrator:\s*)?(?:
        Windows\ PowerShell | PowerShell(?:\ \d[\d.]*)? | pwsh(?:\ in\ .+)? | Command\ Prompt
        | .*\\(?:powershell|pwsh|cmd)\.exe
    )$""",
    re.IGNORECASE | re.VERBOSE,
)


def is_idle_shell_title(title: str) -> bool:
    """True for titles a shell shows while nothing runs in it."""
    return bool(_IDLE_SHELL_TITLE.match(title.strip()))


def shell_kind_for_title(title: str) -> ShellKind:
    lowered = title.casefold()
    return "cmd" if "command prompt" in lowered or lowered.endswith("cmd.exe") else "powershell"


def resume_command(session: SessionRecord, *, shell: ShellKind, claude_args: Sequence[str] = ()) -> str:
    """One line that changes to the directory the session started in and resumes it there."""
    if session.start_cwd is None:
        raise ValueError(f"session {session.session_id} has no recorded directory")
    if shell == "posix":
        extra = "".join(f" {shlex.quote(arg)}" for arg in claude_args)
        return f"cd {shlex.quote(session.start_cwd)} && claude --resume {session.session_id}{extra}"
    extra = "".join(f" {arg}" for arg in claude_args)
    if shell == "cmd":
        return f'cd /d "{session.start_cwd}" && claude --resume {session.session_id}{extra}'
    quoted = session.start_cwd.replace("'", "''")
    return f"Set-Location -LiteralPath '{quoted}'; claude --resume {session.session_id}{extra}"


@dataclass(frozen=True)
class Slot:
    """Where one session goes. `window` None means a new window; `tab` None means a new tab."""

    session: SessionRecord
    window: int | None
    tab: tuple[int, ...] | None
    tab_title: str | None = None

    @property
    def describe(self) -> str:
        if self.window is None:
            return "new window"
        if self.tab is None:
            return f"new tab in window {self.window}"
        return f"idle tab '{self.tab_title}' in window {self.window}"


@dataclass
class _WindowLoad:
    hwnd: int
    tab_count: int
    idle: list[tuple[tuple[int, ...], str]] = field(default_factory=list[tuple[tuple[int, ...], str]])


def assign_slots(
    sessions: Sequence[SessionRecord],
    windows: Sequence[TerminalWindow],
    *,
    reuse_idle: bool = True,
    max_tabs_per_window: int = 8,
    only_window: int | None = None,
) -> list[Slot]:
    loads = [
        _WindowLoad(
            hwnd=window.hwnd,
            tab_count=len(window.tabs),
            idle=[(tab.runtime_id, tab.title) for tab in window.tabs if reuse_idle and is_idle_shell_title(tab.title)],
        )
        for window in windows
        if only_window is None or window.hwnd == only_window
    ]
    slots: list[Slot] = []
    pending = list(sessions)

    for load in loads:
        while pending and load.idle:
            runtime_id, title = load.idle.pop(0)
            slots.append(Slot(pending.pop(0), load.hwnd, runtime_id, title))

    while pending:
        open_windows = [load for load in loads if load.tab_count < max_tabs_per_window]
        if not open_windows:
            break
        target = min(open_windows, key=lambda load: load.tab_count)
        target.tab_count += 1
        slots.append(Slot(pending.pop(0), target.hwnd, None))

    slots.extend(Slot(session, None, None) for session in pending)
    return slots
