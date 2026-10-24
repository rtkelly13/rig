"""`workspace orca doctor`: compare the Orca install against `config/orca.json`. Read-only.

Orca keeps its settings in a SQLite document store that it holds open and rewrites while it
runs, so this never opens the live database. It reads the newest
`profile-state.db.backup.*.db` that Orca writes beside it, and reports that copy's age.
Repos come from the live `orca repo list --json`, which is safe while Orca runs.

Nothing here writes Orca state. Settings change in Orca's Settings UI; repo visibility
changes through `orca repo set`. Each finding says which.
"""

from __future__ import annotations

import os
import sqlite3
import subprocess
import sys
from collections.abc import Callable
from contextlib import closing
from dataclasses import dataclass, field
from datetime import UTC, datetime
from pathlib import Path
from typing import Annotated, Literal

from pydantic import Field

from shared_utilities.typed_json import Lenient, decode, decode_json, try_decode_json
from shared_utilities.workspace.packages import Status

CONFIG_RELATIVE_PATH = Path("config") / "orca.json"
STALE_AFTER_HOURS = 24
_BACKUP_GLOB = "profile-state.db.backup.*.db"

type Visibility = Literal["show", "hide", "inherit"]


# ---------------------------------------------------------------- policy


@dataclass(slots=True, frozen=True)
class RepoPolicy:
    setup: str | None = None
    external_worktree_visibility: Visibility | None = None


@dataclass(slots=True, frozen=True)
class OrcaPolicy:
    """What `config/orca.json` declares. Agents and repos it leaves out are not checked."""

    agent_args: dict[str, str] = field(default_factory=dict[str, str])
    workspace_dir: str | None = None
    repos: dict[str, RepoPolicy] = field(default_factory=dict[str, RepoPolicy])


def load_policy(path: Path) -> OrcaPolicy:
    """Decode `config/orca.json`; a malformed file raises ``ValueError``."""
    return decode_json(OrcaPolicy, path.read_text(encoding="utf-8"))


# ---------------------------------------------------------------- Orca state


@dataclass(slots=True, frozen=True)
class OrcaSettings:
    agent_default_args: Annotated[dict[str, str] | None, Field(alias="agentDefaultArgs")] = None
    workspace_dir: Annotated[str | None, Field(alias="workspaceDir")] = None


@dataclass(slots=True, frozen=True)
class _Scripts:
    setup: str = ""


@dataclass(slots=True, frozen=True)
class _HookSettings:
    scripts: Lenient[_Scripts] = None


@dataclass(slots=True, frozen=True)
class OrcaRepo:
    path: str
    display_name: Annotated[str, Field(alias="displayName")] = ""
    hook_settings: Annotated[_HookSettings | None, Field(alias="hookSettings")] = None
    external_worktree_visibility: Annotated[str | None, Field(alias="externalWorktreeVisibility")] = None

    @property
    def setup(self) -> str:
        scripts = self.hook_settings.scripts if self.hook_settings else None
        return scripts.setup if scripts else ""


@dataclass(slots=True, frozen=True)
class _RepoList:
    repos: tuple[OrcaRepo, ...] = ()


@dataclass(slots=True, frozen=True)
class _RepoListReply:
    result: _RepoList | None = None


@dataclass(slots=True, frozen=True)
class SettingsCopy:
    source: Path
    saved: datetime
    settings: OrcaSettings


@dataclass(slots=True, frozen=True)
class OrcaSnapshot:
    """Orca as last saved. ``None`` fields mean that half could not be read."""

    settings: SettingsCopy | None
    repos: tuple[OrcaRepo, ...] | None


def orca_profile_dir() -> Path:
    """Orca's local profile folder; ``ORCA_PROFILE_DIR`` overrides it."""
    configured = os.environ.get("ORCA_PROFILE_DIR")
    if configured:
        return Path(configured).expanduser()
    if sys.platform == "darwin":
        base = Path.home() / "Library" / "Application Support"
    elif sys.platform == "win32":
        base = Path(os.environ.get("APPDATA") or Path.home() / "AppData" / "Roaming")
    else:
        base = Path(os.environ.get("XDG_CONFIG_HOME") or Path.home() / ".config")
    return base / "orca" / "profiles" / "local-default"


