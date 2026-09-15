"""Enforced, shell-free execution boundary for estate commands."""

from __future__ import annotations

import subprocess
from collections.abc import Sequence
from pathlib import Path

from shared_utilities.policy.engine import check_command
from shared_utilities.policy.models import CommandRisk, Policy

_CONTROL_TOKENS = frozenset({";", "&", "&&", "|", "||", ">", ">>", "<", "<<"})


def parse_direct_command(args: Sequence[str]) -> list[str]:
    """Validate a command as argv and reject shell composition syntax."""
    command = list(args)
    if not command:
        raise ValueError("a command is required after '--'")
    if any(not token or "\x00" in token for token in command):
        raise ValueError("command arguments must be non-empty and contain no NUL bytes")
    if any(token in _CONTROL_TOKENS or "$(" in token or "`" in token for token in command):
        raise ValueError("shell operators and command substitution are not accepted; pass direct argv only")
    return command


def run_policy_command(
    args: Sequence[str],
    policy: Policy | None = None,
    approve: bool = False,
    cwd: Path | None = None,
) -> int:
    """Run an allowed command without invoking a shell and return its exit code."""
    command = parse_direct_command(args)
    risk = check_command(" ".join(command), policy)
    if risk is CommandRisk.DENIED:
        raise PermissionError("command is denied by the estate policy")
    if risk is not CommandRisk.SAFE and not approve:
        raise PermissionError(f"{risk.value} commands require --approve")
    completed = subprocess.run(command, cwd=cwd, check=False, shell=False)
    return completed.returncode
