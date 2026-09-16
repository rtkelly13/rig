"""Project the estate command policy into native agent permission files."""

from __future__ import annotations

import json
import shlex
from dataclasses import dataclass
from pathlib import Path
from typing import Any, cast

from shared_utilities.policy.models import CommandRisk, Policy, ProjectionResult, ProjectionStatus

_BEGIN_MARKER = "# BEGIN shared-utilities policy"
_END_MARKER = "# END shared-utilities policy"


@dataclass(frozen=True)
class NativeProjection:
    """A native permission writer for one supported agent surface."""

    system: str
    path: Path | None

    def apply(self, policy: Policy, dry_run: bool = False) -> ProjectionResult:
        if self.path is None:
            return ProjectionResult(
                self.system,
                None,
                ProjectionStatus.UNSUPPORTED,
                "No persistent command permission file is exposed by this CLI.",
            )

        try:
            if self.system == "codex":
                return _apply_codex(self.path, policy, dry_run)
            data = _load_json(self.path)
            rendered = _render_json_config(self.system, data, policy)
            if rendered == data:
                return ProjectionResult(self.system, self.path, ProjectionStatus.UNCHANGED, "Already up to date.")
            if dry_run:
                return ProjectionResult(self.system, self.path, ProjectionStatus.DRY_RUN, "Would update native rules.")
            self.path.parent.mkdir(parents=True, exist_ok=True)
            self.path.write_text(json.dumps(rendered, indent=2) + "\n", encoding="utf-8")
            return ProjectionResult(self.system, self.path, ProjectionStatus.APPLIED, "Updated native rules.")
        except (OSError, UnicodeError, ValueError, json.JSONDecodeError) as exc:
            return ProjectionResult(self.system, self.path, ProjectionStatus.FAILED, str(exc))


def get_native_projection(system: str, home: Path | None = None) -> NativeProjection:
    """Resolve the native permission path for an agent without touching disk."""
    base_home = home or Path.home()
    if system == "claude":
        return NativeProjection(system, base_home / ".claude" / "settings.json")
    if system == "codex":
        return NativeProjection(system, base_home / ".codex" / "rules" / "default.rules")
    if system == "opencode":
        config_dir = base_home / ".config" / "opencode"
        for name in ("opencode.json", "opencode.jsonc", "config.json"):
            candidate = config_dir / name
            if candidate.is_file():
                return NativeProjection(system, candidate)
        return NativeProjection(system, config_dir / "opencode.json")
    if system == "antigravity":
        return NativeProjection(system, base_home / ".gemini" / "antigravity-cli" / "settings.json")
    raise ValueError(f"Unknown native permission system: {system}")


def project_native_permissions(
    policy: Policy,
    systems: list[str] | None = None,
    home: Path | None = None,
    dry_run: bool = False,
) -> list[ProjectionResult]:
    """Apply policy to selected agent surfaces, preserving unmanaged settings."""
    target_systems = systems or ["opencode", "claude", "codex", "antigravity"]
    return [get_native_projection(system, home).apply(policy, dry_run=dry_run) for system in target_systems]


def command_prefix(pattern: str) -> tuple[list[str], bool] | None:
    """Convert a policy glob into a native command prefix and wildcard flag."""
    wildcard = pattern.rstrip().endswith("*")
    text = pattern.rstrip()[:-1].rstrip() if wildcard else pattern.strip()
    if "*" in text or "?" in text:
        return None
    try:
        tokens = shlex.split(text)
    except ValueError:
        return None
    return (tokens, wildcard) if tokens else None


def _rules_for(policy: Policy, risk: CommandRisk) -> list[tuple[list[str], bool]]:
    return [prefix for rule in policy.command_rules if rule.risk is risk if (prefix := command_prefix(rule.pattern))]


