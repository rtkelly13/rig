"""Tests for `workspace orca doctor`: Orca install vs config/orca.json."""

from __future__ import annotations

import json
import os
import pathlib
import sqlite3
from contextlib import closing
from datetime import UTC, datetime, timedelta

import pytest
from typer.testing import CliRunner

from shared_utilities.typed_json import decode_json
from shared_utilities.workspace import orca_cli
from shared_utilities.workspace.cli import app
from shared_utilities.workspace.orca import (
    OrcaPolicy,
    OrcaRepo,
    OrcaSettings,
    OrcaSnapshot,
    RepoPolicy,
    SettingsCopy,
    diagnose,
    live_repos,
    load_policy,
    newest_backup,
    read_settings,
    read_settings_copy,
)
from shared_utilities.workspace.packages import Status

pytestmark = pytest.mark.ci

NOW = datetime(2026, 10, 24, 12, 0, tzinfo=UTC)
REPO_ROOT = pathlib.Path(__file__).resolve().parents[1]


def _write_profile_db(path: pathlib.Path, settings: str) -> None:
    with closing(sqlite3.connect(path)) as db:
        db.execute("create table profile_state_documents (domain text primary key, payload text)")
        db.execute("insert into profile_state_documents values ('settings', ?)", (settings,))
        db.commit()


def _settings_copy(
    args: dict[str, str], workspace_dir: str = "~/orca/workspaces", age_hours: float = 1
) -> SettingsCopy:
    return SettingsCopy(
        source=pathlib.Path("profile-state.db.backup.1.db"),
        saved=NOW - timedelta(hours=age_hours),
        settings=OrcaSettings(agent_default_args=args, workspace_dir=workspace_dir),
    )


def _repo(name: str, path: str, setup: str = "", visibility: str = "hide") -> OrcaRepo:
    return decode_repo(
        {
            "path": path,
            "displayName": name,
            "hookSettings": {"scripts": {"setup": setup, "archive": ""}},
            "externalWorktreeVisibility": visibility,
        }
    )


def decode_repo(raw: dict[str, str | dict[str, dict[str, str]]]) -> OrcaRepo:
    """One repo as `orca repo list --json` returns it."""
    repos = live_repos(lambda _args: json.dumps({"ok": True, "result": {"repos": [raw]}}))
    assert repos is not None
    return repos[0]


def test_checked_in_policy_decodes() -> None:
    policy = load_policy(REPO_ROOT / "config" / "orca.json")
    assert policy.agent_args["claude"] == ""
    assert policy.agent_args["opencode"] == "--auto"
    assert policy.repos["design-system"].external_worktree_visibility == "show"


def test_read_settings_from_backup(tmp_path: pathlib.Path) -> None:
    db = tmp_path / "profile-state.db.backup.1.db"
    _write_profile_db(db, json.dumps({"agentDefaultArgs": {"claude": "--x"}, "workspaceDir": "/w", "other": 1}))
    settings = read_settings(db)
    assert settings == OrcaSettings(agent_default_args={"claude": "--x"}, workspace_dir="/w")


def test_read_settings_unreadable_is_none(tmp_path: pathlib.Path) -> None:
    junk = tmp_path / "profile-state.db.backup.1.db"
    junk.write_text("not sqlite", encoding="utf-8")
    assert read_settings(junk) is None
    assert read_settings_copy(tmp_path) is None


def test_newest_backup_ignores_live_db(tmp_path: pathlib.Path) -> None:
    (tmp_path / "profile-state.db").write_text("live", encoding="utf-8")
    older = tmp_path / "profile-state.db.backup.1.db"
    newer = tmp_path / "profile-state.db.backup.2.db"
    for path, mtime in ((older, 1_000), (newer, 2_000)):
        path.write_text("", encoding="utf-8")
        os.utime(path, (mtime, mtime))
    assert newest_backup(tmp_path) == newer
    assert newest_backup(tmp_path / "missing") is None


def test_live_repos_reads_setup_and_visibility() -> None:
    repo = _repo("rig", "/code/rig", setup="pnpm install", visibility="show")
    assert repo.setup == "pnpm install"
    assert repo.external_worktree_visibility == "show"


def test_live_repos_cli_failure_is_none() -> None:
    assert live_repos(lambda _args: None) is None
    assert live_repos(lambda _args: "not json") is None


