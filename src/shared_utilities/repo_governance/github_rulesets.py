from __future__ import annotations

import json
import pathlib
import subprocess
import sys
from typing import Any

from shared_utilities.repo_governance.check_names import (
    discover_pr_check_names,
    lint_check_name,
)
from shared_utilities.repo_governance.policy_config import load_policy_config


def _compat(name: str, fallback: Any) -> Any:
    mod = sys.modules.get("shared_utilities.repo_governance.align_repo_conventions")
    if mod is not None and hasattr(mod, name):
        val = getattr(mod, name)
        if val is not fallback:
            return val
    return fallback


# Required status check names, per repository.
#
# These are GitHub Actions *job* names — the check name is the job's `name:`, falling back to its
# job id — and they must name a job in a workflow that triggers on `pull_request`. A required check
# that no job reports is not a no-op: the ruleset is applied with `enforcement: active`, so every
# pull request in that repo blocks forever on "N of N required status checks are expected", with
# nothing anywhere naming the checks it is waiting for.
#
# So an entry here is a claim about what the repo's workflows actually do. Standardising a repo onto
# `build` / `pr-title` means renaming its jobs and updating its entry *in the same change* — flipping
# this map first brings the repo down until the workflows catch up.
REPO_REQUIRED_CHECKS_MAP: dict[str, list[str]] = {
    "rtkelly13/shared-utilities": ["ci"],
    "rtkelly13/design-system": ["ci"],
    "rtkelly13/blog": ["pr-checks"],
    "rtkelly13/ynab-budget-companion": ["ci"],
    "rtkelly13/the-vault-system": ["ci"],
    "rtkelly13/mermaid-toolkit": ["pr-checks"],
    "rtkelly13/blobflags": ["build"],
    "Resultful/Resultful": ["build"],
    "rtkelly13/ProceduralGeneration3DMazes": ["test"],
    # Standardised: these repos declare jobs named `build` and `pr-title`.
    "rtkelly13/Parquet.SourceGenerator": ["build", "pr-title"],
    "rtkelly13/Parquet.TypeProvider": ["build", "pr-title"],
    # rtkelly-labs organization mappings
    "rtkelly-labs/design-system": ["ci"],
    "rtkelly-labs/Parquet.SourceGenerator": ["build", "pr-title"],
    "rtkelly-labs/Parquet.TypeProvider": ["build", "pr-title"],
    "rtkelly-labs/mermaid-toolkit": ["pr-checks"],
}

HARDCODED_REQUIRED_CHECKS: list[str] = [
    "Lint & Typecheck",
    "Tests & Coverage",
]


def get_required_checks_for_repo(repo_name: str) -> list[str]:
    """Returns required status check names for a target repository.

    An unregistered repo falls back to this project's own check names, which is only correct for a
    repo shaped like this one. Enforcing that fallback against, say, a .NET or Node repo makes it
    permanently unmergeable. Register a repo above before enforcing against it.
    """
    if repo_name in REPO_REQUIRED_CHECKS_MAP:
        return REPO_REQUIRED_CHECKS_MAP[repo_name]
    cfg = _compat("load_policy_config", load_policy_config)()
    checks = cfg.required_checks(repo_name)
    if checks:
        return list(checks)
    return REPO_REQUIRED_CHECKS_MAP.get(repo_name, ["Lint & Typecheck", "Tests & Coverage"])


def build_ruleset_payload(repo_name: str) -> dict[str, Any]:
    """Dynamically builds Main Branch Governance Ruleset payload with repo-specific required checks."""
    req_checks = _compat("get_required_checks_for_repo", get_required_checks_for_repo)(repo_name)
    return {
        "name": "Main Branch Governance Ruleset",
        "target": "branch",
        "enforcement": "active",
        "conditions": {"ref_name": {"include": ["refs/heads/main"], "exclude": []}},
        "rules": [
            {"type": "deletion"},
            {"type": "non_fast_forward"},
            {"type": "required_linear_history"},
            {
                "type": "pull_request",
                "parameters": {
                    "required_approving_review_count": 0,
                    "dismiss_stale_reviews_on_push": True,
                    "require_code_owner_review": False,
                    "require_last_push_approval": False,
                    "required_review_thread_resolution": True,
                    # State every parameter: GitHub defaults anything omitted, so an undeclared one
                    # is reset on every `enforce`. This one made design-system#69 unmergeable by
                    # anyone with all checks green — see docs/repo-governance.md.
                    "require_extra_approval_for_unattributed_changes": False,
                },
            },
            {
                "type": "required_status_checks",
                "parameters": {
                    "strict_required_status_checks_policy": True,
                    "required_status_checks": [{"context": c} for c in req_checks],
                },
            },
        ],
    }


