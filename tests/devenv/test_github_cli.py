"""Tests for the gh token scope policy step."""

import json
import subprocess
from typing import Any

import pytest

from shared_utilities.devenv.steps import github_cli
from shared_utilities.devenv.steps.github_cli import (
    GhScopePolicy,
    ScopeEntry,
    evaluate_scopes,
    expand_scopes,
    get_token_scopes,
    load_scope_policy,
    login_command,
    refresh_command,
)


def _policy() -> GhScopePolicy:
    return GhScopePolicy(
        required=[ScopeEntry(scope=s, rationale="r") for s in ("repo", "admin:org", "read:packages")],
        disallowed=[ScopeEntry(scope="delete_repo", rationale="r")],
    )


@pytest.mark.ci
def test_bundled_policy_loads_with_unique_scopes():
    policy = load_scope_policy()
    scopes = [e.scope for e in policy.required + policy.disallowed]
    assert len(scopes) == len(set(scopes))
    assert "repo" in scopes


@pytest.mark.ci
def test_expand_scopes_is_transitive():
    assert {"write:org", "read:org"} <= expand_scopes({"admin:org"})


@pytest.mark.ci
def test_compliant_when_parent_scope_covers_required():
    policy = _policy()
    policy.required.append(ScopeEntry(scope="read:org", rationale="r"))
    report = evaluate_scopes(policy, frozenset({"repo", "admin:org", "write:packages"}))
    assert report.compliant
    assert report.undeclared == ("write:packages",)
    assert refresh_command(policy, report) is None


@pytest.mark.ci
def test_refresh_adds_missing_and_removes_disallowed():
    policy = _policy()
    report = evaluate_scopes(policy, frozenset({"repo", "delete_repo", "gist"}))
    assert report.missing == ("admin:org", "read:packages")
    assert report.disallowed == ("delete_repo",)
    assert report.undeclared == ("gist",)
    assert refresh_command(policy, report) == [
        "gh",
        "auth",
        "refresh",
        "--hostname",
        "github.com",
        "--scopes",
        "admin:org,read:packages",
        "--remove-scopes",
        "delete_repo",
    ]


@pytest.mark.ci
def test_login_command_requests_every_required_scope():
    assert login_command(_policy())[-1] == "repo,admin:org,read:packages"


def _fake_run(payload: dict[str, Any]):
    def run(cmd: list[str], **_: Any) -> subprocess.CompletedProcess[str]:
        return subprocess.CompletedProcess(cmd, 0, stdout=json.dumps(payload), stderr="")

    return run


@pytest.mark.ci
def test_get_token_scopes_reads_active_account(monkeypatch: pytest.MonkeyPatch):
    payload = {
        "hosts": {
            "github.com": [
                {"state": "success", "active": False, "scopes": "repo"},
                {"state": "success", "active": True, "scopes": "repo, gist, workflow"},
            ]
        }
    }
    monkeypatch.setattr(github_cli.shutil, "which", lambda _: "gh")
    monkeypatch.setattr(github_cli.subprocess, "run", _fake_run(payload))
    assert get_token_scopes("github.com") == frozenset({"repo", "gist", "workflow"})


@pytest.mark.ci
def test_get_token_scopes_none_when_logged_out(monkeypatch: pytest.MonkeyPatch):
    monkeypatch.setattr(github_cli.shutil, "which", lambda _: "gh")
    monkeypatch.setattr(github_cli.subprocess, "run", _fake_run({"hosts": {}}))
    assert get_token_scopes("github.com") is None
