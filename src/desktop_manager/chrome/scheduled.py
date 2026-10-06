"""The scheduled task's entry point: `organise --unattended`, with output to a log file.

Task Scheduler starts this under `pythonw.exe`, so no console window flashes up
every hour; pythonw has no stdout, so everything goes to `organise.log` beside the
installed environment instead. The log keeps one previous generation.

A run waits up to `DEFAULT_WAIT_MINUTES` for the machine to go idle, inside the
task's `TIME_LIMIT_MINUTES`. Shortly before that limit, faulthandler writes every
thread's stack to the log, so a run that hangs and gets killed says where it was.
"""

from __future__ import annotations

import faulthandler
import os
import sys
import time
import traceback
from pathlib import Path

_LOG_LIMIT_BYTES = 1024 * 1024
LOG_NAME = "organise.log"
COMMAND = ("organise", "--unattended")
DEFAULT_WAIT_MINUTES = 45
TIME_LIMIT_MINUTES = 55
_HANG_DUMP_SECONDS = (TIME_LIMIT_MINUTES - 2) * 60


def install_root() -> Path:
    """Where the installer puts the snapshot environment and where this logs."""
    base = os.environ.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
    return Path(base) / "shared-utilities" / "chrome-tabs"


def main() -> int:
    log_path = install_root() / LOG_NAME
    log_path.parent.mkdir(parents=True, exist_ok=True)
    if log_path.exists() and log_path.stat().st_size > _LOG_LIMIT_BYTES:
        log_path.replace(log_path.with_suffix(".log.1"))
    with log_path.open("a", encoding="utf-8") as log:
        sys.stdout = sys.stderr = log
        log.write(f"--- {time.strftime('%Y-%m-%d %H:%M:%S')} {' '.join(COMMAND)}\n")
        log.flush()
        faulthandler.dump_traceback_later(_HANG_DUMP_SECONDS, file=log)
        try:
            from desktop_manager.chrome.cli import chrome_tabs_app

            code = chrome_tabs_app(list(COMMAND), standalone_mode=False)
            return code if isinstance(code, int) else 0
        except SystemExit as exit_:
            return exit_.code if isinstance(exit_.code, int) else 1
        except Exception:
            traceback.print_exc()
            return 1
        finally:
            faulthandler.cancel_dump_traceback_later()
            log.flush()


if __name__ == "__main__":
    raise SystemExit(main())
