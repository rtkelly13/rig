import json
import pathlib
import subprocess
import textwrap
from unittest.mock import MagicMock, patch

import pytest
from typer.testing import CliRunner

from rig.repo_governance.align_repo_conventions import (
    AGENTS_CONVENTIONS_HEADING,
    EXPECTED_AGENTS_CONVENTIONS,
    REPO_REQUIRED_CHECKS_MAP,
    align_agents_md,
    align_branch_protection,
    align_github_repo_settings,
    align_npmrc,
    app,
    build_ruleset_payload,
    get_gh_repo_name,
    get_required_checks_for_repo,
    inspect_branch_protection,
    inspect_check_names,
    inspect_npmrc,
    inspect_repo_exists,
    inspect_repo_settings,
)
from rig.repo_governance.check_names import (
    discover_pr_check_names,
    lint_check_name,
    suggest_preferred_name,
)
from rig.repo_governance.github_rulesets import (
    AlignResult,
    BranchProtectionResult,
    RepoSettingsResult,
    RulesetInspection,
    align_github_ruleset,
    registered_required_checks,
    ruleset_drift,
)
from rig.repo_governance.gitignore_manager import GitignoreInspection
from rig.repo_governance.repo_discovery import OwnerInspection, RepoFound
from rig.repo_governance.repo_hygiene import HygieneResult

runner = CliRunner()


def test_inspect_repo_exists_success(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "rig.repo_governance.repo_discovery.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch("subprocess.run") as mock_run,
    ):
        mock_run.return_value = MagicMock(stdout="rtkelly13/test-repo\n", returncode=0)
        res = inspect_repo_exists(tmp_path)
        assert res.exists is True
        assert res.status == "EXISTS"
        assert res.repo_name == "rtkelly13/test-repo"


def test_inspect_repo_exists_missing_local(tmp_path: pathlib.Path):
    res = inspect_repo_exists(tmp_path)
    assert res.exists is False
    assert res.status == "MISSING_LOCAL"


