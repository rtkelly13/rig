"""GitHub CLI token scope policy: declare the scopes gh should hold, diff, and reconcile."""

from __future__ import annotations

import json
import shutil
import subprocess
from dataclasses import dataclass
from pathlib import Path
from typing import Any, cast

from pydantic import BaseModel, Field
from rich.console import Console
from rich.prompt import Confirm
from rich.table import Table

from ..engine.context import StepContext
from ..engine.registry import step

console = Console()

POLICY_PATH = Path(__file__).parent.parent / "config" / "gh_scopes.json"

# Parent scope -> scopes it grants (https://docs.github.com/en/apps/oauth-apps/building-oauth-apps/scopes-for-oauth-apps)
SCOPE_IMPLIES: dict[str, tuple[str, ...]] = {
    "repo": ("repo:status", "repo_deployment", "public_repo", "repo:invite", "security_events"),
    "admin:org": ("write:org", "manage_runners:org"),
    "write:org": ("read:org",),
    "write:packages": ("read:packages",),
    "user": ("read:user", "user:email", "user:follow"),
    "project": ("read:project",),
    "admin:public_key": ("write:public_key",),
    "write:public_key": ("read:public_key",),
    "admin:repo_hook": ("write:repo_hook",),
    "write:repo_hook": ("read:repo_hook",),
    "admin:gpg_key": ("write:gpg_key",),
    "write:gpg_key": ("read:gpg_key",),
    "admin:ssh_signing_key": ("write:ssh_signing_key",),
    "write:ssh_signing_key": ("read:ssh_signing_key",),
    "admin:enterprise": ("manage_runners:enterprise", "manage_billing:enterprise", "read:enterprise"),
    "manage_billing:enterprise": ("read:enterprise",),
}


class ScopeEntry(BaseModel):
    """One scope with the reason it is (or is not) held."""

    scope: str
    rationale: str


class GhScopePolicy(BaseModel):
    """Declared token scopes for the local gh credential."""

    host: str = "github.com"
    required: list[ScopeEntry] = Field(default_factory=list[ScopeEntry])
    disallowed: list[ScopeEntry] = Field(default_factory=list[ScopeEntry])


@dataclass(frozen=True)
class ScopeReport:
    """Diff between the declared policy and the scopes the token actually holds."""

    granted: frozenset[str]
    missing: tuple[str, ...]
    disallowed: tuple[str, ...]
    undeclared: tuple[str, ...]

    @property
    def compliant(self) -> bool:
        return not self.missing and not self.disallowed


def load_scope_policy(path: Path = POLICY_PATH) -> GhScopePolicy:
    """Load the declared scope policy."""
    return GhScopePolicy.model_validate_json(path.read_text(encoding="utf-8"))


def expand_scopes(scopes: set[str] | frozenset[str]) -> set[str]:
    """Return the scopes plus everything they transitively imply."""
    expanded = set(scopes)
    pending = list(scopes)
    while pending:
        for child in SCOPE_IMPLIES.get(pending.pop(), ()):
            if child not in expanded:
                expanded.add(child)
                pending.append(child)
    return expanded


def get_token_scopes(host: str) -> frozenset[str] | None:
    """Read the active account's token scopes for a host, or None when gh is absent or logged out."""
    if not shutil.which("gh"):
        return None
    res = subprocess.run(
        ["gh", "auth", "status", "--hostname", host, "--json", "hosts"],
        capture_output=True,
        text=True,
        check=False,
    )
    try:
        data = cast(dict[str, Any], json.loads(res.stdout))
    except json.JSONDecodeError:
        return None
    accounts = cast(list[dict[str, Any]], data.get("hosts", {}).get(host, []))
    active = next((a for a in accounts if a.get("active") and a.get("state") == "success"), None)
    if active is None:
        return None
    raw = str(active.get("scopes", ""))
    return frozenset(s.strip() for s in raw.split(",") if s.strip())


def evaluate_scopes(policy: GhScopePolicy, granted: frozenset[str]) -> ScopeReport:
    """Compare granted scopes against the policy, honouring scope implication."""
    effective = expand_scopes(granted)
    required = [e.scope for e in policy.required]
    missing = tuple(s for s in required if s not in effective)
    disallowed = tuple(e.scope for e in policy.disallowed if e.scope in granted)
    covered = expand_scopes(set(required))
    undeclared = tuple(sorted(s for s in granted if s not in covered and s not in disallowed))
    return ScopeReport(granted=granted, missing=missing, disallowed=disallowed, undeclared=undeclared)


def refresh_command(policy: GhScopePolicy, report: ScopeReport) -> list[str] | None:
    """Build the single gh auth refresh that brings the token in line with the policy."""
    if report.compliant:
        return None
    cmd = ["gh", "auth", "refresh", "--hostname", policy.host]
    if report.missing:
        cmd += ["--scopes", ",".join(report.missing)]
    if report.disallowed:
        cmd += ["--remove-scopes", ",".join(report.disallowed)]
    return cmd


def login_command(policy: GhScopePolicy) -> list[str]:
    """Build the from-scratch login that requests every declared scope at once."""
    scopes = ",".join(e.scope for e in policy.required)
    return ["gh", "auth", "login", "--hostname", policy.host, "--git-protocol", "ssh", "--web", "--scopes", scopes]


def render_scope_table(policy: GhScopePolicy, report: ScopeReport) -> Table:
    """Render the per-scope compliance table."""
    table = Table(title=f"GitHub CLI token scopes ({policy.host})", show_header=True)
    table.add_column("Scope", style="cyan")
    table.add_column("Status", justify="center")
    table.add_column("Rationale", style="dim")
    effective = expand_scopes(report.granted)
    for e in policy.required:
        ok = e.scope in effective
        table.add_row(e.scope, "[green]✓ Granted[/green]" if ok else "[red]✗ Missing[/red]", e.rationale)
    for e in policy.disallowed:
        if e.scope in report.disallowed:
            table.add_row(e.scope, "[red]✗ Disallowed[/red]", e.rationale)
    for s in report.undeclared:
        table.add_row(s, "[yellow]! Undeclared[/yellow]", "Held but not in gh_scopes.json; declare it or remove it")
    return table


@step(
    name="GitHub CLI Scopes",
    description="Reconcile gh token scopes against the declared policy in gh_scopes.json",
    confirm_message="Would you like to check GitHub CLI token scopes?",
    default_confirm=True,
)
def run_github_cli_setup(ctx: StepContext) -> None:
    """Report scope drift and, in full mode, refresh the token to match the policy."""
    policy = load_scope_policy()
    granted = get_token_scopes(policy.host)
    if granted is None:
        console.print(f"[yellow]! gh is not installed or not logged in to {policy.host}.[/yellow]")
        console.print(f"  Log in with every declared scope:\n  [bold]{' '.join(login_command(policy))}[/bold]")
        return

    report = evaluate_scopes(policy, granted)
    console.print(render_scope_table(policy, report))

    cmd = refresh_command(policy, report)
    if cmd is None:
        console.print("[green]✓ gh token scopes match the declared policy.[/green]")
        return

    if ctx.dry_run or ctx.mode != "full":
        console.print(f"[yellow]Run to reconcile:[/yellow] [bold]{' '.join(cmd)}[/bold]")
        return

    if Confirm.ask(f"Run [bold]{' '.join(cmd)}[/bold]? (opens a browser device-code flow)", default=True):
        subprocess.run(cmd, check=False)
