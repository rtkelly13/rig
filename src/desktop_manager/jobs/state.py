"""What the coordinator remembers between runs: each job's last outcome.

`state.json` maps job name to its last `Outcome`. Nothing else reads it, so its
shape can change; an unreadable file reads as empty, which only makes every
job due once.
"""

from __future__ import annotations

import json
from dataclasses import asdict, dataclass
from datetime import datetime, timedelta
from pathlib import Path

from pydantic import StrictFloat, StrictInt, StrictStr

from desktop_manager.jobs.registry import DAILY_HOURS, Cadence, Job
from shared_utilities.typed_json import Lenient, try_decode, try_decode_json

STATE_NAME = "state.json"
LOCK_NAME = "run.lock"


def jobs_dir() -> Path:
    from desktop_manager.runtime import base_dir

    return base_dir() / "jobs"


def logs_dir() -> Path:
    return jobs_dir() / "logs"


@dataclass(frozen=True, slots=True)
class Outcome:
    started: str
    seconds: float
    returncode: int | None
    trigger: str
    error: str | None = None

    @property
    def started_at(self) -> datetime:
        return datetime.fromisoformat(self.started)

    @property
    def ok(self) -> bool:
        return self.returncode == 0 and self.error is None


def read_state(path: Path) -> dict[str, Outcome]:
    try:
        text = path.read_text(encoding="utf-8")
    except OSError:
        return {}
    raw = try_decode_json(dict[str, object], text)
    if raw is None:
        return {}
    parsed = {name: _outcome(entry) for name, entry in raw.items()}
    return {name: outcome for name, outcome in parsed.items() if outcome is not None}


@dataclass(frozen=True, slots=True)
class _StoredOutcome:
    started: StrictStr
    seconds: StrictInt | StrictFloat
    trigger: StrictStr
    returncode: Lenient[StrictInt] = None
    error: Lenient[StrictStr] = None


def _outcome(value: object) -> Outcome | None:
    stored = try_decode(_StoredOutcome, value)
    if stored is None:
        return None
    try:
        datetime.fromisoformat(stored.started)
    except ValueError:
        return None
    return Outcome(
        started=stored.started,
        seconds=float(stored.seconds),
        returncode=stored.returncode,
        trigger=stored.trigger,
        error=stored.error,
    )


def write_state(path: Path, state: dict[str, Outcome]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(".tmp")
    payload = {name: asdict(outcome) for name, outcome in sorted(state.items())}
    temporary.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    temporary.replace(path)


def is_due(job: Job, last: Outcome | None, *, now: datetime, booted: datetime) -> bool:
    """Whether `job`'s cadence wants it now. Triggers are checked by the caller."""
    if job.cadence is Cadence.EVERY_RUN or last is None:
        return True
    if job.cadence is Cadence.ONCE_PER_BOOT:
        return last.started_at < booted
    return now - last.started_at >= timedelta(hours=DAILY_HOURS)
