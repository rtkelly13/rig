"""Unattended runs: leave Chrome alone during calls, and wait for an idle machine before grouping."""

from __future__ import annotations

from collections.abc import Callable, Sequence
from contextlib import suppress
from dataclasses import dataclass
from typing import TYPE_CHECKING

from rich.markup import escape

from desktop_manager.chrome.presence import Block
from desktop_manager.chrome.tabs import ChromeWindow
from shared_utilities import tracing
from shared_utilities.tracing import AttributeValue

if TYPE_CHECKING:
    pass

from desktop_manager.chrome.cli_common import (
    console,
    short,
    trace_span,
)


@dataclass(frozen=True)
class GroupingWait:
    """How the wait for an idle, unlocked machine went."""

    deferred: str | None  # why grouping gave up; None when it may go ahead
    outcome: str  # clear_at_once | clear | gave_up | no_wait
    waited_seconds: float = 0.0
    checks: int = 1
    last_block: str | None = None

    def attributes(self) -> dict[str, AttributeValue]:
        return {
            "wait.outcome": self.outcome,
            "wait.seconds": round(self.waited_seconds, 1),
            "wait.checks": self.checks,
            **({"wait.last_block": self.last_block} if self.last_block else {}),
        }


def await_unattended_grouping(
    read_windows: Callable[[], Sequence[ChromeWindow]], idle_minutes: float, wait_minutes: float
) -> GroupingWait:
    """Wait until an unattended run may take the mouse; `deferred` says why it gave up, if it did.

    One span for the whole wait, with a `check` event for every look."""
    import sys

    from desktop_manager.chrome.presence import wait_until_clear

    attrs = {"wait.budget_s": wait_minutes * 60, "wait.idle_minutes": idle_minutes}
    with trace_span("wait_for_idle", **attrs) as span:

        def blocked() -> Block | None:
            block = unattended_group_block(read_windows, idle_minutes)
            span.event("check", **_check_attributes(block))
            return block

        first = blocked()
        if first is None:
            result = GroupingWait(None, "clear_at_once")
        elif wait_minutes <= 0:
            result = GroupingWait(first.reason, "no_wait", last_block=first.reason)
        else:
            console.print(f"Waiting up to {wait_minutes:g} min to group: {escape(first.reason)}")
            sys.stdout.flush()
            tracing.flush()  # a long wait follows: put what has finished so far on disk
            outcome = wait_until_clear(blocked, budget_seconds=wait_minutes * 60)
            checks = outcome.checks + 1
            if outcome.ready:
                console.print(f"Clear to group after {outcome.waited_seconds:.0f}s ({outcome.checks} checks)")
                last = outcome.last_block or first.reason
                result = GroupingWait(None, "clear", outcome.waited_seconds, checks, last)
            else:
                reason = f"still not clear after {wait_minutes:g} min ({outcome.checks} checks): {outcome.last_block}"
                result = GroupingWait(reason, "gave_up", outcome.waited_seconds, checks, outcome.last_block)
        span.set(**result.attributes())
        return result


def _check_attributes(block: Block | None) -> dict[str, AttributeValue]:
    if block is None:
        return {"blocked": False}
    hint = block.clears_in
    return {"blocked": True, "reason": block.reason, **({"hint_s": round(hint, 1)} if hint is not None else {})}


def unattended_group_block(read_windows: Callable[[], Sequence[ChromeWindow]], idle_minutes: float) -> Block | None:
    """Why an unattended run must not take the mouse now, and when it might; None when it may."""
    from desktop_manager.chrome.presence import idle_seconds, session_locked

    if session_locked():
        return Block("the session is locked")
    idle, needed = idle_seconds(), idle_minutes * 60
    if idle < needed:
        return Block(f"the machine was used {idle:.0f}s ago (waits for {idle_minutes:g} min idle)", needed - idle)
    live = live_call(read_windows())
    if live is not None:
        return Block(live)
    return None


def live_call(windows: Sequence[ChromeWindow]) -> str | None:
    """Why the user looks to be on a call or sharing their screen; None when they do not.

    A tab recording or sharing, or an audible call site, gives it away; failing that,
    Chrome holding the microphone or camera does (a muted call, a Meet app window)."""
    from desktop_manager.chrome.presence import devices_in_use
    from desktop_manager.chrome.site_rules import is_call
    from desktop_manager.chrome.tabs import LIVE_ALERTS

    for tab in (tab for window in windows for tab in window.tabs):
        alert = next((alert for alert in tab.alerts if alert in LIVE_ALERTS), None)
        if alert is not None:
            return f"a call is live: {alert.lower()} ({short(tab.title)})"
        if tab.audible and is_call(tab.title):
            return f"a call is live ({short(tab.title)})"
    with suppress(Exception):
        devices = devices_in_use()
        if devices:
            return f"a call is live: Chrome is using the {' and '.join(devices)}"
    return None


def skip_if_live(windows: Sequence[ChromeWindow], run: tracing.Span | None = None) -> bool:
    """For unattended runs: True, having said why, when a call is live and the run must leave Chrome alone."""
    live = live_call(windows)
    if live is None:
        return False
    console.print(f"[yellow]Skipped[/yellow]: {escape(live)}; left everything for the next run")
    if run is not None:
        run.set(**{"run.outcome": "skipped_live", "run.skipped": live})
    return True


def stop_on_input() -> Callable[[], str | None]:
    """An `interrupted` hook that stops grouping once anyone touches the keyboard or mouse."""
    from desktop_manager.chrome.presence import InputWatch

    watch = InputWatch()

    def interrupted() -> str | None:
        if watch.user_moved():
            return "keyboard or mouse input; left the rest for the next run"
        watch.mark()
        return None

    return interrupted