def test_inspect_repo_exists_not_linked(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with patch("rig.repo_governance.repo_discovery.get_gh_repo_name", return_value=None):
        res = inspect_repo_exists(tmp_path)
        assert res.exists is False
        assert res.status == "NOT_LINKED_TO_GITHUB"


def test_inspect_repo_exists_not_found_on_github(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    err = subprocess.CalledProcessError(1, "gh", stderr="Could not resolve")
    with (
        patch(
            "rig.repo_governance.repo_discovery.get_gh_repo_name",
            return_value="rtkelly13/nonexistent",
        ),
        patch("subprocess.run", side_effect=err),
    ):
        res = inspect_repo_exists(tmp_path)
        assert res.exists is False
        assert res.status == "NOT_FOUND_ON_GITHUB"


def test_get_gh_repo_name_success(tmp_path: pathlib.Path):
    with patch("subprocess.run") as mock_run:
        mock_run.return_value = MagicMock(stdout="rtkelly13/design-system\n")
        repo_name = get_gh_repo_name(tmp_path)
        assert repo_name == "rtkelly13/design-system"


def test_get_gh_repo_name_failure(tmp_path: pathlib.Path):
    with patch("subprocess.run", side_effect=FileNotFoundError("gh command failed")):
        assert get_gh_repo_name(tmp_path) is None


def test_inspect_repo_settings_aligned():
    mock_json = json.dumps(
        {
            "delete_branch_on_merge": True,
            "allow_squash_merge": True,
            "allow_merge_commit": False,
            "allow_rebase_merge": False,
            "allow_auto_merge": True,
        }
    )
    with patch("subprocess.run") as mock_run:
        mock_run.return_value = MagicMock(stdout=mock_json)
        res = inspect_repo_settings("rtkelly13/design-system")
        assert res.is_aligned is True
        assert res.delete_on_merge is True
        assert res.squash_only is True


def test_inspect_repo_settings_drifted():
    mock_json = json.dumps(
        {
            "delete_branch_on_merge": False,
            "allow_squash_merge": True,
            "allow_merge_commit": True,
            "allow_rebase_merge": False,
            "allow_auto_merge": True,
        }
    )
    with patch("subprocess.run") as mock_run:
        mock_run.return_value = MagicMock(stdout=mock_json)
        res = inspect_repo_settings("rtkelly13/design-system")
        assert res.is_aligned is False


def test_inspect_repo_settings_base_branch_aligned():
    mock_json = json.dumps(
        {
            "default_branch": "main",
            "delete_branch_on_merge": True,
            "allow_squash_merge": True,
            "allow_merge_commit": False,
            "allow_rebase_merge": False,
            "allow_auto_merge": True,
        }
    )
    with patch("subprocess.run") as mock_run:
        mock_run.return_value = MagicMock(stdout=mock_json)
        res = inspect_repo_settings("rtkelly13/design-system", expected_branch="main")
        assert res.is_aligned is True
        assert res.base_branch_aligned is True
        assert res.default_branch == "main"
        assert res.expected_branch == "main"


def test_inspect_repo_settings_base_branch_deviation():
    mock_json = json.dumps(
        {
            "default_branch": "master",
            "delete_branch_on_merge": True,
            "allow_squash_merge": True,
            "allow_merge_commit": False,
            "allow_rebase_merge": False,
            "allow_auto_merge": True,
        }
    )
    with patch("subprocess.run") as mock_run:
        mock_run.return_value = MagicMock(stdout=mock_json)
        res = inspect_repo_settings("rtkelly13/design-system", expected_branch="main")
        assert res.is_aligned is False
        assert res.base_branch_aligned is False
        assert res.default_branch == "master"
        assert res.expected_branch == "main"


def test_inspect_branch_protection_aligned():
    # Derive the contexts from the map instead of restating them. This test is about the subset
    # comparison in inspect_branch_protection, not about which checks design-system happens to
    # require — and a literal here meant the map and this test could be changed together to agree
    # on names no workflow actually reports, with nothing left to notice.
    expected = get_required_checks_for_repo("rtkelly13/design-system")
    mock_json = json.dumps(
        {
            "required_linear_history": {"enabled": True},
            "required_pull_request_reviews": {},
            "allow_force_pushes": {"enabled": True},
            "required_conversation_resolution": {"enabled": True},
            "required_status_checks": {
                "strict": True,
                # The extra context keeps this honest as a subset check rather than an equality one.
                "contexts": [*expected, "an-unrelated-check"],
            },
        }
    )
    with patch("subprocess.run") as mock_run:
        mock_run.return_value = MagicMock(stdout=mock_json)
        res = inspect_branch_protection("rtkelly13/design-system", "main")
        assert res.is_aligned is True
        assert res.linear_history is True
        assert res.reviews_enforced is True
        assert res.checks_enforced is True
        assert res.conversation_resolution is True


def test_inspect_branch_protection_empty_contexts_not_aligned():
    """Protection with no required check contexts is the enforcement hole — must read as drift."""
    mock_json = json.dumps(
        {
            "required_linear_history": {"enabled": True},
            "required_pull_request_reviews": {},
            "allow_force_pushes": {"enabled": True},
            "required_status_checks": {"strict": True, "contexts": []},
        }
    )
    with patch("subprocess.run") as mock_run:
        mock_run.return_value = MagicMock(stdout=mock_json)
        res = inspect_branch_protection("rtkelly13/design-system", "main")
        assert res.checks_enforced is False
        assert res.is_aligned is False


def test_inspect_branch_protection_missing():
    err = subprocess.CalledProcessError(1, ["gh"], stderr="404 Not Found")
    with patch("subprocess.run", side_effect=err):
        res = inspect_branch_protection("rtkelly13/design-system", "main")
        assert res.is_aligned is False


def test_inspect_branch_protection_private_repo():
    err = subprocess.CalledProcessError(1, ["gh"], stderr="Upgrade to GitHub Pro or make this repository public")
    with patch("subprocess.run", side_effect=err):
        res = inspect_branch_protection("rtkelly13/shared-utilities", "main")
        assert res.is_aligned is True
        assert res.status == "N/A (Private Repo - Setup via Web UI)"
        assert res.url == "https://github.com/rtkelly13/shared-utilities/settings/branches"


_NOT_PROTECTED = subprocess.CalledProcessError(1, ["gh"], stderr='{"message":"Branch not protected"} (HTTP 404)')


def _protection_api(
    rules: list[dict[str, object]],
    classic: dict[str, object] | None = None,
    pages: list[list[dict[str, object]]] | None = None,
):
    """Answers the rules endpoint with *rules* (or slurped *pages*) and the classic one with *classic*, or a 404."""

    def side_effect(cmd: list[str], **kwargs: object) -> MagicMock:
        if "/rules/branches/" in cmd[-1]:
            return MagicMock(stdout=json.dumps(pages if pages is not None else [rules]))
        if classic is None:
            raise _NOT_PROTECTED
        return MagicMock(stdout=json.dumps(classic))

    return side_effect


def _governance_rules(repo: str, *, thread_resolution: bool = True) -> list[dict[str, object]]:
    checks = [{"context": c} for c in registered_required_checks(repo)]
    return [
        {"type": "required_linear_history"},
        {"type": "pull_request", "parameters": {"required_review_thread_resolution": thread_resolution}},
        {"type": "required_status_checks", "parameters": {"required_status_checks": checks}},
    ]


def test_inspect_branch_protection_ruleset_only_is_aligned():
    """Parquet.TypeProvider and Diffra: no classic protection, everything enforced by the ruleset."""
    repo = "rtkelly-labs/Diffra"
    with patch("subprocess.run", side_effect=_protection_api(_governance_rules(repo))):
        res = inspect_branch_protection(repo, "main")
    assert res.is_aligned is True
    assert res.conversation_resolution is True
    assert res.force_pushes_ok is True


def test_inspect_branch_protection_ruleset_without_thread_resolution_is_drift():
    repo = "rtkelly-labs/Diffra"
    with patch("subprocess.run", side_effect=_protection_api(_governance_rules(repo, thread_resolution=False))):
        res = inspect_branch_protection(repo, "main")
    assert res.is_aligned is False
    assert res.conversation_resolution is False


def test_inspect_branch_protection_rule_fills_a_classic_gap():
    repo = "rtkelly13/design-system"
    classic = {
        "required_linear_history": {"enabled": True},
        "required_pull_request_reviews": {},
        "allow_force_pushes": {"enabled": True},
        "required_conversation_resolution": {"enabled": False},
        "required_status_checks": {"contexts": get_required_checks_for_repo(repo)},
    }
    rules = [{"type": "pull_request", "parameters": {"required_review_thread_resolution": True}}]
    with patch("subprocess.run", side_effect=_protection_api(rules, classic)):
        res = inspect_branch_protection(repo, "main")
    assert res.is_aligned is True


def test_inspect_branch_protection_combines_rules_from_every_ruleset():
    """A second ruleset's pull_request rule applies too; reading only the first missed its thread requirement."""
    repo = "rtkelly-labs/Diffra"
    rules = _governance_rules(repo, thread_resolution=False)
    rules.append({"type": "pull_request", "parameters": {"required_review_thread_resolution": True}})
    with patch("subprocess.run", side_effect=_protection_api(rules)):
        res = inspect_branch_protection(repo, "main")
    assert res.conversation_resolution is True


def test_inspect_branch_protection_reads_every_page_of_rules():
    repo = "rtkelly-labs/Diffra"
    first, *rest = _governance_rules(repo)
    with patch("subprocess.run", side_effect=_protection_api([], pages=[[first], rest])):
        res = inspect_branch_protection(repo, "main")
    assert res.is_aligned is True


def test_inspect_branch_protection_unprotected_public_repo_is_drift():
    with patch("subprocess.run", side_effect=_protection_api([])):
        res = inspect_branch_protection("rtkelly13/docs", "main")
    assert res.is_aligned is False


def test_align_github_repo_settings_execution():
    with patch("subprocess.run") as mock_run:
        res = align_github_repo_settings("rtkelly13/design-system", dry_run=False)
        assert res.status == "success"
        mock_run.assert_called_once()
        cmd = mock_run.call_args[0][0]
        assert "--default-branch=main" in cmd


def test_align_github_repo_settings_dry_run():
    res = align_github_repo_settings("rtkelly13/design-system", dry_run=True)
    assert res.status == "dry_run"
    assert "gh repo edit" in res.command
    assert "--default-branch=main" in res.command

    res_custom = align_github_repo_settings("rtkelly13/design-system", expected_branch="develop", dry_run=True)
    assert "--default-branch=develop" in res_custom.command


def test_align_branch_protection_execution():
    with patch("subprocess.run") as mock_run:
        res = align_branch_protection("rtkelly13/design-system", "main", dry_run=False)
        assert res.status == "success"
        mock_run.assert_called_once()


def test_align_branch_protection_dry_run():
    res = align_branch_protection("rtkelly13/design-system", "main", dry_run=True)
    assert res.status == "dry_run"
    assert res.branch == "main"


def test_inspect_npmrc_no_package_json(tmp_path: pathlib.Path):
    res = inspect_npmrc(tmp_path)
    assert res.is_aligned is True
    assert "No package.json" in res.status


def test_inspect_npmrc_configured(tmp_path: pathlib.Path):
    (tmp_path / "package.json").write_text("{}", encoding="utf-8")
    (tmp_path / ".npmrc").write_text("@rtkelly13:registry=https://npm.pkg.github.com\n", encoding="utf-8")
    res = inspect_npmrc(tmp_path)
    assert res.is_aligned is True
    assert res.status == "CONFIGURED"


def test_inspect_npmrc_missing(tmp_path: pathlib.Path):
    (tmp_path / "package.json").write_text("{}", encoding="utf-8")
    res = inspect_npmrc(tmp_path)
    assert res.is_aligned is False
    assert res.status == "MISSING / DRIFTED"


def test_align_npmrc_creates_file(tmp_path: pathlib.Path):
    (tmp_path / "package.json").write_text("{}", encoding="utf-8")
    res = align_npmrc(tmp_path, dry_run=False)
    assert res.status == "aligned"
    assert (tmp_path / ".npmrc").exists()
    assert "@rtkelly13:registry=https://npm.pkg.github.com" in (tmp_path / ".npmrc").read_text(encoding="utf-8")


@pytest.mark.parametrize("ruleset_aligned", [True, False])
def test_status_command_aligned(tmp_path: pathlib.Path, ruleset_aligned: bool):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_exists",
            return_value=RepoFound(status="EXISTS", message="", repo_name="rtkelly13/test-repo"),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_settings",
            return_value=RepoSettingsResult(is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_branch_protection",
            return_value=BranchProtectionResult(is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_github_ruleset",
            return_value=RulesetInspection(
                status="ACTIVE" if ruleset_aligned else "DRIFTED: review threads", is_aligned=ruleset_aligned, id=1
            ),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_npmrc",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_agents_md",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_gitignore",
            return_value=GitignoreInspection(
                languages=(), missing=(), missing_lines=(), file=".gitignore", status="CONFIGURED", is_aligned=True
            ),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_todo_md",
            return_value=HygieneResult(status="PRESENT", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_pinned_shas",
            return_value=HygieneResult(status="PINNED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_ls_lint",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
    ):
        result = runner.invoke(app, ["status", str(tmp_path)])
        assert result.exit_code == 0
        assert "STATUS / PLAN" in result.output
        assert ("ALIGNED" if ruleset_aligned else "DRIFTED") in result.output


def test_status_command_drifted(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_exists",
            return_value=RepoFound(status="EXISTS", message="", repo_name="rtkelly13/test-repo"),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_settings",
            return_value=RepoSettingsResult(is_aligned=False),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_branch_protection",
            return_value=BranchProtectionResult(is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_github_ruleset",
            return_value=RulesetInspection(status="ACTIVE", is_aligned=True, id=1),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_npmrc",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_agents_md",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_gitignore",
            return_value=GitignoreInspection(
                languages=(), missing=(), missing_lines=(), file=".gitignore", status="CONFIGURED", is_aligned=True
            ),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_todo_md",
            return_value=HygieneResult(status="PRESENT", is_aligned=True),
        ),
    ):
        result = runner.invoke(app, ["status", str(tmp_path)])
        assert result.exit_code == 0
        assert "DRIFTED" in result.output


@pytest.mark.parametrize("ruleset_aligned", [True, False])
def test_audit_command_success(tmp_path: pathlib.Path, ruleset_aligned: bool):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_exists",
            return_value=RepoFound(status="EXISTS", message="", repo_name="rtkelly13/test-repo"),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_settings",
            return_value=RepoSettingsResult(is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_branch_protection",
            return_value=BranchProtectionResult(is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_github_ruleset",
            return_value=RulesetInspection(
                status="ACTIVE" if ruleset_aligned else "DRIFTED: review threads", is_aligned=ruleset_aligned, id=1
            ),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_npmrc",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_agents_md",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_gitignore",
            return_value=GitignoreInspection(
                languages=(), missing=(), missing_lines=(), file=".gitignore", status="CONFIGURED", is_aligned=True
            ),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_todo_md",
            return_value=HygieneResult(status="PRESENT", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_pinned_shas",
            return_value=HygieneResult(status="PINNED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_ls_lint",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
    ):
        result = runner.invoke(app, ["audit", str(tmp_path)])
        assert result.exit_code == (0 if ruleset_aligned else 1)
        assert ("FULLY COMPLIANT" if ruleset_aligned else "GitHub Ruleset: DRIFTED") in result.output


def test_audit_command_failure_when_drifted(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_exists",
            return_value=RepoFound(status="EXISTS", message="", repo_name="rtkelly13/test-repo"),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_settings",
            return_value=RepoSettingsResult(is_aligned=False),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_branch_protection",
            return_value=BranchProtectionResult(is_aligned=False),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_npmrc",
            return_value=HygieneResult(status="MISSING", is_aligned=False),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_agents_md",
            return_value=HygieneResult(status="MISSING", is_aligned=False),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_gitignore",
            return_value=GitignoreInspection(
                languages=(), missing=(), missing_lines=(), file=".gitignore", status="MISSING", is_aligned=False
            ),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_todo_md",
            return_value=HygieneResult(status="MISSING", is_aligned=False),
        ),
    ):
        result = runner.invoke(app, ["audit", str(tmp_path)])
        assert result.exit_code == 1
        assert "AUDIT FAILED" in result.output


def test_status_command_base_branch_drift(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_exists",
            return_value=RepoFound(status="EXISTS", message="", repo_name="rtkelly13/test-repo"),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_settings",
            return_value=RepoSettingsResult(
                is_aligned=False,
                delete_on_merge=True,
                squash_only=True,
                auto_merge=True,
                default_branch="master",
                expected_branch="main",
                base_branch_aligned=False,
            ),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_branch_protection",
            return_value=BranchProtectionResult(is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_github_ruleset",
            return_value=RulesetInspection(status="ACTIVE", is_aligned=True, id=1),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_npmrc",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_agents_md",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_gitignore",
            return_value=GitignoreInspection(
                languages=(), missing=(), missing_lines=(), file=".gitignore", status="CONFIGURED", is_aligned=True
            ),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_todo_md",
            return_value=HygieneResult(status="PRESENT", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_pinned_shas",
            return_value=HygieneResult(status="PINNED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_ls_lint",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
    ):
        result = runner.invoke(app, ["status", str(tmp_path)], env={"COLUMNS": "260"})
        assert result.exit_code == 0
        assert "DRIFTED" in result.output
        assert "master" in result.output
        assert "need main" in result.output


def test_audit_command_failure_base_branch_drift(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_exists",
            return_value=RepoFound(status="EXISTS", message="", repo_name="rtkelly13/test-repo"),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_repo_settings",
            return_value=RepoSettingsResult(
                is_aligned=False,
                delete_on_merge=True,
                squash_only=True,
                auto_merge=True,
                default_branch="master",
                expected_branch="main",
                base_branch_aligned=False,
            ),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_branch_protection",
            return_value=BranchProtectionResult(is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_github_ruleset",
            return_value=RulesetInspection(status="ACTIVE", is_aligned=True, id=1),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_npmrc",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_agents_md",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_gitignore",
            return_value=GitignoreInspection(
                languages=(), missing=(), missing_lines=(), file=".gitignore", status="CONFIGURED", is_aligned=True
            ),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_todo_md",
            return_value=HygieneResult(status="PRESENT", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_pinned_shas",
            return_value=HygieneResult(status="PINNED", is_aligned=True),
        ),
        patch(
            "rig.repo_governance.cli_repo_checks.inspect_ls_lint",
            return_value=HygieneResult(status="CONFIGURED", is_aligned=True),
        ),
    ):
        result = runner.invoke(app, ["audit", str(tmp_path)])
        assert result.exit_code == 1
        assert "DRIFTED DETECTED" in result.output or "DRIFT DETECTED" in result.output
        assert "Base branch deviation: default branch is 'master', expected 'main'" in result.output


_CHECKS = "rig.repo_governance.cli_repo_checks"


def _patch_enforce_remote() -> dict[str, MagicMock]:
    """Mocks for every GitHub-touching call `enforce` makes, so no test reaches the network."""
    return {
        "inspect_repo_exists": MagicMock(
            return_value=RepoFound(status="EXISTS", repo_name="rtkelly13/test-repo", message="")
        ),
        "inspect_repo_owner": MagicMock(
            return_value=OwnerInspection(
                status="ALIGNED",
                actual_owner="rtkelly13",
                expected_owner=None,
                allowed_owners=(),
                is_aligned=True,
                message="",
            )
        ),
        "align_github_repo_settings": MagicMock(return_value=AlignResult(status="success")),
        "align_branch_protection": MagicMock(return_value=AlignResult(status="success")),
        "align_github_ruleset": MagicMock(return_value=AlignResult(status="success")),
    }


def test_enforce_command_dry_run(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    mocks = _patch_enforce_remote()
    with patch.multiple(_CHECKS, **mocks):
        result = runner.invoke(app, ["enforce", str(tmp_path), "--dry-run"])
    assert result.exit_code == 0, result.output
    assert "Conventions Enforcement Complete!" in result.output
    mocks["align_github_repo_settings"].assert_called_once_with(
        "rtkelly13/test-repo", expected_branch="main", dry_run=True
    )
    assert not (tmp_path / "AGENTS.md").exists()


def test_enforce_command_execution(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    mocks = _patch_enforce_remote()
    with (
        patch.multiple(_CHECKS, **mocks),
        patch(f"{_CHECKS}.align_git_hooks", return_value=HygieneResult(status="success")) as hooks,
        patch(f"{_CHECKS}.align_npmrc", return_value=HygieneResult(status="already_configured")),
    ):
        result = runner.invoke(app, ["enforce", str(tmp_path)])
    assert result.exit_code == 0, result.output
    assert "Conventions Enforcement Complete" in result.output
    mocks["align_github_repo_settings"].assert_called_once_with(
        "rtkelly13/test-repo", expected_branch="main", dry_run=False
    )
    hooks.assert_called_once_with(tmp_path, dry_run=False)


def test_verify_pr_checks_all_passing():
    mock_checks = [
        {"name": "Lint & Typecheck", "state": "SUCCESS", "bucket": "pass"},
        {"name": "Tests & Coverage", "state": "SUCCESS", "bucket": "pass"},
    ]
    mock_threads = {
        "data": {
            "repository": {
                "pullRequest": {
                    "reviewThreads": {
                        "pageInfo": {"hasNextPage": False, "endCursor": None},
                        "nodes": [{"id": "t1", "isResolved": True, "comments": {"nodes": []}}],
                    }
                }
            }
        }
    }
    with patch("subprocess.run") as mock_run:

        def side_effect(cmd: list[str], **kwargs: object) -> MagicMock:
            if "checks" in cmd:
                return MagicMock(returncode=0, stdout=json.dumps(mock_checks))
            if "graphql" in cmd:
                return MagicMock(returncode=0, stdout=json.dumps(mock_threads))
            return MagicMock(returncode=0, stdout="rtkelly13/custom-unregistered")

        mock_run.side_effect = side_effect
        result = runner.invoke(app, ["verify-pr-checks", "123", "--repo", "rtkelly13/custom-unregistered"])
        assert result.exit_code == 0
        assert "every conversation thread is resolved" in result.output


def test_verify_pr_checks_unreadable_output_exits_cleanly():
    with patch("subprocess.run") as mock_run:
        mock_run.return_value.returncode = 0
        mock_run.return_value.stdout = '{"not": "a list"}'
        result = runner.invoke(app, ["verify-pr-checks", "123"])
        assert result.exit_code == 1
        assert "Unreadable check list" in result.output


def test_verify_pr_checks_missing_hardcoded_check():
    mock_checks = [
        {"name": "Lint & Typecheck", "state": "SUCCESS", "bucket": "pass"},
    ]
    with patch("subprocess.run") as mock_run:
        mock_run.return_value.returncode = 0
        mock_run.return_value.stdout = json.dumps(mock_checks)
        result = runner.invoke(app, ["verify-pr-checks", "123"])
        assert result.exit_code == 1
        assert "BLOCKED" in result.output
        assert "Tests & Coverage" in result.output


def test_verify_pr_checks_failing_check():
    mock_checks = [
        {"name": "Lint & Typecheck", "state": "SUCCESS", "bucket": "pass"},
        {"name": "Tests & Coverage", "state": "FAILURE", "bucket": "fail"},
    ]
    with patch("subprocess.run") as mock_run:
        mock_run.return_value.returncode = 0
        mock_run.return_value.stdout = json.dumps(mock_checks)
        result = runner.invoke(app, ["verify-pr-checks", "123"])
        assert result.exit_code == 1
        assert "BLOCKED" in result.output
        assert "Tests & Coverage" in result.output


def test_verify_pr_checks_pending_check():
    mock_checks = [
        {"name": "Lint & Typecheck", "state": "SUCCESS", "bucket": "pass"},
        {"name": "Tests & Coverage", "state": "IN_PROGRESS", "bucket": "pending"},
    ]
    with patch("subprocess.run") as mock_run:
        mock_run.return_value.returncode = 0
        mock_run.return_value.stdout = json.dumps(mock_checks)
        result = runner.invoke(app, ["verify-pr-checks", "123"])
        assert result.exit_code == 1
        assert "BLOCKED" in result.output
        assert "pending" in result.output


def test_inspect_pinned_shas_no_workflows(tmp_path: pathlib.Path):
    from rig.repo_governance.align_repo_conventions import inspect_pinned_shas

    res = inspect_pinned_shas(tmp_path)
    assert res.is_aligned is True
    assert res.status == "N/A (No Workflows)"


def _sha_map() -> dict[str, list[str]]:
    """The pinned-SHA map the aligner actually writes from."""
    import json
    from importlib.resources import files

    raw = files("rig.repo_governance").joinpath("action_shas.json").read_text(encoding="utf-8")
    return json.loads(raw)


def test_inspect_pinned_shas_unpinned_and_aligned(tmp_path: pathlib.Path):
    from rig.repo_governance.align_repo_conventions import align_pinned_shas, inspect_pinned_shas

    wf_dir = tmp_path / ".github" / "workflows"
    wf_dir.mkdir(parents=True)
    wf_file = wf_dir / "ci.yml"
    wf_file.write_text("    uses: actions/checkout@v4\n", encoding="utf-8")

    res_before = inspect_pinned_shas(tmp_path)
    assert res_before.is_aligned is False
    assert "UNPINNED" in res_before.status

    align_res = align_pinned_shas(tmp_path, dry_run=False)
    assert align_res.status == "aligned"

    res_after = inspect_pinned_shas(tmp_path)
    assert res_after.is_aligned is True
    assert res_after.status == "PINNED"

    # Read the expected SHA from the map rather than hardcoding it. A weekly job
    # regenerates action_shas.json, so a literal here breaks on every rotation —
    # which is how six of those PRs piled up unmerged.
    expected_sha, _version = _sha_map()["actions/checkout@v4"]
    assert expected_sha in wf_file.read_text(encoding="utf-8")


# --- Required check names: shape, lexicon and drift ------------------------------------------


class TestCheckNameShape:
    """The lexicon rule: lowercase snake_case, at most two words, preferably a listed name."""

    @pytest.mark.ci
    @pytest.mark.parametrize(
        "name",
        [
            "ci",
            "build",
            "test",
            "tests",
            "lint",
            "visual",
            "pr_title",
            "pr-checks",
            "pr_checks",
            "benchmark",
            "deploy",
            "action_shas",
        ],
    )
    def test_lexicon_names_produce_no_warnings(self, name):
        assert lint_check_name(name) == []

    @pytest.mark.ci
    def test_uppercase_is_flagged(self):
        assert "not all lowercase" in lint_check_name("Build")

    @pytest.mark.ci
    @pytest.mark.parametrize("name", ["Lint & Typecheck", "PR checks", "unit-tests", "Lint (biome)"])
    def test_non_snake_case_separators_are_flagged(self, name):
        assert any("not snake_case" in w for w in lint_check_name(name))

    @pytest.mark.ci
    def test_more_than_two_words_is_flagged(self):
        warnings = lint_check_name("build_and_test_all")
        assert any("4 words, at most 2 allowed" in w for w in warnings)

    @pytest.mark.ci
    def test_two_words_is_allowed(self):
        assert not any("words, at most" in w for w in lint_check_name("api_snapshot"))

    @pytest.mark.ci
    def test_the_name_that_actually_drifted_is_flagged(self):
        """The regression this rule exists for — design-system's old required check."""
        warnings = lint_check_name("Build, Typecheck, Unit Tests, Storybook & Visual Regression")
        assert any("not all lowercase" in w for w in warnings)
        assert any("7 words" in w for w in warnings)

    @pytest.mark.ci
    def test_off_lexicon_but_well_shaped_name_warns_without_shape_complaints(self):
        warnings = lint_check_name("wibble")
        assert warnings == ["not in the preferred lexicon (allowed, but prefer a listed name)"]

    @pytest.mark.ci
    @pytest.mark.parametrize(
        ("name", "expected"),
        [
            ("Build", "build"),
            ("Lint & Typecheck", "lint"),
            ("Storybook & Visual Regression", "visual"),
            ("Tests & Coverage", "coverage"),
            ("PR Title", "pr_title"),
        ],
    )
    def test_suggestions_point_at_the_lexicon(self, name, expected):
        assert suggest_preferred_name(name) == expected

    @pytest.mark.ci
    def test_no_suggestion_for_an_unrelated_name(self):
        assert suggest_preferred_name("wibble") is None


class TestDiscoverPrCheckNames:
    """The check name GitHub reports is a job's `name:`, falling back to its job id."""

    @staticmethod
    def _write(tmp_path, filename, body):
        workflows = tmp_path / ".github" / "workflows"
        workflows.mkdir(parents=True, exist_ok=True)
        (workflows / filename).write_text(textwrap.dedent(body))
        return tmp_path

    @pytest.mark.ci
    def test_job_name_wins_and_job_id_is_the_fallback(self, tmp_path):
        repo = self._write(
            tmp_path,
            "ci.yml",
            """
            name: CI
            on:
              pull_request:
                branches: [main]
            jobs:
              verify:
                name: ci
                runs-on: ubuntu-latest
              unnamed:
                runs-on: ubuntu-latest
            """,
        )
        found = discover_pr_check_names(repo)
        assert set(found) == {"ci", "unnamed"}
        assert found["ci"] == "ci.yml :: verify"

    @pytest.mark.ci
    def test_on_is_read_despite_yaml_parsing_it_as_the_boolean_true(self, tmp_path):
        """`on:` is a YAML 1.1 boolean, so safe_load keys it as True, not "on"."""
        repo = self._write(
            tmp_path,
            "ci.yml",
            """
            on: [pull_request]
            jobs:
              verify:
                name: ci
            """,
        )
        assert "ci" in discover_pr_check_names(repo)

    @pytest.mark.ci
    def test_numeric_job_ids_do_not_hide_the_other_jobs(self, tmp_path):
        repo = self._write(
            tmp_path,
            "ci.yml",
            """
            on: [pull_request]
            jobs:
              1:
                runs-on: ubuntu-latest
              verify:
                name: ci
            """,
        )
        assert discover_pr_check_names(repo) == {"1": "ci.yml :: 1", "ci": "ci.yml :: verify"}

    @pytest.mark.ci
    def test_a_declared_status_context_counts_as_a_check(self, tmp_path):
        """A gate held at pending is a commit status, not a job; `STATUS_CONTEXT` names it."""
        repo = self._write(
            tmp_path,
            "regression.yml",
            """
            on:
              pull_request:
                types: [opened, synchronize, labeled]
            env:
              STATUS_CONTEXT: regression
            jobs:
              gate:
                name: gate
            """,
        )
        assert discover_pr_check_names(repo) == {
            "gate": "regression.yml :: gate",
            "regression": "regression.yml :: status",
        }

    @pytest.mark.ci
    def test_a_status_context_outside_a_pull_request_workflow_is_ignored(self, tmp_path):
        repo = self._write(
            tmp_path,
            "nightly.yml",
            """
            on: [push]
            env:
              STATUS_CONTEXT: regression
            jobs:
              run:
                name: run
            """,
        )
        assert discover_pr_check_names(repo) == {}

    @pytest.mark.ci
    def test_workflows_without_a_pull_request_trigger_are_ignored(self, tmp_path):
        """A job that never runs on a PR can never satisfy a required check on one."""
        repo = self._write(
            tmp_path,
            "publish.yml",
            """
            on:
              push:
                branches: [main]
            jobs:
              publish:
                name: publish
            """,
        )
        assert discover_pr_check_names(repo) == {}

    @pytest.mark.ci
    def test_unparseable_workflow_is_skipped_rather_than_raising(self, tmp_path):
        repo = self._write(tmp_path, "broken.yml", "this: [is: not: valid: yaml")
        self._write(
            repo,
            "ci.yml",
            """
            on: [pull_request]
            jobs:
              verify:
                name: ci
            """,
        )
        assert set(discover_pr_check_names(repo)) == {"ci"}

    @pytest.mark.ci
    def test_repo_without_a_workflows_directory_is_empty(self, tmp_path):
        assert discover_pr_check_names(tmp_path) == {}


class TestInspectCheckNames:
    """The drift half: a required check no PR job declares blocks every PR in that repo."""

    @staticmethod
    def _repo(tmp_path, *job_names):
        workflows = tmp_path / ".github" / "workflows"
        workflows.mkdir(parents=True, exist_ok=True)
        jobs = "".join(f"  job{i}:\n    name: {name}\n" for i, name in enumerate(job_names))
        (workflows / "ci.yml").write_text(f"on: [pull_request]\njobs:\n{jobs}")
        return tmp_path

    @pytest.mark.ci
    def test_declared_and_well_named_is_aligned(self, tmp_path):
        repo = self._repo(tmp_path, "ci")
        with patch.dict(REPO_REQUIRED_CHECKS_MAP, {"o/r": ["ci"]}, clear=False):
            res = inspect_check_names(repo, "o/r")
        assert res.is_aligned is True
        assert res.status == "aligned"
        assert res.missing == ()
        assert res.warnings == {}

    @pytest.mark.ci
    def test_a_required_check_no_job_declares_is_drift(self, tmp_path):
        """The exact design-system failure: the job was renamed, the map was not."""
        repo = self._repo(tmp_path, "Build, Typecheck, Unit Tests, Storybook & Visual Regression")
        with patch.dict(
            REPO_REQUIRED_CHECKS_MAP,
            {"o/r": ["Build, Typecheck, Storybook & Visual Regression"]},
            clear=False,
        ):
            res = inspect_check_names(repo, "o/r")
        assert res.is_aligned is False
        assert res.status == "drift"
        assert res.missing == ("Build, Typecheck, Storybook & Visual Regression",)

    @pytest.mark.ci
    def test_a_badly_shaped_name_warns_but_stays_aligned(self, tmp_path):
        """Shape is advisory — most of these repos predate the rule."""
        repo = self._repo(tmp_path, "Lint & Typecheck")
        with patch.dict(REPO_REQUIRED_CHECKS_MAP, {"o/r": ["Lint & Typecheck"]}, clear=False):
            res = inspect_check_names(repo, "o/r")
        assert res.is_aligned is True
        assert res.status == "warn"
        assert "Lint & Typecheck" in res.warnings

    @pytest.mark.ci
    def test_no_pr_workflows_is_not_called_drift(self, tmp_path):
        with patch.dict(REPO_REQUIRED_CHECKS_MAP, {"o/r": ["ci"]}, clear=False):
            res = inspect_check_names(tmp_path, "o/r")
        assert res.status == "no_pr_workflows"
        assert res.is_aligned is True

    @pytest.mark.ci
    def test_an_unregistered_repo_has_no_borrowed_checks(self, tmp_path):
        """How Resultful and Parquet.TypeProvider went unnoticed: they matched no key at all."""
        repo = self._repo(tmp_path, "build", "pr-title")
        res = inspect_check_names(repo, "owner/never-registered")
        assert res.registered is False
        assert res.is_aligned is True
        assert res.required == ()
        assert res.missing == ()


class TestRequiredChecksMapMatchesReality:
    """The map is a claim about what the workflows declare; these guard the claim's shape."""

    @pytest.mark.ci
    def test_design_system_requires_the_durable_aggregate_name(self):
        assert REPO_REQUIRED_CHECKS_MAP["rtkelly13/design-system"] in (
            ["ci"],
            ["Build, Typecheck, Unit Tests, Storybook & Visual Regression"],
        )

    @pytest.mark.ci
    def test_every_key_is_owner_slash_repo(self):
        """`Resultfinder/Resultful` was a real key for a real repo under the wrong owner."""
        for key in REPO_REQUIRED_CHECKS_MAP:
            assert key.count("/") == 1, key
            owner, name = key.split("/")
            assert owner and name, key

    @pytest.mark.ci
    def test_no_repo_requires_the_same_check_twice(self):
        for key, checks in REPO_REQUIRED_CHECKS_MAP.items():
            assert len(checks) == len(set(checks)), key

    @pytest.mark.ci
    def test_no_repo_requires_an_empty_list_of_checks(self):
        """A ruleset with no required checks is a ruleset that gates nothing."""
        for key, checks in REPO_REQUIRED_CHECKS_MAP.items():
            assert checks, key


class TestEnforceRefusesStaleCheckNames:
    """`enforce` is the only path that writes a required check name into a live ruleset."""

    @pytest.mark.ci
    def test_ruleset_is_not_written_when_a_required_check_is_undeclared(self, tmp_path):
        workflows = tmp_path / ".github" / "workflows"
        workflows.mkdir(parents=True)
        (workflows / "ci.yml").write_text("on: [pull_request]\njobs:\n  verify:\n    name: something_else\n")

        with (
            patch(
                "rig.repo_governance.cli_repo_checks.resolve_target_directories",
                return_value=[tmp_path],
            ),
            patch(
                "rig.repo_governance.cli_repo_checks.inspect_repo_exists",
                return_value=RepoFound(status="EXISTS", message="", repo_name="rtkelly13/r"),
            ),
            patch.dict(REPO_REQUIRED_CHECKS_MAP, {"rtkelly13/r": ["ci"]}, clear=False),
            patch("rig.repo_governance.cli_repo_checks.align_github_ruleset") as mock_ruleset,
            patch("rig.repo_governance.cli_repo_checks.align_github_repo_settings"),
            patch(
                "rig.repo_governance.cli_repo_checks.align_branch_protection",
                return_value=AlignResult(status="success"),
            ) as mock_protection,
            patch("rig.repo_governance.cli_repo_checks.align_npmrc"),
            patch("rig.repo_governance.cli_repo_checks.align_agents_md"),
            patch("rig.repo_governance.cli_repo_checks.align_gitignore"),
            patch("rig.repo_governance.cli_repo_checks.align_todo_md"),
            patch("rig.repo_governance.cli_repo_checks.align_git_hooks"),
            patch("rig.repo_governance.cli_repo_checks.align_pinned_shas"),
        ):
            result = CliRunner().invoke(app, ["enforce"])

        mock_ruleset.assert_not_called()
        mock_protection.assert_not_called()
        assert "refusing to set required checks" in result.output

    @pytest.mark.ci
    def test_ruleset_is_not_written_when_no_pull_request_workflow_exists(self, tmp_path):

        with (
            patch(
                "rig.repo_governance.cli_repo_checks.resolve_target_directories",
                return_value=[tmp_path],
            ),
            patch(
                "rig.repo_governance.cli_repo_checks.inspect_repo_exists",
                return_value=RepoFound(status="EXISTS", message="", repo_name="rtkelly13/r"),
            ),
            patch.dict(REPO_REQUIRED_CHECKS_MAP, {"rtkelly13/r": ["ci"]}, clear=False),
            patch("rig.repo_governance.cli_repo_checks.align_github_ruleset") as mock_ruleset,
            patch("rig.repo_governance.cli_repo_checks.align_github_repo_settings"),
            patch(
                "rig.repo_governance.cli_repo_checks.align_branch_protection",
                return_value=AlignResult(status="success"),
            ) as mock_protection,
            patch("rig.repo_governance.cli_repo_checks.align_npmrc"),
            patch("rig.repo_governance.cli_repo_checks.align_agents_md"),
            patch("rig.repo_governance.cli_repo_checks.align_gitignore"),
            patch("rig.repo_governance.cli_repo_checks.align_todo_md"),
            patch("rig.repo_governance.cli_repo_checks.align_git_hooks"),
            patch("rig.repo_governance.cli_repo_checks.align_pinned_shas"),
        ):
            result = CliRunner().invoke(app, ["enforce"])

        mock_ruleset.assert_not_called()
        mock_protection.assert_not_called()
        output = " ".join(result.output.split())
        assert "refusing to set required checks" in output
        assert "no pull_request workflow" in output

    @pytest.mark.ci
    def test_ruleset_is_written_when_the_required_check_is_declared(self, tmp_path):
        workflows = tmp_path / ".github" / "workflows"
        workflows.mkdir(parents=True)
        (workflows / "ci.yml").write_text("on: [pull_request]\njobs:\n  verify:\n    name: ci\n")

        with (
            patch(
                "rig.repo_governance.cli_repo_checks.resolve_target_directories",
                return_value=[tmp_path],
            ),
            patch(
                "rig.repo_governance.cli_repo_checks.inspect_repo_exists",
                return_value=RepoFound(status="EXISTS", message="", repo_name="rtkelly13/r"),
            ),
            patch.dict(REPO_REQUIRED_CHECKS_MAP, {"rtkelly13/r": ["ci"]}, clear=False),
            patch(
                "rig.repo_governance.cli_repo_checks.align_github_ruleset",
                return_value=AlignResult(status="created"),
            ) as mock_ruleset,
            patch("rig.repo_governance.cli_repo_checks.align_github_repo_settings"),
            patch(
                "rig.repo_governance.cli_repo_checks.align_branch_protection",
                return_value=AlignResult(status="success"),
            ) as mock_protection,
            patch("rig.repo_governance.cli_repo_checks.align_npmrc"),
            patch("rig.repo_governance.cli_repo_checks.align_agents_md"),
            patch("rig.repo_governance.cli_repo_checks.align_gitignore"),
            patch("rig.repo_governance.cli_repo_checks.align_todo_md"),
            patch("rig.repo_governance.cli_repo_checks.align_git_hooks"),
            patch("rig.repo_governance.cli_repo_checks.align_pinned_shas"),
        ):
            CliRunner().invoke(app, ["enforce"])

        mock_ruleset.assert_called_once()
        mock_protection.assert_called_once()


class TestRulesetPayloadDeclaresEveryPullRequestParameter:
    """GitHub defaults any omitted rule parameter, so an undeclared one is reset on every enforce."""

    @staticmethod
    def _pr_params(repo_name="rtkelly13/design-system"):
        payload = build_ruleset_payload(repo_name)
        rule = next(r for r in payload["rules"] if r["type"] == "pull_request")
        return rule["parameters"]

    @pytest.mark.ci
    def test_extra_approval_for_unattributed_changes_is_declared_false(self):
        """Left undeclared, this made design-system#69 unmergeable by anyone with all checks green.

        `Co-Authored-By` names a non-GitHub address, so the commit reads as having an unattributed
        co-author and demands an extra approving review that no one can supply — the review count
        is 0, the author cannot self-approve, and there are no bypass actors.
        """
        params = self._pr_params()
        assert "require_extra_approval_for_unattributed_changes" in params
        assert params["require_extra_approval_for_unattributed_changes"] is False

    @pytest.mark.ci
    def test_no_pull_request_parameter_is_left_to_a_github_default(self):
        """A guard against re-introducing the same class of bug with a different parameter."""
        expected = {
            "required_approving_review_count",
            "dismiss_stale_reviews_on_push",
            "require_code_owner_review",
            "require_last_push_approval",
            "required_review_thread_resolution",
            "require_extra_approval_for_unattributed_changes",
        }
        assert set(self._pr_params()) == expected

    @pytest.mark.ci
    def test_required_checks_in_the_payload_come_from_the_map(self):
        payload = build_ruleset_payload("rtkelly13/design-system")
        rule = next(r for r in payload["rules"] if r["type"] == "required_status_checks")
        assert rule["parameters"]["required_status_checks"] == [
            {"context": c} for c in REPO_REQUIRED_CHECKS_MAP["rtkelly13/design-system"]
        ]


class TestRulesetDrift:
    """An active ruleset is compared with the declared one, not assumed current because it exists."""

    REPO = "rtkelly-labs/design-system"

    def _live(self, drop: str | None = None, extra_approval: bool = False) -> str:
        payload = build_ruleset_payload(self.REPO)
        rules = [r for r in payload["rules"] if r["type"] != drop]
        for r in rules:
            if r["type"] == "pull_request":
                r["parameters"]["require_extra_approval_for_unattributed_changes"] = extra_approval
                # GitHub returns parameters the payload never sets; they must not read as drift.
                r["parameters"]["allowed_merge_methods"] = ["squash"]
            if r["type"] == "required_status_checks":
                for check in r["parameters"]["required_status_checks"]:
                    check["integration_id"] = 15368
        payload["rules"] = rules
        return json.dumps(payload)

    @pytest.mark.ci
    def test_a_ruleset_matching_the_declaration_has_no_drift(self):
        assert ruleset_drift(self.REPO, self._live()) == []

    @pytest.mark.ci
    def test_a_missing_rule_and_a_changed_parameter_are_both_drift(self):
        drift = ruleset_drift(self.REPO, self._live(drop="required_status_checks", extra_approval=True))
        assert "missing rule required_status_checks" in drift
        assert any(line.startswith("pull_request:") for line in drift)

    @pytest.mark.ci
    def test_align_updates_an_active_ruleset_that_drifted(self):
        listing = MagicMock(
            stdout=json.dumps([{"id": 7, "name": "Main Branch Governance Ruleset", "enforcement": "active"}])
        )
        detail = MagicMock(stdout=self._live(drop="required_linear_history"))
        with patch("subprocess.run", side_effect=[listing, detail]):
            res = align_github_ruleset(self.REPO, dry_run=True)
        assert res.status == "dry_run"
        assert res.action == "PUT"
        assert res.drift == ("missing rule required_linear_history",)

    @pytest.mark.ci
    def test_align_leaves_an_active_ruleset_that_matches(self):
        listing = MagicMock(
            stdout=json.dumps([{"id": 7, "name": "Main Branch Governance Ruleset", "enforcement": "active"}])
        )
        detail = MagicMock(stdout=self._live())
        with patch("subprocess.run", side_effect=[listing, detail]) as run:
            res = align_github_ruleset(self.REPO)
        assert res.status == "already_active"
        assert run.call_count == 2


# ---------------------------------------------------------------------------
# align_agents_md — append only when genuinely absent
# ---------------------------------------------------------------------------


def test_align_agents_md_creates_a_missing_file(tmp_path: pathlib.Path):
    res = align_agents_md(tmp_path)
    assert res.status == "created"
    assert AGENTS_CONVENTIONS_HEADING in (tmp_path / "AGENTS.md").read_text(encoding="utf-8")


def test_align_agents_md_appends_when_the_section_is_absent(tmp_path: pathlib.Path):
    (tmp_path / "AGENTS.md").write_text("# thing\n\nJust a description.\n", encoding="utf-8")
    res = align_agents_md(tmp_path)
    assert res.status == "appended"
    assert (tmp_path / "AGENTS.md").read_text(encoding="utf-8").count("Repository Conventions") == 1


def test_align_agents_md_leaves_a_divergent_section_alone(tmp_path: pathlib.Path):
    """The regression. A rewritten section must not have the expected block appended.

    Previously the condition also required the string `TODO.md`, so a repo that
    reworded rule 6 looked *absent* rather than *divergent* and ended up with two
    contradictory conventions sections.
    """
    own = textwrap.dedent(
        """\
        # thing

        A description.

        ## 🛑 Repository Conventions & Workflow Policy

        1. **Squash Merge Only**: yes.
        2. **Our Own Rule**: something this repo decided.
        """
    )
    agents = tmp_path / "AGENTS.md"
    agents.write_text(own, encoding="utf-8")

    res = align_agents_md(tmp_path)

    assert res.status == "divergent"
    after = agents.read_text(encoding="utf-8")
    assert after == own, "a divergent section must be left byte-identical"
    assert after.count("Repository Conventions & Workflow Policy") == 1


def test_align_agents_md_is_idempotent_on_the_expected_block(tmp_path: pathlib.Path):
    (tmp_path / "AGENTS.md").write_text(f"# thing\n\nA description.\n\n{EXPECTED_AGENTS_CONVENTIONS}", encoding="utf-8")
    assert align_agents_md(tmp_path).status == "already_configured"


def test_align_agents_md_dry_run_writes_nothing(tmp_path: pathlib.Path):
    agents = tmp_path / "AGENTS.md"
    agents.write_text("# thing\n\nA description.\n", encoding="utf-8")
    res = align_agents_md(tmp_path, dry_run=True)
    assert res.status == "appended"
    assert "Repository Conventions" not in agents.read_text(encoding="utf-8")


def test_sync_policies_rejects_a_misshapen_config(tmp_path: pathlib.Path):
    cfg = tmp_path / "repo_policies.json"
    cfg.write_text(json.dumps({"profiles": ["not", "a", "mapping"]}), encoding="utf-8")
    result = runner.invoke(app, ["sync-policies", "--config", str(cfg)])
    assert result.exit_code == 1
    assert "Invalid policy config" in result.output


def test_sync_policies_walks_declared_profiles(tmp_path: pathlib.Path, monkeypatch: pytest.MonkeyPatch):
    cfg = tmp_path / "repo_policies.json"
    cfg.write_text(
        json.dumps({"profiles": {"public_open_source": {"repos": ["absent-repo"], "policies": ["ai_policy"]}}}),
        encoding="utf-8",
    )
    monkeypatch.chdir(tmp_path)
    result = runner.invoke(app, ["sync-policies", "--config", str(cfg), "--dry-run"])
    assert result.exit_code == 0, result.output
    assert "Skipping absent-repo" in result.output


def test_sync_policies_rejects_malformed_json(tmp_path: pathlib.Path):
    cfg = tmp_path / "repo_policies.json"
    cfg.write_text("{not json", encoding="utf-8")
    result = runner.invoke(app, ["sync-policies", "--config", str(cfg)])
    assert result.exit_code == 1
    assert "Invalid policy config" in result.output


def test_verify_pr_checks_always_targets_the_resolved_repo():
    with (
        patch("rig.repo_governance.cli_triage.get_gh_repo_name", return_value=None),
        patch("subprocess.run") as mock_run,
    ):
        mock_run.return_value.returncode = 0
        mock_run.return_value.stdout = "[]"
        runner.invoke(app, ["verify-pr-checks", "123"])
    checks_calls = [c for c in mock_run.call_args_list if "checks" in c.args[0]]
    assert len(checks_calls) == 1
    cmd = checks_calls[0].args[0]
    assert cmd[cmd.index("--repo") + 1] == "rtkelly13/shared-utilities"


def test_audit_with_no_repositories_fails():
    """`--org rtkelly-labs` with no clones once printed "All 0 repositories are fully compliant"."""
    with patch("rig.repo_governance.cli_repo_checks.resolve_target_directories", return_value=[]):
        result = runner.invoke(app, ["audit", "--org", "rtkelly-labs"])
    assert result.exit_code == 1
    assert "no repositories found" in result.output
