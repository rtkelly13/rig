from __future__ import annotations

import sys

import pytest

from desktop_manager.chrome import presence
from desktop_manager.chrome.cli import unattended_group_block
from desktop_manager.chrome.presence import Block, wait_until_clear


class _Clock:
    def __init__(self) -> None:
        self.now = 0.0
        self.pauses: list[float] = []

    def __call__(self) -> float:
        return self.now

    def sleep(self, seconds: float) -> None:
        self.pauses.append(seconds)
        self.now += seconds


def _blocks(clock: _Clock, clear_at: float, hint: bool = False):
    def blocked() -> Block | None:
        if clock.now >= clear_at:
            return None
        return "busy", (clear_at - clock.now if hint else None)

    return blocked


@pytest.mark.ci
def test_clear_at_once_does_not_sleep():
    clock = _Clock()
    outcome = wait_until_clear(_blocks(clock, 0), budget_seconds=60, sleep=clock.sleep, clock=clock)
    assert (outcome.ready, outcome.checks, clock.pauses) == (True, 1, [])


@pytest.mark.ci
def test_pauses_double_up_to_the_cap():
    clock = _Clock()
    outcome = wait_until_clear(
        _blocks(clock, 1000), budget_seconds=400, first_pause=5, max_pause=60, sleep=clock.sleep, clock=clock
    )
    assert outcome.ready is False
    assert clock.pauses[:6] == [5, 10, 20, 40, 60, 60]
    assert sum(clock.pauses) == 400
    assert outcome.last_block == "busy"


@pytest.mark.ci
def test_a_hint_wakes_the_wait_exactly_when_the_block_may_clear():
    clock = _Clock()
    clock.now = 0
    outcome = wait_until_clear(
        _blocks(clock, 3, hint=True), budget_seconds=600, first_pause=60, sleep=clock.sleep, clock=clock
    )
    assert outcome.ready is True
    assert clock.pauses == [3]


@pytest.mark.ci
def test_capped_pauses_catch_an_idle_spell_well_before_a_five_minute_lock():
    # The user stops typing at t=500; grouping wants 60s idle; the machine locks at 300s idle.
    clock = _Clock()
    went_idle = 500.0

    def blocked() -> Block | None:
        idle = clock.now - went_idle if clock.now >= went_idle else 0.0
        return None if idle >= 60 else ("busy", 60 - idle)

    outcome = wait_until_clear(blocked, budget_seconds=3600, max_pause=60, sleep=clock.sleep, clock=clock)
    assert outcome.ready is True
    assert clock.now - went_idle < 300


@pytest.mark.ci
def test_block_reports_a_locked_session_first(monkeypatch: pytest.MonkeyPatch):
    monkeypatch.setattr(presence, "session_locked", lambda: True)
    monkeypatch.setattr(presence, "idle_seconds", lambda: 9999.0)
    assert unattended_group_block(lambda: [], idle_minutes=1) == ("the session is locked", None)


@pytest.mark.ci
def test_block_says_how_long_until_idle_is_enough(monkeypatch: pytest.MonkeyPatch):
    monkeypatch.setattr(presence, "session_locked", lambda: False)
    monkeypatch.setattr(presence, "idle_seconds", lambda: 20.0)
    reason, hint = unattended_group_block(lambda: [], idle_minutes=1) or ("", None)
    assert "20s ago" in reason
    assert hint == pytest.approx(40.0)


@pytest.mark.ci
def test_idle_unlocked_machine_without_a_call_is_clear(monkeypatch: pytest.MonkeyPatch):
    monkeypatch.setattr(presence, "session_locked", lambda: False)
    monkeypatch.setattr(presence, "idle_seconds", lambda: 61.0)
    assert unattended_group_block(lambda: [], idle_minutes=1) is None


@pytest.mark.windows
@pytest.mark.skipif(sys.platform != "win32", reason="needs the Windows input desktop")
def test_session_is_not_locked_while_tests_run():
    assert presence.session_locked() is False
