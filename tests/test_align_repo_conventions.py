import json
import pathlib
import subprocess
from unittest.mock import MagicMock, patch

from typer.testing import CliRunner

from shared_utilities.repo_governance.align_repo_conventions import (
    align_branch_protection,
    align_github_repo_settings,
    align_npmrc,
    app,
    get_gh_repo_name,
    get_required_checks_for_repo,
    inspect_branch_protection,
    inspect_npmrc,
    inspect_repo_exists,
    inspect_repo_settings,
)

runner = CliRunner()


def test_inspect_repo_exists_success(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch("subprocess.run") as mock_run,
    ):
        mock_run.return_value = MagicMock(stdout="rtkelly13/test-repo\n", returncode=0)
        res = inspect_repo_exists(tmp_path)
        assert res["exists"] is True
        assert res["status"] == "EXISTS"
        assert res["repo_name"] == "rtkelly13/test-repo"


def test_inspect_repo_exists_missing_local(tmp_path: pathlib.Path):
    res = inspect_repo_exists(tmp_path)
    assert res["exists"] is False
    assert res["status"] == "MISSING_LOCAL"


def test_inspect_repo_exists_not_linked(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with patch("shared_utilities.repo_governance.align_repo_conventions.get_gh_repo_name", return_value=None):
        res = inspect_repo_exists(tmp_path)
        assert res["exists"] is False
        assert res["status"] == "NOT_LINKED_TO_GITHUB"


def test_inspect_repo_exists_not_found_on_github(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    err = subprocess.CalledProcessError(1, "gh", stderr="Could not resolve")
    with (
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.get_gh_repo_name",
            return_value="rtkelly13/nonexistent",
        ),
        patch("subprocess.run", side_effect=err),
    ):
        res = inspect_repo_exists(tmp_path)
        assert res["exists"] is False
        assert res["status"] == "NOT_FOUND_ON_GITHUB"


def test_get_gh_repo_name_success(tmp_path: pathlib.Path):
    with patch("subprocess.run") as mock_run:
        mock_run.return_value = MagicMock(stdout="rtkelly13/design-system\n")
        repo_name = get_gh_repo_name(tmp_path)
        assert repo_name == "rtkelly13/design-system"


def test_get_gh_repo_name_failure(tmp_path: pathlib.Path):
    with patch("subprocess.run", side_effect=Exception("gh command failed")):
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
        assert res["is_aligned"] is True
        assert res["delete_on_merge"] is True
        assert res["squash_only"] is True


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
        assert res["is_aligned"] is False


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
        assert res["is_aligned"] is True
        assert res["linear_history"] is True
        assert res["reviews_enforced"] is True
        assert res["checks_enforced"] is True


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
        assert res["checks_enforced"] is False
        assert res["is_aligned"] is False


def test_inspect_branch_protection_missing():
    err = subprocess.CalledProcessError(1, ["gh"], stderr="404 Not Found")
    with patch("subprocess.run", side_effect=err):
        res = inspect_branch_protection("rtkelly13/design-system", "main")
        assert res["is_aligned"] is False


def test_inspect_branch_protection_private_repo():
    err = subprocess.CalledProcessError(1, ["gh"], stderr="Upgrade to GitHub Pro or make this repository public")
    with patch("subprocess.run", side_effect=err):
        res = inspect_branch_protection("rtkelly13/shared-utilities", "main")
        assert res["is_aligned"] is True
        assert res["status"] == "N/A (Private Repo - Setup via Web UI)"
        assert res["url"] == "https://github.com/rtkelly13/shared-utilities/settings/branches"


def test_align_github_repo_settings_execution():
    with patch("subprocess.run") as mock_run:
        res = align_github_repo_settings("rtkelly13/design-system", dry_run=False)
        assert res["status"] == "success"
        mock_run.assert_called_once()


def test_align_github_repo_settings_dry_run():
    res = align_github_repo_settings("rtkelly13/design-system", dry_run=True)
    assert res["status"] == "dry_run"
    assert "gh repo edit" in res["command"]


def test_align_branch_protection_execution():
    with patch("subprocess.run") as mock_run:
        res = align_branch_protection("rtkelly13/design-system", "main", dry_run=False)
        assert res["status"] == "success"
        mock_run.assert_called_once()


def test_align_branch_protection_dry_run():
    res = align_branch_protection("rtkelly13/design-system", "main", dry_run=True)
    assert res["status"] == "dry_run"
    assert res["branch"] == "main"


def test_inspect_npmrc_no_package_json(tmp_path: pathlib.Path):
    res = inspect_npmrc(tmp_path)
    assert res["is_aligned"] is True
    assert "No package.json" in res["status"]


def test_inspect_npmrc_configured(tmp_path: pathlib.Path):
    (tmp_path / "package.json").write_text("{}", encoding="utf-8")
    (tmp_path / ".npmrc").write_text("@rtkelly13:registry=https://npm.pkg.github.com\n", encoding="utf-8")
    res = inspect_npmrc(tmp_path)
    assert res["is_aligned"] is True
    assert res["status"] == "CONFIGURED"


def test_inspect_npmrc_missing(tmp_path: pathlib.Path):
    (tmp_path / "package.json").write_text("{}", encoding="utf-8")
    res = inspect_npmrc(tmp_path)
    assert res["is_aligned"] is False
    assert res["status"] == "MISSING / DRIFTED"


def test_align_npmrc_creates_file(tmp_path: pathlib.Path):
    (tmp_path / "package.json").write_text("{}", encoding="utf-8")
    res = align_npmrc(tmp_path, dry_run=False)
    assert res["status"] == "aligned"
    assert (tmp_path / ".npmrc").exists()
    assert "@rtkelly13:registry=https://npm.pkg.github.com" in (tmp_path / ".npmrc").read_text(encoding="utf-8")


def test_status_command_aligned(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_repo_exists",
            return_value={"exists": True, "repo_name": "rtkelly13/test-repo", "status": "EXISTS"},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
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
    ):
        result = runner.invoke(app, ["status", str(tmp_path)])
        assert result.exit_code == 0
        assert "STATUS / PLAN" in result.output
        assert "ALIGNED" in result.output


def test_status_command_drifted(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_repo_exists",
            return_value={"exists": True, "repo_name": "rtkelly13/test-repo", "status": "EXISTS"},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_repo_settings",
            return_value={"is_aligned": False},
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
    ):
        result = runner.invoke(app, ["status", str(tmp_path)])
        assert result.exit_code == 0
        assert "DRIFTED" in result.output


def test_audit_command_success(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_repo_exists",
            return_value={"exists": True, "repo_name": "rtkelly13/test-repo", "status": "EXISTS"},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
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
    ):
        result = runner.invoke(app, ["audit", str(tmp_path)])
        assert result.exit_code == 0
        assert "FULLY COMPLIANT" in result.output


def test_audit_command_failure_when_drifted(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_repo_exists",
            return_value={"exists": True, "repo_name": "rtkelly13/test-repo", "status": "EXISTS"},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_repo_settings",
            return_value={"is_aligned": False},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_branch_protection",
            return_value={"is_aligned": False},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_npmrc",
            return_value={"status": "MISSING", "is_aligned": False},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_agents_md",
            return_value={"status": "MISSING", "is_aligned": False},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_gitignore",
            return_value={"status": "MISSING", "is_aligned": False},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.inspect_todo_md",
            return_value={"status": "MISSING", "is_aligned": False},
        ),
    ):
        result = runner.invoke(app, ["audit", str(tmp_path)])
        assert result.exit_code == 1
        assert "AUDIT FAILED" in result.output


