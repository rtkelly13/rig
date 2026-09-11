"""Cross-Repo Pull Request Triage and Automation Engine.

Evaluates open pull requests across repositories against required CI checks and merge state:
- READY: Mergeable, mergeStateStatus is CLEAN, all required checks passing.
- BEHIND: Mergeable, mergeStateStatus is BEHIND (or clean but behind main branch tip).
- BLOCKED: Failing checks, merge conflicts (DIRTY), draft, or blocked by ruleset.
- PENDING: CI jobs currently queued or in-flight.
- STALE: No activity / updates in > 14 days.

Automated Batch Actions:
- --update-behind: Calls `gh pr update-branch` on PRs in the BEHIND bucket.
- --merge-ready: Squash-merges PRs in the READY bucket and deletes feature branch.
"""

from __future__ import annotations

import datetime
import json
import subprocess
from enum import StrEnum
from typing import Any, cast

from pydantic import BaseModel, Field


class PRBucket(StrEnum):
    READY = "ready"
    BEHIND = "behind"
    BLOCKED = "blocked"
    PENDING = "pending"
    STALE = "stale"
    OTHER = "other"


class PRItem(BaseModel):
    repo: str
    number: int
    title: str
    url: str
    head_branch: str
    base_branch: str = "main"
    author: str = ""
    is_draft: bool = False
    mergeable: str = ""  # MERGEABLE, CONFLICTING, UNKNOWN
    merge_state_status: str = ""  # CLEAN, BEHIND, BLOCKED, DIRTY, DRAFT, UNSTABLE, HAS_HOOKS
    updated_at: datetime.datetime | None = None
    passed_checks: list[str] = Field(default_factory=list[str])
    failed_checks: list[str] = Field(default_factory=list[str])
    pending_checks: list[str] = Field(default_factory=list[str])
    missing_required_checks: list[str] = Field(default_factory=list[str])

    @property
    def short_ref(self) -> str:
        return f"{self.repo}#{self.number}"


class PRTriageDashboard(BaseModel):
    total_prs: int = 0
    ready: list[PRItem] = Field(default_factory=list[PRItem])
    behind: list[PRItem] = Field(default_factory=list[PRItem])
    blocked: list[PRItem] = Field(default_factory=list[PRItem])
    pending: list[PRItem] = Field(default_factory=list[PRItem])
    stale: list[PRItem] = Field(default_factory=list[PRItem])


def parse_datetime(val: str | None) -> datetime.datetime | None:
    if not val:
        return None
    try:
        if val.endswith("Z"):
            val = val[:-1] + "+00:00"
        return datetime.datetime.fromisoformat(val)
    except Exception:
        return None


def categorize_pr(
    pr: PRItem,
    *,
    now: datetime.datetime | None = None,
    stale_days: int = 14,
) -> PRBucket:
    """Categorizes a pull request into its operational triage bucket."""
    current_time = now or datetime.datetime.now(datetime.UTC)

    # 1. Draft is blocked
    if pr.is_draft:
        return PRBucket.BLOCKED

    # 2. Failing required checks or conflicts
    if pr.failed_checks or pr.missing_required_checks or pr.mergeable == "CONFLICTING":
        return PRBucket.BLOCKED
    if pr.merge_state_status in ("DIRTY", "BLOCKED"):
        return PRBucket.BLOCKED

    # 3. Pending required checks
    if pr.pending_checks:
        return PRBucket.PENDING

    # 4. Behind main
    if pr.merge_state_status == "BEHIND":
        return PRBucket.BEHIND

    # 5. Ready to merge: mergeable and CLEAN
    if pr.merge_state_status == "CLEAN" and not pr.pending_checks and not pr.failed_checks:
        return PRBucket.READY

    # 6. Stale check if not ready/pending
    if pr.updated_at:
        delta = current_time - pr.updated_at
        if delta.days >= stale_days:
            return PRBucket.STALE

    return PRBucket.OTHER


