"""Run the due jobs for a trigger, one at a time, recording each outcome.

Each job runs as a subprocess with its own `logs/<job>.log` (one previous
generation kept), never in-process: a hung or crashing job then costs only its
own timeout, and the jobs after it still run. The state file is saved after
every job, so a run killed part-way keeps what it finished.

One run at a time holds `run.lock`. A logon run waits for a tick that got there
first; a tick that finds a run in progress skips, because the next tick is soon.
"""

from __future__ import annotations

import logging
import os
import subprocess
import sys
import time
from collections.abc import Callable, Iterable
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path

from desktop_manager.jobs.registry import Job, Trigger
from desktop_manager.jobs.state import LOCK_NAME, STATE_NAME, Outcome, is_due, read_state, write_state

logger = logging.getLogger(__name__)

_LOG_LIMIT_BYTES = 512 * 1024
_CREATE_NO_WINDOW = 0x08000000
LOGON_LOCK_WAIT_SECONDS = 30 * 60
TIMED_OUT = 124


@dataclass(frozen=True, slots=True)
class Planned:
    job: Job
    run: bool
    reason: str


Execute = Callable[[Job, Path], int]
IdleSeconds = Callable[[], float]


def plan(
    jobs: Iterable[Job],
    trigger: Trigger,
    state: dict[str, Outcome],
    *,
    now: datetime,
    booted: datetime,
    only: frozenset[str] = frozenset(),
    force: bool = False,
) -> list[Planned]:
    """Which jobs this run takes, and why each one is or is not running."""
    planned: list[Planned] = []
    for job in jobs:
        if only and job.name not in only:
            continue
        missing = [path for path in job.requires if not path.exists()]
        if missing:
            planned.append(Planned(job, run=False, reason=f"missing {missing[0]}"))
        elif force or job.name in only:
            planned.append(Planned(job, run=True, reason="requested"))
        elif retry := _retry(job, trigger, state.get(job.name), booted=booted):
            planned.append(Planned(job, run=True, reason=retry))
        elif trigger not in job.triggers:
            planned.append(Planned(job, run=False, reason=f"not on {trigger}"))
        elif not is_due(job, state.get(job.name), now=now, booted=booted):
            planned.append(Planned(job, run=False, reason=f"not due ({job.cadence})"))
        else:
            planned.append(Planned(job, run=True, reason=str(job.cadence)))
    return planned


def _retry(job: Job, trigger: Trigger, last: Outcome | None, *, booted: datetime) -> str | None:
    """Why a tick reruns a job whose run this boot said it could not run yet; None if it does not."""
    if trigger is not Trigger.TICK or last is None or last.started_at < booted:
        return None
    if last.returncode is None or last.returncode not in job.retry_exit_codes:
        return None
    return f"retry: last run exited {last.returncode}"


def run(
    jobs: Iterable[Job],
    trigger: Trigger,
    directory: Path,
    *,
    booted: datetime,
    only: frozenset[str] = frozenset(),
    force: bool = False,
    execute: Execute | None = None,
    idle_seconds: IdleSeconds | None = None,
    clock: Callable[[], datetime] = lambda: datetime.now().astimezone(),
    report: Callable[[str], None] = print,
) -> int:
    """Run the due jobs; 0 when every job that ran succeeded, else 1.

    A job with `idle_minutes` is checked against the machine's idle time just
    before it would start, after the jobs ahead of it, and skipped without a
    recorded outcome while someone is at the keyboard.
    """
    from desktop_manager.display_guard import hold_lock

    execute = execute or execute_subprocess
    idle_seconds = idle_seconds or machine_idle_seconds
    directory.mkdir(parents=True, exist_ok=True)
    wait = LOGON_LOCK_WAIT_SECONDS if trigger is Trigger.LOGON else 0
    with hold_lock(directory / LOCK_NAME, timeout_seconds=wait, sleep=time.sleep) as acquired:
        if not acquired:
            report(f"another jobs run holds {directory / LOCK_NAME}; skipping this {trigger} run")
            return 0
        state_path = directory / STATE_NAME
        state = read_state(state_path)
        failed = False
        for item in plan(jobs, trigger, state, now=clock(), booted=booted, only=only, force=force):
            if not item.run:
                report(f"skip {item.job.name}: {item.reason}")
                continue
            busy = None if item.reason == "requested" else _busy(item.job, idle_seconds)
            if busy:
                report(f"skip {item.job.name}: {busy}")
                continue
            report(f"run  {item.job.name} ({item.reason})")
            outcome = _run_one(item.job, trigger, directory / "logs", execute, clock)
            state[item.job.name] = outcome
            write_state(state_path, state)
            report(f"     {item.job.name}: {_describe(outcome)}")
            failed = failed or not outcome.ok
    return 1 if failed else 0


def _busy(job: Job, idle_seconds: IdleSeconds) -> str | None:
    if not job.idle_minutes:
        return None
    idle = idle_seconds()
    if idle >= job.idle_minutes * 60:
        return None
    return f"in use (idle {idle:.0f}s, needs {job.idle_minutes} min)"


def machine_idle_seconds() -> float:
    """Seconds since the last keyboard or mouse input; unbounded off Windows."""
    if sys.platform != "win32":
        return float("inf")
    from desktop_manager.chrome.presence import idle_seconds

    return idle_seconds()


def _run_one(job: Job, trigger: Trigger, logs: Path, execute: Execute, clock: Callable[[], datetime]) -> Outcome:
    started = clock()
    begun = time.monotonic()
    try:
        returncode = execute(job, logs)
        error = None
    except Exception as exc:
        logger.error("Job %s crashed", job.name, exc_info=True)
        returncode = None
        error = f"{type(exc).__name__}: {exc}"
    return Outcome(
        started=started.isoformat(timespec="seconds"),
        seconds=round(time.monotonic() - begun, 1),
        returncode=returncode,
        trigger=str(trigger),
        error=error,
    )


def _describe(outcome: Outcome) -> str:
    if outcome.error:
        return f"error after {outcome.seconds:.0f}s: {outcome.error}"
    return f"exit {outcome.returncode} after {outcome.seconds:.0f}s"


def log_path(logs: Path, job: Job) -> Path:
    return logs / f"{job.name}.log"


def execute_subprocess(job: Job, logs: Path) -> int:
    """Run `job` with no console window, appending its output to its log."""
    path = log_path(logs, job)
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.exists() and path.stat().st_size > _LOG_LIMIT_BYTES:
        path.replace(path.with_suffix(".log.1"))
    with path.open("a", encoding="utf-8") as log:
        log.write(f"--- {time.strftime('%Y-%m-%d %H:%M:%S')} {' '.join(job.argv)}\n")
        log.flush()
        try:
            completed = subprocess.run(
                job.argv,
                stdin=subprocess.DEVNULL,
                stdout=log,
                stderr=subprocess.STDOUT,
                timeout=job.timeout_minutes * 60,
                creationflags=_CREATE_NO_WINDOW if sys.platform == "win32" else 0,
                env={**os.environ, "PYTHONIOENCODING": "utf-8"},
                check=False,
            )
        except subprocess.TimeoutExpired:
            log.write(f"--- timed out after {job.timeout_minutes} min\n")
            return TIMED_OUT
        log.write(f"--- exit {completed.returncode}\n")
        return completed.returncode
