"""Cross-Repo Issue Triage Dashboard Engine.

Scans and buckets open GitHub issues across repositories into actionable categories:
- Needs Triage (0 comments and no type:* label)
- Active Bugs (issues labeled type: bug)
- Community / Good First Issue (issues labeled good first issue or help wanted)
- Stale Waiting on Repro (issues labeled status: needs-repro with no activity > 14 days)
"""

from __future__ import annotations

import datetime
import json
import subprocess
from enum import StrEnum
from typing import Any, cast

from pydantic import BaseModel, Field


class TriageBucket(StrEnum):
    NEEDS_TRIAGE = "needs_triage"
    ACTIVE_BUGS = "active_bugs"
    COMMUNITY = "community"
    STALE_REPRO = "stale_repro"
    OTHER = "other"


class IssueItem(BaseModel):
    repo: str
    number: int
    title: str
    url: str
    author: str = ""
    created_at: datetime.datetime | None = None
    updated_at: datetime.datetime | None = None
    comments_count: int = 0
    labels: list[str] = Field(default_factory=list[str])

    @property
    def short_ref(self) -> str:
        return f"{self.repo}#{self.number}"


class TriageDashboard(BaseModel):
    total_issues: int = 0
    needs_triage: list[IssueItem] = Field(default_factory=list[IssueItem])
    active_bugs: list[IssueItem] = Field(default_factory=list[IssueItem])
    community: list[IssueItem] = Field(default_factory=list[IssueItem])
    stale_repro: list[IssueItem] = Field(default_factory=list[IssueItem])
    other: list[IssueItem] = Field(default_factory=list[IssueItem])


def parse_datetime(val: str | None) -> datetime.datetime | None:
    if not val:
        return None
    try:
        if val.endswith("Z"):
            val = val[:-1] + "+00:00"
        return datetime.datetime.fromisoformat(val)
    except Exception:
        return None


def categorize_issue(
    issue: IssueItem,
    *,
    now: datetime.datetime | None = None,
    stale_days: int = 14,
) -> TriageBucket:
    """Categorizes an issue into one of the four triage buckets (or other)."""
    current_time = now or datetime.datetime.now(datetime.UTC)
    label_names = {lbl.lower() for lbl in issue.labels}

    # 1. Stale Waiting on Repro: labeled 'status: needs-repro' and no update for > stale_days
    if ("status: needs-repro" in label_names or "needs-repro" in label_names) and issue.updated_at:
        delta = current_time - issue.updated_at
        if delta.days >= stale_days:
            return TriageBucket.STALE_REPRO

    # 2. Active Bugs: labeled 'type: bug' or 'bug'
    if "type: bug" in label_names or "bug" in label_names:
        return TriageBucket.ACTIVE_BUGS

    # 3. Community: labeled 'good first issue' or 'help wanted'
    if "good first issue" in label_names or "help wanted" in label_names:
        return TriageBucket.COMMUNITY

    # 4. Needs Triage: 0 comments and no 'type:*' label
    has_type_label = any(lbl.startswith("type:") or lbl.startswith("type/") for lbl in label_names)
    if issue.comments_count == 0 and not has_type_label:
        return TriageBucket.NEEDS_TRIAGE

    return TriageBucket.OTHER


def fetch_repo_issues(repo_name: str, label: str | None = None) -> list[IssueItem]:
    """Fetches open issues for a given repository via the GitHub CLI."""
    cmd = [
        "gh",
        "issue",
        "list",
        "--repo",
        repo_name,
        "--state",
        "open",
        "--limit",
        "100",
        "--json",
        "number,title,url,author,createdAt,updatedAt,comments,labels",
    ]
    if label:
        cmd.extend(["--label", label])

    try:
        res = subprocess.run(
            cmd,
            capture_output=True,
            text=True,
            check=True,
        )
        raw_json = json.loads(res.stdout)
        if not isinstance(raw_json, list):
            return []
        raw_list: list[dict[str, Any]] = [x for x in cast("list[Any]", raw_json) if isinstance(x, dict)]
        items: list[IssueItem] = []
        for raw in raw_list:
            author_val: Any = raw.get("author")
            author_login = ""
            if isinstance(author_val, dict):
                val: Any = cast("dict[str, Any]", author_val).get("login")
                if isinstance(val, str):
                    author_login = val
            elif isinstance(author_val, str):
                author_login = author_val

            labels_raw: Any = raw.get("labels")
            label_names: list[str] = []
            if isinstance(labels_raw, list):
                for lbl in cast("list[Any]", labels_raw):
                    if isinstance(lbl, dict):
                        name_val: Any = cast("dict[str, Any]", lbl).get("name")
                        if isinstance(name_val, str):
                            label_names.append(name_val)

            comments_val: Any = raw.get("comments")
            comments_count = len(cast("list[Any]", comments_val)) if isinstance(comments_val, list) else 0

            num_val: Any = raw.get("number")
            number = int(num_val) if isinstance(num_val, (int, float, str)) and str(num_val).isdigit() else 0
            title_val: Any = raw.get("title")
            title = str(title_val) if title_val is not None else ""
            url_val: Any = raw.get("url")
            url = str(url_val) if url_val is not None else ""
            created_at_val: Any = raw.get("createdAt")
            created_at_str = str(created_at_val) if isinstance(created_at_val, str) else None
            updated_at_val: Any = raw.get("updatedAt")
            updated_at_str = str(updated_at_val) if isinstance(updated_at_val, str) else None

            items.append(
                IssueItem(
                    repo=repo_name,
                    number=number,
                    title=title,
                    url=url,
                    author=author_login,
                    created_at=parse_datetime(created_at_str),
                    updated_at=parse_datetime(updated_at_str),
                    comments_count=comments_count,
                    labels=label_names,
                )
            )
        return items
    except Exception:
        return []


def build_triage_dashboard(
    issues: list[IssueItem],
    *,
    now: datetime.datetime | None = None,
    stale_days: int = 14,
) -> TriageDashboard:
    """Groups issues into the TriageDashboard buckets."""
    dashboard = TriageDashboard(total_issues=len(issues))
    for issue in issues:
        bucket = categorize_issue(issue, now=now, stale_days=stale_days)
        if bucket == TriageBucket.NEEDS_TRIAGE:
            dashboard.needs_triage.append(issue)
        elif bucket == TriageBucket.ACTIVE_BUGS:
            dashboard.active_bugs.append(issue)
        elif bucket == TriageBucket.COMMUNITY:
            dashboard.community.append(issue)
        elif bucket == TriageBucket.STALE_REPRO:
            dashboard.stale_repro.append(issue)
        else:
            dashboard.other.append(issue)
    return dashboard