def fetch_repo_prs(repo_name: str) -> list[PRItem]:
    """Fetches open PRs for a given repository via the GitHub CLI and evaluates check states."""
    cmd = [
        "gh",
        "pr",
        "list",
        "--repo",
        repo_name,
        "--state",
        "open",
        "--limit",
        "50",
        "--json",
        "number,title,url,headRefName,baseRefName,author,isDraft,mergeable,mergeStateStatus,updatedAt,statusCheckRollup",
    ]
    try:
        res = subprocess.run(cmd, capture_output=True, text=True, check=True)
        raw_json = json.loads(res.stdout)
        if not isinstance(raw_json, list):
            return []

        from shared_utilities.repo_governance.align_repo_conventions import (
            get_required_checks_for_repo,
        )

        required_checks = set(get_required_checks_for_repo(repo_name))
        prs: list[PRItem] = []

        raw_list: list[dict[str, Any]] = [x for x in cast("list[Any]", raw_json) if isinstance(x, dict)]
        for raw in raw_list:
            author_val: Any = raw.get("author")
            author_login = ""
            if isinstance(author_val, dict):
                val: Any = cast("dict[str, Any]", author_val).get("login")
                if isinstance(val, str):
                    author_login = val
            elif isinstance(author_val, str):
                author_login = author_val

            status_rollup: Any = raw.get("statusCheckRollup")
            passed_checks: list[str] = []
            failed_checks: list[str] = []
            pending_checks: list[str] = []
            reported_checks: set[str] = set()

            if isinstance(status_rollup, list):
                for chk in cast("list[Any]", status_rollup):
                    if not isinstance(chk, dict):
                        continue
                    chk_dict = cast("dict[str, Any]", chk)
                    name_val: Any = chk_dict.get("name") or chk_dict.get("context")
                    name = str(name_val) if name_val is not None else ""
                    if not name:
                        continue
                    reported_checks.add(name)

                    status = str(chk_dict.get("status") or "")
                    conclusion = str(chk_dict.get("conclusion") or "")
                    state = str(chk_dict.get("state") or "")

                    if conclusion in ("SUCCESS", "NEUTRAL") or state == "SUCCESS":
                        passed_checks.append(name)
                    elif conclusion in ("FAILURE", "TIMED_OUT", "ACTION_REQUIRED") or state in ("FAILURE", "ERROR"):
                        failed_checks.append(name)
                    elif status in ("IN_PROGRESS", "QUEUED", "WAITING", "PENDING") or state == "PENDING":
                        pending_checks.append(name)

            missing_reqs = [req for req in required_checks if req not in reported_checks]

            num_val: Any = raw.get("number")
            number = int(num_val) if isinstance(num_val, (int, float, str)) and str(num_val).isdigit() else 0
            title_val: Any = raw.get("title")
            title = str(title_val) if title_val is not None else ""
            url_val: Any = raw.get("url")
            url = str(url_val) if url_val is not None else ""
            head_val: Any = raw.get("headRefName")
            head_branch = str(head_val) if head_val is not None else ""
            base_val: Any = raw.get("baseRefName")
            base_branch = str(base_val) if base_val is not None else "main"
            draft_val: Any = raw.get("isDraft")
            is_draft = bool(draft_val) if isinstance(draft_val, bool) else False
            mergeable_val: Any = raw.get("mergeable")
            mergeable = str(mergeable_val) if mergeable_val is not None else ""
            status_val: Any = raw.get("mergeStateStatus")
            merge_state_status = str(status_val) if status_val is not None else ""
            updated_at_val: Any = raw.get("updatedAt")
            updated_at_str = str(updated_at_val) if isinstance(updated_at_val, str) else None

            prs.append(
                PRItem(
                    repo=repo_name,
                    number=number,
                    title=title,
                    url=url,
                    head_branch=head_branch,
                    base_branch=base_branch,
                    author=author_login,
                    is_draft=is_draft,
                    mergeable=mergeable,
                    merge_state_status=merge_state_status,
                    updated_at=parse_datetime(updated_at_str),
                    passed_checks=passed_checks,
                    failed_checks=failed_checks,
                    pending_checks=pending_checks,
                    missing_required_checks=missing_reqs,
                )
            )
        return prs
    except Exception:
        return []


def build_pr_triage_dashboard(
    prs: list[PRItem],
    *,
    now: datetime.datetime | None = None,
    stale_days: int = 14,
) -> PRTriageDashboard:
    """Groups PR items into their respective triage dashboard buckets."""
    dashboard = PRTriageDashboard(total_prs=len(prs))
    for pr in prs:
        bucket = categorize_pr(pr, now=now, stale_days=stale_days)
        if bucket == PRBucket.READY:
            dashboard.ready.append(pr)
        elif bucket == PRBucket.BEHIND:
            dashboard.behind.append(pr)
        elif bucket == PRBucket.BLOCKED:
            dashboard.blocked.append(pr)
        elif bucket == PRBucket.PENDING:
            dashboard.pending.append(pr)
        elif bucket == PRBucket.STALE:
            dashboard.stale.append(pr)
    return dashboard


def update_behind_pr(pr: PRItem) -> tuple[bool, str]:
    """Updates a PR branch with latest main via GitHub CLI."""
    cmd = ["gh", "pr", "update-branch", str(pr.number), "--repo", pr.repo]
    res = subprocess.run(cmd, capture_output=True, text=True)
    if res.returncode == 0:
        return True, f"Successfully updated branch for {pr.short_ref}"
    return False, f"Failed to update branch for {pr.short_ref}: {res.stderr.strip()}"


def merge_ready_pr(pr: PRItem) -> tuple[bool, str]:
    """Squash-merges a ready PR and deletes its branch."""
    cmd = [
        "gh",
        "pr",
        "merge",
        str(pr.number),
        "--repo",
        pr.repo,
        "--squash",
        "--delete-branch",
    ]
    res = subprocess.run(cmd, capture_output=True, text=True)
    if res.returncode == 0:
        return True, f"Successfully merged {pr.short_ref} and deleted branch"
    return False, f"Failed to merge {pr.short_ref}: {res.stderr.strip()}"
