"""Thin ``agent-browser`` launcher — finds the binary and forwards args.

Analogous to ``agent_launcher/cli.py`` in the workspace/playbook repo. Reads
stored preferences (profile dir, headed flag) and prepends the corresponding
default flags before forwarding any passthrough arguments verbatim to the
``agent-browser`` binary. Consumed by the Typer CLI in ``cli.py``.
"""

from __future__ import annotations

import shutil
import subprocess

from rich.console import Console

from shared_utilities.agent_browser.prefs import build_default_args, effective_profile_dir

_console = Console(stderr=True)

_BINARY = "agent-browser"


def _find_binary() -> str | None:
    """Return the resolved path to the ``agent-browser`` binary, or ``None``."""
    return shutil.which(_BINARY)


def launch(passthrough: list[str], *, prepend_defaults: bool = True) -> int:
    """Locate ``agent-browser`` and exec it with optional default flags prepended.

    Args:
        passthrough: Arguments forwarded verbatim to the underlying CLI.
        prepend_defaults: When ``True``, prepend the stored default flags
            (``--profile``, ``--headed``) before ``passthrough``. Set to
            ``False`` when the caller has already assembled the full arg list.

    Returns:
        The exit code of the subprocess, or a standard error code.
    """
    resolved = _find_binary()
    if resolved is None:
        _console.print(
            f"[red]✗[/] '{_BINARY}' was not found on PATH.\n"
            "Install it with: npm install -g agent-browser\n"
            "Then run: agent-browser install"
        )
        return 127

    args = (build_default_args() if prepend_defaults else []) + passthrough

    try:
        return subprocess.run([resolved, *args]).returncode
    except KeyboardInterrupt:
        return 130


def print_config() -> None:
    """Print the resolved binary path and effective default args."""
    resolved = _find_binary()
    profile = effective_profile_dir()
    defaults = build_default_args()
    binary_line = resolved or f"[red]NOT FOUND[/] (install with: npm install -g {_BINARY})"
    _console.print(f"binary:  {binary_line}")
    _console.print(f"profile: {profile}")
    _console.print(f"defaults: {' '.join(defaults) or '(none)'}")
