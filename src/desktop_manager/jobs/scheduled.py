"""The scheduled tasks' entry point: `python -m desktop_manager.jobs.scheduled logon|tick`.

Task Scheduler starts this under `pythonw.exe`, so nothing flashes up every
`TICK_MINUTES`; pythonw has no stdout, so the run's own narrative goes to
`jobs/coordinator.log` and each job's output to `jobs/logs/<job>.log`.

A logon run first waits for Explorer's shell window, the precondition for the
virtual-desktop APIs the restore uses, instead of a blind trigger delay.
"""

from __future__ import annotations

import logging
import sys
import time

from desktop_manager.jobs.registry import Trigger, current_environment, default_jobs
from desktop_manager.jobs.session_windows import boot_time, wait_for_shell
from desktop_manager.jobs.state import jobs_dir

logger = logging.getLogger(__name__)

LOG_NAME = "coordinator.log"
_LOG_LIMIT_BYTES = 512 * 1024
SHELL_READY_TIMEOUT_SECONDS = 120


def main(argv: list[str] | None = None) -> int:
    arguments = sys.argv[1:] if argv is None else argv
    trigger = Trigger(arguments[0]) if arguments else Trigger.TICK
    directory = jobs_dir()
    log_path = directory / LOG_NAME
    log_path.parent.mkdir(parents=True, exist_ok=True)
    if log_path.exists() and log_path.stat().st_size > _LOG_LIMIT_BYTES:
        log_path.replace(log_path.with_suffix(".log.1"))
    with log_path.open("a", encoding="utf-8") as log:
        sys.stdout = sys.stderr = log

        def report(line: str) -> None:
            log.write(f"{time.strftime('%Y-%m-%d %H:%M:%S')} [{trigger}] {line}\n")
            log.flush()

        try:
            if trigger is Trigger.LOGON:
                ready = wait_for_shell(SHELL_READY_TIMEOUT_SECONDS)
                report("Explorer shell ready" if ready else "shell probe timed out; continuing")
            from desktop_manager.jobs.runner import run

            return run(default_jobs(current_environment()), trigger, directory, booted=boot_time(), report=report)
        except Exception:
            logger.exception("Jobs coordinator run crashed (trigger %s)", trigger)
            return 1


if __name__ == "__main__":
    raise SystemExit(main())