def _render_json_config(system: str, data: dict[str, Any], policy: Policy) -> dict[str, Any]:
    rendered = cast(dict[str, Any], json.loads(json.dumps(data)))
    if system in {"claude", "antigravity"}:
        raw_permissions = rendered.get("permissions")
        if raw_permissions is None:
            permissions: dict[str, Any] = {}
            rendered["permissions"] = permissions
        elif isinstance(raw_permissions, dict):
            permissions = cast(dict[str, Any], raw_permissions)
        else:
            raise ValueError("permissions must be an object")
        raw_allow = permissions.get("allow")
        raw_deny = permissions.get("deny")
        if raw_allow is None:
            allow: list[Any] = []
            permissions["allow"] = allow
        elif isinstance(raw_allow, list):
            allow = cast(list[Any], raw_allow)
        else:
            raise ValueError("permissions.allow must be an array")
        if raw_deny is None:
            deny: list[Any] = []
            permissions["deny"] = deny
        elif isinstance(raw_deny, list):
            deny = cast(list[Any], raw_deny)
        else:
            raise ValueError("permissions.deny must be an array")
        if system == "claude":
            _merge_unique(
                allow,
                [_claude_rule(prefix, wildcard) for prefix, wildcard in _rules_for(policy, CommandRisk.SAFE)],
            )
            _merge_unique(
                deny,
                [_claude_rule(prefix, wildcard) for prefix, wildcard in _rules_for(policy, CommandRisk.DENIED)],
            )
        else:
            _merge_unique(
                allow,
                _antigravity_rules(policy, CommandRisk.SAFE),
            )
            _merge_unique(
                deny,
                _antigravity_rules(policy, CommandRisk.DENIED),
            )
        return rendered

    if system == "opencode":
        raw_permission = rendered.get("permission")
        if raw_permission is None:
            permission: dict[str, Any] = {}
            rendered["permission"] = permission
        elif isinstance(raw_permission, dict):
            permission = cast(dict[str, Any], raw_permission)
        else:
            raise ValueError("permission must be an object")
        raw_bash = permission.get("bash")
        if raw_bash is None:
            bash: dict[str, Any] = {}
            permission["bash"] = bash
        elif isinstance(raw_bash, dict):
            bash = cast(dict[str, Any], raw_bash)
        else:
            raise ValueError("permission.bash must be an object")
        bash.setdefault("*", "ask")
        for risk, effect in (
            (CommandRisk.SAFE, "allow"),
            (CommandRisk.LOCAL, "ask"),
            (CommandRisk.EXTERNAL, "ask"),
            (CommandRisk.DENIED, "deny"),
        ):
            for prefix, wildcard in _rules_for(policy, risk):
                bash.setdefault(_opencode_rule(prefix, wildcard), effect)
        return rendered

    raise ValueError(f"JSON projection is not supported for {system}")


def _load_json(path: Path) -> dict[str, Any]:
    if not path.is_file():
        return {}
    data = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(data, dict):
        raise ValueError("native config root must be an object")
    return cast(dict[str, Any], data)


def _merge_unique(target: list[Any], values: list[str]) -> None:
    existing = {item for item in target if isinstance(item, str)}
    for value in values:
        if value not in existing:
            target.append(value)
            existing.add(value)


def _claude_rule(prefix: list[str], wildcard: bool) -> str:
    command = " ".join(prefix)
    return f"Bash({command}:*)" if wildcard else f"Bash({command})"


def _opencode_rule(prefix: list[str], wildcard: bool) -> str:
    command = " ".join(prefix)
    return f"{command} *" if wildcard else command


def _antigravity_rules(policy: Policy, risk: CommandRisk) -> list[str]:
    rules: list[str] = []
    network_prefixes = {("git", "push"), ("git", "fetch"), ("git", "ls-remote")}
    for prefix, _wildcard in _rules_for(policy, risk):
        cmd = " ".join(prefix)
        rules.append(f"command({cmd})")
        if tuple(prefix) in network_prefixes or risk is CommandRisk.DENIED:
            rules.append(f"unsandboxed({cmd})")
    return rules


def _codex_rule(prefix: list[str], decision: str, rationale: str) -> str:
    pattern = ", ".join(json.dumps(token) for token in prefix)
    return f"prefix_rule(\n    pattern=[{pattern}],\n    decision={decision!r},\n    justification={rationale!r},\n)"


def _apply_codex(path: Path, policy: Policy, dry_run: bool) -> ProjectionResult:
    existing = path.read_text(encoding="utf-8") if path.is_file() else ""
    blocks: list[str] = []
    rationales = {
        CommandRisk.SAFE: "Estate validation command.",
        CommandRisk.LOCAL: "Local mutation requires approval.",
        CommandRisk.EXTERNAL: "External side effect requires approval.",
        CommandRisk.DENIED: "Blocked by the estate policy.",
    }
    decisions = {
        CommandRisk.SAFE: "allow",
        CommandRisk.LOCAL: "prompt",
        CommandRisk.EXTERNAL: "prompt",
        CommandRisk.DENIED: "forbidden",
    }
    for risk in CommandRisk:
        for prefix, _wildcard in _rules_for(policy, risk):
            blocks.append(_codex_rule(prefix, decisions[risk], rationales[risk]))
    managed = f"{_BEGIN_MARKER}\n{chr(10).join(blocks)}\n{_END_MARKER}"
    if _BEGIN_MARKER in existing and _END_MARKER in existing:
        before, remainder = existing.split(_BEGIN_MARKER, 1)
        _old, after = remainder.split(_END_MARKER, 1)
        updated = f"{before.rstrip()}\n\n{managed}\n{after.lstrip()}"
    else:
        updated = f"{existing.rstrip()}\n\n{managed}\n" if existing.strip() else f"{managed}\n"
    if updated == existing:
        return ProjectionResult("codex", path, ProjectionStatus.UNCHANGED, "Already up to date.")
    if dry_run:
        return ProjectionResult("codex", path, ProjectionStatus.DRY_RUN, "Would update native rules.")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(updated, encoding="utf-8")
    return ProjectionResult("codex", path, ProjectionStatus.APPLIED, "Updated managed native rules block.")
