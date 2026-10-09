"""Tests for repository owner and organization governance enforcement."""

from __future__ import annotations

import pathlib
from unittest.mock import patch

import pytest
from typer.testing import CliRunner

from shared_utilities.repo_governance.align_repo_conventions import (
    app,
    inspect_repo_owner,
)
from shared_utilities.repo_governance.policy_config import PolicyConfig
from shared_utilities.workspace.engine import audit_estate, normalize_git_url
from shared_utilities.workspace.models import EstateItemKind, ManagedRepoSpec

runner = CliRunner()


@pytest.fixture
def mock_policy() -> PolicyConfig:
    return PolicyConfig.parse(
        {
            "defaults": {
                "expected_owner": "rtkelly13",
                "allowed_owners": ["rtkelly13", "rtkelly-labs"],
            },
            "profiles": {
                "rtkelly_labs": {
                    "expected_owner": "rtkelly-labs",
                    "allowed_owners": ["rtkelly-labs"],
                    "repos": [".github", "experimental-tool"],
                },
                "community": {
                    "expected_owner": None,
                    "allowed_owners": ["rtkelly13", "rtkelly-labs", "Resultful"],
                    "repos": ["collab-repo"],
                },
            },
            "repo_overrides": {
                "Resultful": {
                    "expected_owner": "Resultful",
                    "allowed_owners": ["Resultful"],
                }
            },
        }
    )


@pytest.mark.ci
def test_inspect_repo_owner_aligned(mock_policy: PolicyConfig):
    res = inspect_repo_owner(repo_name="rtkelly13/blog", config=mock_policy)
    assert res["is_aligned"] is True
    assert res["status"] == "ALIGNED"
    assert res["actual_owner"] == "rtkelly13"
    assert res["expected_owner"] == "rtkelly13"


@pytest.mark.ci
def test_inspect_repo_owner_case_insensitive(mock_policy: PolicyConfig):
    res = inspect_repo_owner(repo_name="RTKELLY13/blog", config=mock_policy)
    assert res["is_aligned"] is True
    assert res["status"] == "ALIGNED"
    assert res["actual_owner"] == "RTKELLY13"


@pytest.mark.ci
def test_inspect_repo_owner_org_profile_aligned(mock_policy: PolicyConfig):
    res = inspect_repo_owner(repo_name="rtkelly-labs/.github", config=mock_policy)
    assert res["is_aligned"] is True
    assert res["status"] == "ALIGNED"
    assert res["actual_owner"] == "rtkelly-labs"
    assert res["expected_owner"] == "rtkelly-labs"


@pytest.mark.ci
def test_inspect_repo_owner_wrong_owner_fails(mock_policy: PolicyConfig):
    # .github is configured to expect rtkelly-labs, but is under rtkelly13
    res = inspect_repo_owner(repo_name="rtkelly13/.github", config=mock_policy)
    assert res["is_aligned"] is False
    assert res["status"] == "WRONG_OWNER"
    assert "Expected owner 'rtkelly-labs'" in res["message"]


@pytest.mark.ci
def test_inspect_repo_owner_unauthorized_owner_fails(mock_policy: PolicyConfig):
    # collab-repo has expected_owner=None, and allowed_owners=["rtkelly13", "rtkelly-labs", "Resultful"]
    res = inspect_repo_owner(repo_name="rogue-user/collab-repo", config=mock_policy)
    assert res["is_aligned"] is False
    assert res["status"] == "UNAUTHORIZED_OWNER"
    assert "not in allowed owners" in res["message"]


@pytest.mark.ci
def test_inspect_repo_owner_repo_override(mock_policy: PolicyConfig):
    res = inspect_repo_owner(repo_name="Resultful/Resultful", config=mock_policy)
    assert res["is_aligned"] is True
    assert res["status"] == "ALIGNED"
    assert res["expected_owner"] == "Resultful"

    # If Resultful was under rtkelly13, override expected_owner should flag it
    res_wrong = inspect_repo_owner(repo_name="rtkelly13/Resultful", config=mock_policy)
    assert res_wrong["is_aligned"] is False
    assert res_wrong["status"] == "WRONG_OWNER"


