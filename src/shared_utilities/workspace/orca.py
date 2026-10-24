"""`workspace orca doctor` and `workspace orca sync`: audit and manage Orca per repo.

Orca keeps its settings in a SQLite document store that it holds open and rewrites while it
runs. For diagnosis, settings come from the newest `profile-state.db.backup.*.db` that Orca
writes beside it. Live repos come from `orca repo list --json`.

For mutations, see `shared_utilities.workspace.orca_rpc`.
"""

from __future__ import annotations

import os
import sqlite3
import sys
from contextlib import closing
from dataclasses import dataclass, field
from datetime import UTC, datetime
from pathlib import Path
from typing import Annotated

from pydantic import Field

from shared_utilities.typed_json import Lenient, decode, decode_json, try_decode_json
from shared_utilities.workspace.orca_rpc import (
    CommandRunner,
    OrcaRuntimeMetadata,
    RepoRpcUpdates,
    RepoUpdateParams,
    RpcCaller,
    RpcRequest,
    Visibility,
    build_repo_icon_payload,
    read_orca_runtime_metadata,
    run_orca,
    send_orca_rpc,
    update_repo,
)
from shared_utilities.workspace.packages import Status

__all__ = [
    "CONFIG_RELATIVE_PATH",
    "CommandRunner",
    "OrcaFinding",
    "OrcaPolicy",
    "OrcaRepo",
    "OrcaRepoIcon",
    "OrcaRuntimeMetadata",
    "OrcaSettings",
    "OrcaSnapshot",
    "RepoPolicy",
    "RepoRpcUpdates",
    "RepoUpdateParams",
    "RpcCaller",
    "RpcRequest",
    "SettingsCopy",
    "SyncAction",
    "Visibility",
    "build_repo_icon_payload",
    "diagnose",
    "icon_matches",
    "live_repos",
    "load_policy",
    "newest_backup",
    "orca_profile_dir",
    "read_orca_runtime_metadata",
    "read_settings",
    "read_settings_copy",
    "run_orca",
    "send_orca_rpc",
    "sync_repos",
    "take_snapshot",
    "update_repo",
]

CONFIG_RELATIVE_PATH = Path("config") / "orca.json"
STALE_AFTER_HOURS = 24
_BACKUP_GLOB = "profile-state.db.backup.*.db"


# ---------------------------------------------------------------- policy


@dataclass(slots=True, frozen=True)
class RepoPolicy:
    path: str | None = None
    setup: str | None = None
    archive: str | None = None
    external_worktree_visibility: Visibility | None = None
    base_ref: str | None = None
    color: str | None = None
    icon: str | None = None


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
    archive: str = ""


@dataclass(slots=True, frozen=True)
class _HookSettings:
    scripts: Lenient[_Scripts] = None


@dataclass(slots=True, frozen=True)
class OrcaRepoIcon:
    type: str = ""
    name: str = ""
    emoji: str = ""
    src: str = ""
    source: str = ""
    label: str = ""


@dataclass(slots=True, frozen=True)
class OrcaRepo:
    path: str
    display_name: Annotated[str, Field(alias="displayName")] = ""
    hook_settings: Annotated[_HookSettings | None, Field(alias="hookSettings")] = None
    external_worktree_visibility: Annotated[str | None, Field(alias="externalWorktreeVisibility")] = None
    worktree_base_ref: Annotated[str | None, Field(alias="worktreeBaseRef")] = None
    badge_color: Annotated[str | None, Field(alias="badgeColor")] = None
    repo_icon: Annotated[OrcaRepoIcon | None, Field(alias="repoIcon")] = None

    @property
    def setup(self) -> str:
        scripts = self.hook_settings.scripts if self.hook_settings else None
        return scripts.setup if scripts else ""

    @property
    def archive(self) -> str:
        scripts = self.hook_settings.scripts if self.hook_settings else None
        return scripts.archive if scripts else ""

    @property
    def base_ref(self) -> str:
        return self.worktree_base_ref or ""

    @property
    def color(self) -> str:
        return self.badge_color or ""

    @property
    def icon_identifier(self) -> str:
        if not self.repo_icon:
            return ""
        if self.repo_icon.type == "lucide":
            return self.repo_icon.name
        if self.repo_icon.type == "emoji":
            return self.repo_icon.emoji
        if self.repo_icon.type == "image":
            return self.repo_icon.src
        return ""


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


