"""How long restore waits for a launched entry's window, and when it polls for readiness."""

from __future__ import annotations

import re
import time
import uuid
from collections.abc import Callable

from desktop_manager.models import (
    LaunchEntry,
    RestoreRunLogger,
)


def logger_callback(logger: RestoreRunLogger | None) -> Callable[[str], None] | None:
    if logger is None:
        return None

    def _callback(message: str) -> None:
        logger.log(message)

    return _callback


def _launch_settle_delay_seconds(entry: LaunchEntry) -> float:
    delay_seconds = max(entry.delay_ms, 0) / 1000
    return delay_seconds


_DEFAULT_WINDOW_WAIT_TIMEOUT_SECONDS = 10.0
_DEFAULT_TITLE_TAKEOVER_TIMEOUT_SECONDS = 15.0
_DEFAULT_WINDOW_WAIT_GRACE_SECONDS = 40.0


def entry_window_wait_timeout_seconds(entry: LaunchEntry) -> float:
    if entry.window_wait_timeout_ms is not None and entry.window_wait_timeout_ms > 0:
        return entry.window_wait_timeout_ms / 1000
    return _DEFAULT_WINDOW_WAIT_TIMEOUT_SECONDS


def entry_window_wait_grace_seconds(entry: LaunchEntry) -> float:
    """Extra window-wait time granted while the entry's process is already running.

    The base timeout is sized for a warm machine. At logon the launched process
    typically exists within a second but can take far longer to paint its first
    window -- Fork took over 20s on 2026-08-05 -- and the process-name poll has no
    way to distinguish "still starting" from "failed to start". Timing out then
    makes the retry pass launch a *second* instance, which is how one Fork entry
    ended up spawning four processes while its planned slot stayed empty.

    Terminals are excluded: they are matched by restore token and title takeover,
    where a missing window means the launch really did fail.
    """
    if entry.type == "terminal":
        return 0.0
    return _DEFAULT_WINDOW_WAIT_GRACE_SECONDS


def entry_title_takeover_timeout_seconds(entry: LaunchEntry) -> float:
    """Ceiling for waiting on a terminal's UI to repaint its window title.

    The wait returns the instant the title changes, so this only bounds the
    case where the takeover never happens. Honors ``window_wait_timeout_ms`` so
    a slow tool (OpenCode's banner can take ~10s) can be given more headroom and
    a fast one can fail sooner, defaulting to the historical 15s.
    """
    if entry.window_wait_timeout_ms is not None and entry.window_wait_timeout_ms > 0:
        return entry.window_wait_timeout_ms / 1000
    return _DEFAULT_TITLE_TAKEOVER_TIMEOUT_SECONDS


def _should_poll_for_launch_readiness(entry: LaunchEntry) -> bool:
    return entry.type == "terminal" and entry.shell == "wt-pwsh"


def should_force_terminal_relaunch(entry: LaunchEntry) -> bool:
    return _should_poll_for_launch_readiness(entry)


def new_terminal_restore_token(entry: LaunchEntry) -> str:
    normalized_name = re.sub(r"[^a-z0-9]+", "-", entry.name.casefold()).strip("-") or "terminal"
    return f"{normalized_name}-{uuid.uuid4().hex[:8]}"


def wait_for_launched_entry_ready(
    entry: LaunchEntry,
    *,
    desktop_index: int,
    logger: RestoreRunLogger | None,
    excluded_hwnds: set[int] | None = None,
) -> int | None:
    from desktop_manager.win32.entry_windows import wait_for_window_for_entry, wait_for_window_title_change

    if _should_poll_for_launch_readiness(entry):
        started_at = time.monotonic()
        if logger is not None:
            logger.log(
                f"Waiting for launch readiness for {entry.name} on desktop {desktop_index} "
                f"excluded_hwnds={sorted(excluded_hwnds or set())}"
            )
        hwnd = wait_for_window_for_entry(
            entry,
            timeout_seconds=10.0,
            current_desktop_only=False,
            target_desktop_number=desktop_index,
            move_to_target_desktop=False,
            excluded_hwnds=excluded_hwnds,
            allow_process_fallback_for_terminals=True,
            diagnostic_callback=logger_callback(logger),
        ).hwnd
        if hwnd is None:
            raise RuntimeError(f"Could not detect launched window for {entry.name}")
        if logger is not None:
            logger.log(f"Detected launched window {hwnd} for {entry.name} after {time.monotonic() - started_at:.2f}s")
        # A bare shell (command deferred at logon) runs nothing that would retitle the window.
        if entry.window_title and entry.command:
            changed_title = wait_for_window_title_change(
                hwnd,
                entry.window_title,
                timeout_seconds=entry_title_takeover_timeout_seconds(entry),
                diagnostic_callback=logger_callback(logger),
            )
            if changed_title is None:
                raise RuntimeError(f"Timed out waiting for UI title takeover for {entry.name}")
            if logger is not None:
                logger.log(f"Confirmed UI title takeover for {entry.name}: {changed_title!r}")
        return hwnd

    delay_seconds = _launch_settle_delay_seconds(entry)
    if delay_seconds > 0:
        time.sleep(delay_seconds)
    return None
