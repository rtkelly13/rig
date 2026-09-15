"""Read-only policy evaluation for estate commands and CLI surfaces."""

from __future__ import annotations

import fnmatch
import json
import re
import shlex
import tomllib
from collections import Counter
from pathlib import Path
from typing import cast

from shared_utilities.policy.models import CommandRisk, CommandRule, Policy, ProjectCommand


def get_policy_path() -> Path:
    """Return the checked-in policy path."""
    return Path(__file__).resolve().parents[3] / "config" / "cli-allowlists.json"


def load_policy(path: Path | None = None) -> Policy:
    """Load and validate the estate policy, failing closed on malformed rules."""
    policy_path = path or get_policy_path()
    raw = cast(dict[str, object], json.loads(policy_path.read_text(encoding="utf-8")))
    skills = cast(dict[str, object], raw.get("skills", {}))
    commands = cast(dict[str, object], raw.get("commands", {}))
    rules: list[CommandRule] = []
    for risk in CommandRisk:
        entries = commands.get(risk.value, [])
        if not isinstance(entries, list):
            continue
        entries = cast(list[object], entries)
        for entry in entries:
            if isinstance(entry, str):
                rules.append(CommandRule(pattern=entry, risk=risk))
            elif isinstance(entry, dict):
                rule_data = cast(dict[str, object], entry)
                pattern = rule_data.get("pattern")
                if not isinstance(pattern, str):
                    continue
                rules.append(
                    CommandRule(
                        pattern=pattern,
                        risk=risk,
                        rationale=str(rule_data.get("rationale", "")),
                    )
                )
    allowlist: list[object] = []
    allowlist_path = skills.get("allowlist_file")
    if isinstance(allowlist_path, str):
        allowlist_data = json.loads((policy_path.parent / allowlist_path).read_text(encoding="utf-8"))
        if isinstance(allowlist_data, list):
            allowlist = cast(list[object], allowlist_data)
    elif isinstance(skills.get("allow"), list):
        allowlist = cast(list[object], skills["allow"])
    return Policy(
        skills_allowlist=[item for item in allowlist if isinstance(item, str)],
        command_rules=rules,
    )


def check_command(command: str, policy: Policy | None = None) -> CommandRisk:
    """Classify a command using the most specific matching policy rule.

    Denied rules win, followed by external, local, and safe rules. Unknown
    commands are denied so a new command cannot silently bypass review.
    """
    normalized = " ".join(command.strip().split())
    if not _is_direct_command(normalized):
        return CommandRisk.DENIED
    matches = [rule for rule in (policy or load_policy()).command_rules if fnmatch.fnmatch(normalized, rule.pattern)]
    if not matches:
        return CommandRisk.DENIED
    precedence = {
        CommandRisk.DENIED: 3,
        CommandRisk.EXTERNAL: 2,
        CommandRisk.LOCAL: 1,
        CommandRisk.SAFE: 0,
    }
    return max(matches, key=lambda rule: (precedence[rule.risk], len(rule.pattern))).risk


def _is_direct_command(command: str) -> bool:
    """Reject shell composition before glob policy matching can hide it."""
    if not command or any(marker in command for marker in ("$(", "`", "\n", "\r")):
        return False
    try:
        lexer = shlex.shlex(command, posix=True, punctuation_chars=";&|<>")
        lexer.whitespace_split = True
        tokens = list(lexer)
    except ValueError:
        return False
    control_tokens = {";", "&", "&&", "|", "||", ">", ">>", "<", "<<"}
    return bool(tokens) and not any(token in control_tokens for token in tokens)


def _command_risk(name: str, invocation: str) -> CommandRisk:
    text = f"{name} {invocation}".lower()
    if any(word in text for word in ("publish", "deploy", "destroy", "push", "rm ", "reset", "clean")):
        return CommandRisk.EXTERNAL
    if any(
        word in text
        for word in (
            "format",
            "--write",
            "--fix",
            "update",
            "prepare",
            "build",
            "coverage",
            "snapshot",
            "watch",
            "e2e",
            "live",
            " dev",
            " start",
            " serve",
        )
    ):
        return CommandRisk.LOCAL
    if any(word in text for word in ("test", "lint", "check", "typecheck", "status", "help", "validate")):
        return CommandRisk.SAFE
    return CommandRisk.LOCAL


def audit_project_commands(root: Path) -> list[ProjectCommand]:
    """Discover package scripts and Python entrypoints across direct child repos."""
    projects = [root, *sorted(path for path in root.iterdir() if path.is_dir() and not path.name.startswith("."))]
    results: list[ProjectCommand] = []
    for project in projects:
        package_file = project / "package.json"
        if package_file.is_file():
            data = json.loads(package_file.read_text(encoding="utf-8"))
            for name, invocation in data.get("scripts", {}).items():
                if isinstance(name, str) and isinstance(invocation, str):
                    results.append(
                        ProjectCommand(
                            project=project.name,
                            manifest=package_file,
                            name=name,
                            invocation=f"pnpm {name}",
                            risk=_command_risk(name, invocation),
                            source=invocation,
                        )
                    )
        pyproject = project / "pyproject.toml"
        if pyproject.is_file():
            data = tomllib.loads(pyproject.read_text(encoding="utf-8"))
            for name, target in data.get("project", {}).get("scripts", {}).items():
                if isinstance(name, str) and isinstance(target, str):
                    results.append(
                        ProjectCommand(
                            project=project.name,
                            manifest=pyproject,
                            name=name,
                            invocation=f"uv run {name}",
                            risk=_command_risk(name, target),
                            source=target,
                        )
                    )
    return sorted(results, key=lambda item: (item.project, item.invocation))


def summarize_history(history_path: Path | None = None) -> Counter[str]:
    """Summarize known command families without returning raw history lines."""
    path = history_path or Path.home() / ".zsh_history"
    counts: Counter[str] = Counter()
    if not path.is_file():
        return counts
    patterns = {
        "uv validation": re.compile(r"\buv run (help|status|pytest|ruff|pyright|check)\b"),
        "pnpm validation": re.compile(r"\bpnpm (test|typecheck|lint|build|check|ci)\b"),
        "git inspection": re.compile(r"\bgit (status|diff|log|show|branch)\b"),
        "workspace inspection": re.compile(r"\bworkspace (skills|status|audit|projects)\b"),
    }
    for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
        for family, pattern in patterns.items():
            if pattern.search(line):
                counts[family] += 1
                break
    return counts