def inspect_repo_settings(repo_name: str) -> dict[str, Any]:
    """Inspects current GitHub repo settings via gh CLI."""
    try:
        res = subprocess.run(
            ["gh", "api", f"repos/{repo_name}"],
            capture_output=True,
            text=True,
            check=True,
        )
        data = json.loads(res.stdout)

        delete_on_merge = data.get("delete_branch_on_merge", False)
        squash_only = (
            data.get("allow_squash_merge") is True
            and data.get("allow_merge_commit") is False
            and data.get("allow_rebase_merge") is False
        )

        auto_merge = data.get("allow_auto_merge", False)
        # GitHub silently ignores allow_auto_merge on private repos under Free plans
        # (auto-merge requires branch protection, which is Pro-only for private repos).
        auto_merge_ok = auto_merge or data.get("private", False)

        is_aligned = delete_on_merge and squash_only and auto_merge_ok
        return {
            "delete_on_merge": delete_on_merge,
            "squash_only": squash_only,
            "auto_merge": auto_merge,
            "is_aligned": is_aligned,
            "raw": data,
        }
    except Exception as e:
        return {"error": str(e), "is_aligned": False}


def align_github_repo_settings(repo_name: str, dry_run: bool = False) -> dict[str, Any]:
    """Applies repo settings via gh repo edit (squash merge only, delete branch on merge, auto-merge)."""
    cmd = [
        "gh",
        "repo",
        "edit",
        repo_name,
        "--delete-branch-on-merge=true",
        "--enable-auto-merge=true",
        "--enable-squash-merge=true",
        "--enable-merge-commit=false",
        "--enable-rebase-merge=false",
    ]
    if dry_run:
        return {"status": "dry_run", "command": " ".join(cmd)}

    try:
        subprocess.run(cmd, capture_output=True, text=True, check=True)
        return {"status": "success", "repo": repo_name}
    except subprocess.CalledProcessError as e:
        return {"status": "error", "error": e.stderr.strip()}


def inspect_branch_protection(repo_name: str, branch: str = "main", allow_force_pushes: bool = True) -> dict[str, Any]:
    """Inspects current branch protection settings via gh api."""
    try:
        res = subprocess.run(
            ["gh", "api", f"repos/{repo_name}/branches/{branch}/protection"], capture_output=True, text=True, check=True
        )
        data = json.loads(res.stdout)

        linear_history = data.get("required_linear_history", {}).get("enabled", False)
        reviews_enforced = "required_pull_request_reviews" in data
        force_pushes_allowed = data.get("allow_force_pushes", {}).get("enabled", False)
        raw_checks: list[Any] = data.get("required_status_checks", {}).get("contexts") or []
        actual_checks: list[str] = [str(c) for c in raw_checks]
        expected_checks = _compat("get_required_checks_for_repo", get_required_checks_for_repo)(repo_name)
        checks_enforced = set(expected_checks).issubset(set(actual_checks))

        is_aligned = (
            linear_history and reviews_enforced and checks_enforced and (force_pushes_allowed == allow_force_pushes)
        )
        return {
            "linear_history": linear_history,
            "reviews_enforced": reviews_enforced,
            "checks_enforced": checks_enforced,
            "required_checks": actual_checks,
            "force_pushes_allowed": force_pushes_allowed,
            "is_aligned": is_aligned,
            "raw": data,
        }
    except subprocess.CalledProcessError as e:
        if "Upgrade to GitHub Pro or make this repository public" in e.stderr:
            return {
                "linear_history": False,
                "reviews_enforced": False,
                "force_pushes_allowed": False,
                "is_aligned": True,
                "status": "N/A (Private Repo - Setup via Web UI)",
                "url": f"https://github.com/{repo_name}/settings/branches",
            }
        return {"linear_history": False, "reviews_enforced": False, "force_pushes_allowed": False, "is_aligned": False}