def test_agent_args_mismatch_fails_with_fix() -> None:
    policy = OrcaPolicy(agent_args={"claude": "", "opencode": "--auto", "antigravity": "--skip"})
    snapshot = OrcaSnapshot(
        settings=_settings_copy({"claude": "--dangerously-skip-permissions", "antigravity": "--skip"}), repos=()
    )
    findings = diagnose(policy, snapshot, estate_root=pathlib.Path("/code"), now=NOW)
    by_subject = {f.subject: f for f in findings if f.check == "default args"}
    assert by_subject["agent claude"].status is Status.FAIL
    assert "clear the default arguments" in by_subject["agent claude"].fix
    assert by_subject["agent opencode"].status is Status.FAIL
    assert '"--auto"' in by_subject["agent opencode"].fix
    assert by_subject["agent antigravity"].status is Status.OK


def test_stale_backup_warns() -> None:
    snapshot = OrcaSnapshot(settings=_settings_copy({}, age_hours=48), repos=())
    findings = diagnose(OrcaPolicy(), snapshot, estate_root=pathlib.Path("/code"), now=NOW)
    assert [f.status for f in findings if f.check == "source"] == [Status.WARN]


def test_missing_sources_skip() -> None:
    findings = diagnose(OrcaPolicy(), OrcaSnapshot(settings=None, repos=None), estate_root=pathlib.Path("/c"), now=NOW)
    assert [f.status for f in findings] == [Status.SKIP, Status.SKIP]


def test_workspace_dir_expands_home() -> None:
    policy = OrcaPolicy(workspace_dir="~/orca/workspaces")
    home_dir = (pathlib.Path.home() / "orca" / "workspaces").as_posix()
    ok = diagnose(policy, OrcaSnapshot(_settings_copy({}, workspace_dir=home_dir), ()), estate_root=pathlib.Path("/c"))
    bad = diagnose(
        policy, OrcaSnapshot(_settings_copy({}, workspace_dir="/elsewhere"), ()), estate_root=pathlib.Path("/c")
    )
    assert [f.status for f in ok if f.check == "workspace dir"] == [Status.OK]
    assert [f.status for f in bad if f.check == "workspace dir"] == [Status.FAIL]


def test_repo_policy_checks_setup_and_visibility() -> None:
    policy = OrcaPolicy(
        repos={
            "rig": RepoPolicy(setup="uv sync && pnpm install"),
            "design-system": RepoPolicy(external_worktree_visibility="show"),
            "absent": RepoPolicy(setup="x"),
        }
    )
    repos = (_repo("rig", "/code/rig", setup="pnpm install"), _repo("design-system", "/code/design-system"))
    findings = diagnose(policy, OrcaSnapshot(settings=None, repos=repos), estate_root=pathlib.Path("/code"), now=NOW)
    by_key = {(f.subject, f.check): f for f in findings}
    assert by_key["repo rig", "setup script"].status is Status.FAIL
    visibility = by_key["repo design-system", "external worktrees"]
    assert visibility.status is Status.FAIL
    assert visibility.fix == "orca repo set --repo path:/code/design-system --external-worktree-visibility show"
    assert by_key["repo absent", "registered"].status is Status.FAIL


def test_unregistered_managed_project_warns(tmp_path: pathlib.Path) -> None:
    (tmp_path / "blog" / ".git").mkdir(parents=True)
    (tmp_path / "rig" / ".git").mkdir(parents=True)
    repos = (_repo("rig", str(tmp_path / "rig")),)
    findings = diagnose(
        OrcaPolicy(),
        OrcaSnapshot(settings=None, repos=repos),
        estate_root=tmp_path,
        managed_projects=("blog", "rig", "not-cloned"),
        now=NOW,
    )
    warned = [f.subject for f in findings if f.status is Status.WARN]
    assert warned == ["repo blog"]


def test_doctor_cli_exits_non_zero_on_failure(tmp_path: pathlib.Path, monkeypatch: pytest.MonkeyPatch) -> None:
    config = tmp_path / "orca.json"
    config.write_text(json.dumps({"agent_args": {"claude": ""}}), encoding="utf-8")
    snapshot = OrcaSnapshot(settings=_settings_copy({"claude": "--dangerously-skip-permissions"}), repos=())
    monkeypatch.setattr(orca_cli, "take_snapshot", lambda: snapshot)
    result = CliRunner().invoke(app, ["orca", "doctor", "--config", str(config), "--json"])
    assert result.exit_code == 1
    rows = decode_json(list[dict[str, str]], result.stdout)
    assert ("agent claude", "fail") in {(row["subject"], row["status"]) for row in rows}