@pytest.mark.ci
def test_inspect_repo_owner_unknown_owner(mock_policy: PolicyConfig):
    res = inspect_repo_owner(repo_name="invalid-no-slash", config=mock_policy)
    assert res["is_aligned"] is False
    assert res["status"] == "UNKNOWN_OWNER"


@pytest.mark.ci
def test_audit_fails_on_owner_drift(tmp_path: pathlib.Path, mock_policy: PolicyConfig):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.resolve_target_directories",
            return_value=[tmp_path],
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_repo_exists",
            return_value={"exists": True, "repo_name": "wrong-org/blog", "status": "EXISTS"},
        ),
        patch("shared_utilities.repo_governance.align_repo_conventions.load_policy_config", return_value=mock_policy),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_repo_settings",
            return_value={"is_aligned": True},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_branch_protection",
            return_value={"is_aligned": True},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_npmrc",
            return_value={"status": "CONFIGURED", "is_aligned": True},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_agents_md",
            return_value={"status": "CONFIGURED", "is_aligned": True},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_gitignore",
            return_value={"status": "CONFIGURED", "is_aligned": True},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_todo_md",
            return_value={"status": "PRESENT", "is_aligned": True},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_pinned_shas",
            return_value={"status": "PINNED", "is_aligned": True},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_check_names",
            return_value={"is_aligned": True, "missing": [], "warnings": {}},
        ),
    ):
        result = runner.invoke(app, ["audit", str(tmp_path)])
        assert result.exit_code == 1
        assert "Repository owner/org governance failure" in result.output
        assert "AUDIT FAILED: 1/1 repositories have configuration drift." in result.output


@pytest.mark.ci
def test_enforce_blocks_mutation_on_owner_drift(tmp_path: pathlib.Path, mock_policy: PolicyConfig):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.resolve_target_directories",
            return_value=[tmp_path],
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_repo_exists",
            return_value={"exists": True, "repo_name": "unauthorized-owner/blog", "status": "EXISTS"},
        ),
        patch("shared_utilities.repo_governance.align_repo_conventions.load_policy_config", return_value=mock_policy),
        patch("shared_utilities.repo_governance.align_repo_conventions.align_github_repo_settings") as mock_settings,
        patch("shared_utilities.repo_governance.align_repo_conventions.align_branch_protection") as mock_prot,
    ):
        result = runner.invoke(app, ["enforce", str(tmp_path)])
        mock_settings.assert_not_called()
        mock_prot.assert_not_called()
        assert "refusing to enforce conventions" in result.output


@pytest.mark.ci
def test_normalize_git_url():
    assert normalize_git_url("git@github.com:rtkelly13/blog.git") == "github.com/rtkelly13/blog"
    assert normalize_git_url("https://github.com/rtkelly13/blog.git") == "github.com/rtkelly13/blog"
    assert normalize_git_url("https://github.com/rtkelly13/blog") == "github.com/rtkelly13/blog"
    assert normalize_git_url("ssh://git@github.com:rtkelly13/blog.git") == "github.com/rtkelly13/blog"
    assert normalize_git_url(None) is None


@pytest.mark.ci
def test_workspace_audit_detects_remote_mismatch(tmp_path: pathlib.Path):
    estate_dir = tmp_path / "personal"
    estate_dir.mkdir()

    repo_dir = estate_dir / "blog"
    repo_dir.mkdir()
    (repo_dir / ".git").mkdir()

    specs = [
        ManagedRepoSpec(
            name="blog",
            repo="git@github.com:rtkelly13/blog.git",
            description="Personal blog",
        )
    ]

    with patch(
        "shared_utilities.workspace.engine.get_git_remote_url",
        return_value="git@github.com:wrong-owner/blog.git",
    ):
        audit = audit_estate(estate_dir, specs=specs)
        assert not audit.is_clean
        assert len(audit.unmanaged_items) == 1
        assert audit.unmanaged_items[0].kind == EstateItemKind.UNMANAGED_REPO
        assert "Remote URL mismatch" in audit.unmanaged_items[0].detail