def newest_backup(profile_dir: Path) -> Path | None:
    backups = [path for path in profile_dir.glob(_BACKUP_GLOB) if path.is_file()]
    return max(backups, key=_mtime) if backups else None


def _mtime(path: Path) -> float:
    return path.stat().st_mtime


def read_settings(db_path: Path) -> OrcaSettings | None:
    """The ``settings`` document of a profile-state database copy, or None when absent or unreadable."""
    try:
        with closing(sqlite3.connect(f"file:{db_path.as_posix()}?mode=ro&immutable=1", uri=True)) as db:
            rows = db.execute("select payload from profile_state_documents where domain = 'settings'")
            payloads = decode(list[list[str]], rows.fetchall())
    except (sqlite3.Error, ValueError):
        return None
    return try_decode_json(OrcaSettings, payloads[0][0]) if payloads and payloads[0] else None


def read_settings_copy(profile_dir: Path) -> SettingsCopy | None:
    backup = newest_backup(profile_dir)
    if backup is None:
        return None
    settings = read_settings(backup)
    if settings is None:
        return None
    saved = datetime.fromtimestamp(backup.stat().st_mtime, tz=UTC)
    return SettingsCopy(source=backup, saved=saved, settings=settings)


type CommandRunner = Callable[[list[str]], str | None]


def run_orca(args: list[str]) -> str | None:
    """Stdout of ``orca <args>``, or None when the CLI is missing or fails."""
    flags = subprocess.CREATE_NO_WINDOW if sys.platform == "win32" else 0
    try:
        res = subprocess.run(
            ["orca", *args], capture_output=True, text=True, encoding="utf-8", check=False, creationflags=flags
        )
    except OSError:
        return None
    return res.stdout if res.returncode == 0 else None


def live_repos(run: CommandRunner = run_orca) -> tuple[OrcaRepo, ...] | None:
    out = run(["repo", "list", "--json"])
    reply = try_decode_json(_RepoListReply, out) if out else None
    return reply.result.repos if reply and reply.result else None


def take_snapshot(profile_dir: Path | None = None, run: CommandRunner = run_orca) -> OrcaSnapshot:
    return OrcaSnapshot(settings=read_settings_copy(profile_dir or orca_profile_dir()), repos=live_repos(run))


# ---------------------------------------------------------------- diagnosis


@dataclass(slots=True, frozen=True)
class OrcaFinding:
    subject: str
    check: str
    status: Status
    detail: str
    fix: str = ""


def diagnose(
    policy: OrcaPolicy,
    snapshot: OrcaSnapshot,
    *,
    estate_root: Path,
    managed_projects: tuple[str, ...] = (),
    now: datetime | None = None,
) -> list[OrcaFinding]:
    """Every difference between the policy and Orca, plus local managed projects Orca has not registered."""
    findings = _settings_findings(policy, snapshot.settings, now or datetime.now(tz=UTC))
    findings += _repo_findings(policy, snapshot.repos, estate_root, managed_projects)
    return findings