def align_branch_protection(
    repo_name: str, branch: str = "main", allow_force_pushes: bool = True, dry_run: bool = False
) -> dict[str, Any]:
    """Applies branch protection payload (blocking direct pushes, enforcing linear history)."""
    payload = {
        "required_status_checks": {
            "strict": True,
            "contexts": _compat("get_required_checks_for_repo", get_required_checks_for_repo)(repo_name),
        },
        "enforce_admins": False,
        "required_pull_request_reviews": {
            "dismiss_stale_reviews": True,
            "require_code_owner_reviews": False,
            "required_approving_review_count": 0,
        },
        "restrictions": None,
        "required_linear_history": True,
        "allow_force_pushes": allow_force_pushes,
        "allow_deletions": False,
        "required_conversation_resolution": True,
    }

    if dry_run:
        return {"status": "dry_run", "branch": branch, "payload": payload}

    try:
        subprocess.run(
            ["gh", "api", "-X", "PUT", f"repos/{repo_name}/branches/{branch}/protection", "--input", "-"],
            input=json.dumps(payload),
            capture_output=True,
            text=True,
            check=True,
        )
        return {"status": "success", "branch": branch}
    except subprocess.CalledProcessError as e:
        if "Upgrade to GitHub Pro or make this repository public" in e.stderr:
            return {
                "status": "manual_setup_required (Web UI)",
                "branch": branch,
                "url": f"https://github.com/{repo_name}/settings/branches",
            }
        return {"status": "error", "error": e.stderr.strip()}


def inspect_check_names(repo_path: pathlib.Path, repo_name: str) -> dict[str, Any]:
    """Checks a repo's required check names against its workflows on disk, and against the lexicon.

    `missing` is drift — a required name no `pull_request` job declares — and is an error.
    `warnings` is shape — a name that breaks the lexicon — and is advisory.
    See docs/repo-governance.md.
    """
    required = _compat("get_required_checks_for_repo", get_required_checks_for_repo)(repo_name)
    declared = discover_pr_check_names(repo_path)
    # An unregistered repo silently inherits this project's own check names, which fits only a repo
    # shaped like this one. That fallback hid two broken repos; reported explicitly now.
    registered = repo_name in REPO_REQUIRED_CHECKS_MAP

    if not declared:
        return {
            "status": "no_pr_workflows",
            "required": required,
            "declared": {},
            "missing": [],
            "warnings": {},
            "registered": registered,
            # Nothing to compare against, so this cannot be called drift. A repo with no
            # PR-triggered workflow at all is a separate problem from a misnamed check.
            "is_aligned": True,
        }

    missing = [name for name in required if name not in declared]
    warnings = {name: lint_check_name(name) for name in required}
    warnings = {name: warns for name, warns in warnings.items() if warns}

    return {
        "status": "drift" if missing else ("warn" if warnings else "aligned"),
        "required": required,
        "declared": declared,
        "missing": missing,
        "warnings": warnings,
        "registered": registered,
        "is_aligned": not missing,
    }


def inspect_github_ruleset(repo_name: str) -> dict[str, Any]:
    """Inspects if Main Branch Governance Ruleset exists and is active on GitHub."""
    try:
        res = subprocess.run(["gh", "api", f"repos/{repo_name}/rulesets"], capture_output=True, text=True, check=True)
        rulesets = json.loads(res.stdout)
        for r in rulesets:
            if r.get("name") == "Main Branch Governance Ruleset" and r.get("enforcement") == "active":
                return {"status": "ACTIVE", "is_aligned": True, "id": r.get("id")}
        return {"status": "MISSING", "is_aligned": False}
    except subprocess.CalledProcessError as e:
        if "Upgrade to GitHub Pro or make this repository public" in e.stderr:
            return {"status": "N/A (Private Repo)", "is_aligned": True}
        return {"status": "error", "is_aligned": False}


def align_github_ruleset(repo_name: str, dry_run: bool = False) -> dict[str, Any]:
    """Applies or updates Main Branch Governance Ruleset via gh api."""
    existing = _compat("inspect_github_ruleset", inspect_github_ruleset)(repo_name)
    if existing.get("status") == "ACTIVE":
        return {"status": "already_active"}
    if existing.get("status") == "N/A (Private Repo)":
        return {"status": "skipped (private repo restriction)"}

    cmd_type = "POST"
    api_endpoint = f"repos/{repo_name}/rulesets"
    if existing.get("id"):
        cmd_type = "PUT"
        api_endpoint = f"repos/{repo_name}/rulesets/{existing['id']}"

    if dry_run:
        return {"status": "dry_run", "action": cmd_type}

    try:
        subprocess.run(
            ["gh", "api", "-X", cmd_type, api_endpoint, "--input", "-"],
            input=json.dumps(_compat("build_ruleset_payload", build_ruleset_payload)(repo_name)),
            capture_output=True,
            text=True,
            check=True,
        )
        return {"status": "success", "ruleset": "Main Branch Governance Ruleset"}
    except subprocess.CalledProcessError as e:
        if "Upgrade to GitHub Pro or make this repository public" in e.stderr:
            return {"status": "skipped (private repo restriction)"}
        return {"status": "error", "error": e.stderr.strip()}