def test_enforce_command_dry_run(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with patch(
        "shared_utilities.repo_governance.align_repo_conventions.get_gh_repo_name", return_value="rtkelly13/test-repo"
    ):
        result = runner.invoke(app, ["enforce", str(tmp_path), "--dry-run"])
        assert result.exit_code == 0
        assert "Conventions Enforcement Complete!" in result.output


def test_enforce_command_execution(tmp_path: pathlib.Path):
    (tmp_path / ".git").mkdir()
    with (
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.get_gh_repo_name",
            return_value="rtkelly13/test-repo",
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.align_github_repo_settings",
            return_value={"status": "success"},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.align_branch_protection",
            return_value={"status": "success"},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.align_git_hooks",
            return_value={"status": "success"},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.align_github_ruleset",
            return_value={"status": "success"},
        ),
        patch(
            "shared_utilities.repo_governance.align_repo_conventions.align_npmrc",
            return_value={"status": "already_configured"},
        ),
    ):
        result = runner.invoke(app, ["enforce", str(tmp_path)])
        assert result.exit_code == 0
        assert "Conventions Enforcement Complete" in result.output


def test_verify_pr_checks_all_passing():
    mock_checks = [
        {"name": "Lint & Typecheck", "state": "SUCCESS", "bucket": "pass"},
        {"name": "Tests & Coverage", "state": "SUCCESS", "bucket": "pass"},
    ]
    with patch("subprocess.run") as mock_run:
        mock_run.return_value.returncode = 0
        mock_run.return_value.stdout = json.dumps(mock_checks)
        result = runner.invoke(app, ["verify-pr-checks", "123"])
        assert result.exit_code == 0
        assert "All hardcoded required status checks passed" in result.output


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
    from shared_utilities.repo_governance.align_repo_conventions import inspect_pinned_shas

    res = inspect_pinned_shas(tmp_path)
    assert res["is_aligned"] is True
    assert res["status"] == "N/A (No Workflows)"


def test_inspect_pinned_shas_unpinned_and_aligned(tmp_path: pathlib.Path):
    from shared_utilities.repo_governance.align_repo_conventions import align_pinned_shas, inspect_pinned_shas

    wf_dir = tmp_path / ".github" / "workflows"
    wf_dir.mkdir(parents=True)
    wf_file = wf_dir / "ci.yml"
    wf_file.write_text("    uses: actions/checkout@v4\n", encoding="utf-8")

    res_before = inspect_pinned_shas(tmp_path)
    assert res_before["is_aligned"] is False
    assert "UNPINNED" in res_before["status"]

    align_res = align_pinned_shas(tmp_path, dry_run=False)
    assert align_res["status"] == "aligned"

    res_after = inspect_pinned_shas(tmp_path)
    assert res_after["is_aligned"] is True
    assert res_after["status"] == "PINNED"
    assert "11bd71901bbe5b1630ceea73d27597364c9af683" in wf_file.read_text(encoding="utf-8")