def _settings_findings(policy: OrcaPolicy, copy: SettingsCopy | None, now: datetime) -> list[OrcaFinding]:
    if copy is None:
        return [
            OrcaFinding(
                "settings",
                "source",
                Status.SKIP,
                f"no readable {_BACKUP_GLOB} in {orca_profile_dir().as_posix()}",
                "start Orca once so it writes a settings backup",
            )
        ]
    age_hours = (now - copy.saved).total_seconds() / 3600
    findings = [
        OrcaFinding(
            "settings",
            "source",
            Status.WARN if age_hours > STALE_AFTER_HOURS else Status.OK,
            f"{copy.source.name}, saved {age_hours:.1f}h ago",
            "Orca writes these backups as it saves; recent Settings changes may not show yet"
            if age_hours > STALE_AFTER_HOURS
            else "",
        )
    ]
    actual_args = copy.settings.agent_default_args or {}
    for agent, want in sorted(policy.agent_args.items()):
        have = actual_args.get(agent, "")
        findings.append(_agent_args_finding(agent, want, have))
    if policy.workspace_dir is not None:
        want_dir = Path(policy.workspace_dir).expanduser()
        have_dir = Path(copy.settings.workspace_dir).expanduser() if copy.settings.workspace_dir else None
        ok = have_dir == want_dir
        findings.append(
            OrcaFinding(
                "settings",
                "workspace dir",
                Status.OK if ok else Status.FAIL,
                (have_dir.as_posix() if have_dir else "unset") + ("" if ok else f", want {want_dir.as_posix()}"),
                "" if ok else f"Orca Settings: set the workspace folder to {want_dir.as_posix()}",
            )
        )
    return findings


def _agent_args_finding(agent: str, want: str, have: str) -> OrcaFinding:
    if have.strip() == want.strip():
        return OrcaFinding(f"agent {agent}", "default args", Status.OK, have or "(none)")
    fix = (
        f'Orca Settings, agent {agent}: set default arguments to "{want}"'
        if want
        else f"Orca Settings, agent {agent}: clear the default arguments"
    )
    return OrcaFinding(f"agent {agent}", "default args", Status.FAIL, f'"{have}", want "{want}"', fix)


def _repo_findings(
    policy: OrcaPolicy,
    repos: tuple[OrcaRepo, ...] | None,
    estate_root: Path,
    managed_projects: tuple[str, ...],
) -> list[OrcaFinding]:
    if repos is None:
        return [OrcaFinding("repos", "source", Status.SKIP, "`orca repo list --json` failed", "run `orca open`")]
    by_name = {repo.display_name: repo for repo in repos}
    findings: list[OrcaFinding] = []
    for name, want in sorted(policy.repos.items()):
        repo = by_name.get(name)
        if repo is None:
            findings.append(
                OrcaFinding(
                    f"repo {name}",
                    "registered",
                    Status.FAIL,
                    "named in config/orca.json but not registered in Orca",
                    f"orca repo add --path {(estate_root / name).as_posix()}",
                )
            )
            continue
        findings += _repo_policy_findings(name, repo, want)
    registered = {Path(repo.path) for repo in repos}
    for name in managed_projects:
        path = estate_root / name
        if (path / ".git").exists() and path not in registered:
            findings.append(
                OrcaFinding(
                    f"repo {name}",
                    "registered",
                    Status.WARN,
                    "managed project cloned locally but not registered in Orca",
                    f"orca repo add --path {path.as_posix()}",
                )
            )
    return findings


def _repo_policy_findings(name: str, repo: OrcaRepo, want: RepoPolicy) -> list[OrcaFinding]:
    findings: list[OrcaFinding] = []
    if want.setup is not None:
        ok = repo.setup.strip() == want.setup.strip()
        findings.append(
            OrcaFinding(
                f"repo {name}",
                "setup script",
                Status.OK if ok else Status.FAIL,
                f'"{repo.setup}"' + ("" if ok else f', want "{want.setup}"'),
                "" if ok else f'Orca repo settings for {name}: set the setup script to "{want.setup}"',
            )
        )
    if want.external_worktree_visibility is not None:
        have = repo.external_worktree_visibility or "inherit"
        ok = have == want.external_worktree_visibility
        findings.append(
            OrcaFinding(
                f"repo {name}",
                "external worktrees",
                Status.OK if ok else Status.FAIL,
                have + ("" if ok else f", want {want.external_worktree_visibility}"),
                ""
                if ok
                else f"orca repo set --repo path:{Path(repo.path).as_posix()} "
                f"--external-worktree-visibility {want.external_worktree_visibility}",
            )
        )
    return findings