def live_repos(run: CommandRunner = run_orca) -> tuple[OrcaRepo, ...] | None:
    out = run(["repo", "list", "--json"])
    reply = try_decode_json(_RepoListReply, out) if out else None
    return reply.result.repos if reply and reply.result else None


def take_snapshot(profile_dir: Path | None = None, run: CommandRunner = run_orca) -> OrcaSnapshot:
    return OrcaSnapshot(settings=read_settings_copy(profile_dir or orca_profile_dir()), repos=live_repos(run))


# ---------------------------------------------------------------- icon helper


def icon_matches(want: str, repo: OrcaRepo) -> bool:
    if repo.repo_icon is None:
        return False
    want_payload = build_repo_icon_payload(want)
    if want_payload.type != repo.repo_icon.type:
        return False
    if want_payload.type == "lucide":
        return want_payload.name == repo.repo_icon.name
    if want_payload.type == "emoji":
        return want_payload.emoji == repo.repo_icon.emoji
    if want_payload.type == "image":
        return want_payload.src == repo.repo_icon.src
    return False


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
            resolved_path = Path(want.path).expanduser() if want.path else estate_root / name
            findings.append(
                OrcaFinding(
                    f"repo {name}",
                    "registered",
                    Status.FAIL,
                    "named in config/orca.json but not registered in Orca",
                    f"orca repo add --path {resolved_path.as_posix()}",
                )
            )
            continue
        findings += _repo_policy_findings(name, repo, want)
    registered = {Path(repo.path) for repo in repos}
    for name in managed_projects:
        path = estate_root / name
        if (path / ".git").exists() and path not in registered and name not in policy.repos:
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
                "" if ok else f'run `workspace orca sync --apply` or set setup script to "{want.setup}"',
            )
        )
    if want.archive is not None:
        ok = repo.archive.strip() == want.archive.strip()
        findings.append(
            OrcaFinding(
                f"repo {name}",
                "archive script",
                Status.OK if ok else Status.FAIL,
                f'"{repo.archive}"' + ("" if ok else f', want "{want.archive}"'),
                "" if ok else f'run `workspace orca sync --apply` or set archive script to "{want.archive}"',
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
    if want.base_ref is not None:
        ok = repo.base_ref == want.base_ref
        findings.append(
            OrcaFinding(
                f"repo {name}",
                "base ref",
                Status.OK if ok else Status.FAIL,
                (repo.base_ref or "(none)") + ("" if ok else f", want {want.base_ref}"),
                "" if ok else f"orca repo set-base-ref --repo path:{Path(repo.path).as_posix()} --ref {want.base_ref}",
            )
        )
    if want.color is not None:
        ok = repo.color.lower() == want.color.lower()
        findings.append(
            OrcaFinding(
                f"repo {name}",
                "badge color",
                Status.OK if ok else Status.FAIL,
                (repo.color or "(none)") + ("" if ok else f", want {want.color}"),
                "" if ok else f"run `workspace orca sync --apply` to set badge color to {want.color}",
            )
        )
    if want.icon is not None:
        ok = icon_matches(want.icon, repo)
        summary = repo.icon_identifier or "(none)"
        findings.append(
            OrcaFinding(
                f"repo {name}",
                "icon",
                Status.OK if ok else Status.FAIL,
                summary + ("" if ok else f", want {want.icon}"),
                "" if ok else f"run `workspace orca sync --apply` to set repo icon to {want.icon}",
            )
        )
    return findings


# ---------------------------------------------------------------- sync


@dataclass(slots=True, frozen=True)
class SyncAction:
    repo: str
    action: str  # "register", "update", "skip", "error"
    field: str
    old_value: str
    new_value: str
    applied: bool
    detail: str = ""


@dataclass(slots=True, frozen=True)
class _FieldDiff:
    field: str
    old_value: str
    new_value: str


def sync_repos(
    policy: OrcaPolicy,
    snapshot: OrcaSnapshot,
    *,
    estate_root: Path,
    apply: bool = False,
    target_repo: str | None = None,
    run: CommandRunner = run_orca,
    rpc: RpcCaller | None = None,
) -> list[SyncAction]:
    """Calculate and optionally apply sync actions to bring Orca into alignment with policy."""
    if snapshot.repos is None:
        return [
            SyncAction(
                repo="all",
                action="error",
                field="repos",
                old_value="",
                new_value="",
                applied=False,
                detail="Orca repos could not be listed (run `orca open` first)",
            )
        ]

    by_name = {repo.display_name: repo for repo in snapshot.repos}
    actions: list[SyncAction] = []
    meta = read_orca_runtime_metadata()
    auth_token = meta.auth_token if meta else ""

    for name, want in sorted(policy.repos.items()):
        if target_repo is not None and name != target_repo:
            continue

        repo = by_name.get(name)
        resolved_path = Path(want.path).expanduser() if want.path else estate_root / name

        if repo is None:
            if not resolved_path.exists():
                actions.append(
                    SyncAction(
                        repo=name,
                        action="error",
                        field="registered",
                        old_value="unregistered",
                        new_value=resolved_path.as_posix(),
                        applied=False,
                        detail=f"path {resolved_path.as_posix()} does not exist on disk",
                    )
                )
                continue

            if apply:
                out = run(["repo", "add", "--path", resolved_path.as_posix()])
                if out is not None:
                    actions.append(
                        SyncAction(
                            repo=name,
                            action="register",
                            field="registered",
                            old_value="unregistered",
                            new_value="registered",
                            applied=True,
                            detail=f"added {resolved_path.as_posix()}",
                        )
                    )
                    update_repo(
                        resolved_path.as_posix(),
                        setup=want.setup,
                        archive=want.archive,
                        visibility=want.external_worktree_visibility,
                        base_ref=want.base_ref,
                        color=want.color,
                        icon=want.icon,
                        auth_token=auth_token,
                        rpc=rpc,
                        run=run,
                    )
                else:
                    actions.append(
                        SyncAction(
                            repo=name,
                            action="error",
                            field="registered",
                            old_value="unregistered",
                            new_value=resolved_path.as_posix(),
                            applied=False,
                            detail="`orca repo add` failed",
                        )
                    )
            else:
                actions.append(
                    SyncAction(
                        repo=name,
                        action="register",
                        field="registered",
                        old_value="unregistered",
                        new_value="registered",
                        applied=False,
                        detail=f"would add {resolved_path.as_posix()}",
                    )
                )
            continue

        # Existing repo: compare and update fields
        diffs: list[_FieldDiff] = []
        if want.setup is not None and repo.setup.strip() != want.setup.strip():
            diffs.append(_FieldDiff("setup script", repo.setup, want.setup))
        if want.archive is not None and repo.archive.strip() != want.archive.strip():
            diffs.append(_FieldDiff("archive script", repo.archive, want.archive))
        if (
            want.external_worktree_visibility is not None
            and (repo.external_worktree_visibility or "inherit") != want.external_worktree_visibility
        ):
            diffs.append(
                _FieldDiff(
                    "external worktrees",
                    repo.external_worktree_visibility or "inherit",
                    want.external_worktree_visibility,
                )
            )
        if want.base_ref is not None and repo.base_ref != want.base_ref:
            diffs.append(_FieldDiff("base ref", repo.base_ref or "(none)", want.base_ref))
        if want.color is not None and repo.color.lower() != want.color.lower():
            diffs.append(_FieldDiff("badge color", repo.color or "(none)", want.color))
        if want.icon is not None and not icon_matches(want.icon, repo):
            diffs.append(_FieldDiff("icon", repo.icon_identifier or "(none)", want.icon))

        if not diffs:
            continue

        if apply:
            success = update_repo(
                repo.path,
                setup=want.setup,
                archive=want.archive,
                visibility=want.external_worktree_visibility,
                base_ref=want.base_ref,
                color=want.color,
                icon=want.icon,
                auth_token=auth_token,
                rpc=rpc,
                run=run,
            )
            for diff in diffs:
                actions.append(
                    SyncAction(
                        repo=name,
                        action="update" if success else "error",
                        field=diff.field,
                        old_value=diff.old_value,
                        new_value=diff.new_value,
                        applied=success,
                        detail="" if success else "update failed",
                    )
                )
        else:
            for diff in diffs:
                actions.append(
                    SyncAction(
                        repo=name,
                        action="update",
                        field=diff.field,
                        old_value=diff.old_value,
                        new_value=diff.new_value,
                        applied=False,
                        detail=f"would update to {diff.new_value}",
                    )
                )

    return actions
