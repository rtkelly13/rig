"""GitHub Pages and custom domain governance manager.

Audits and enforces GitHub Pages configuration, build types (workflow vs legacy),
custom domain (CNAME) assignments, and HTTPS enforcement via the GitHub API.
"""

from __future__ import annotations

import subprocess
from dataclasses import dataclass
from typing import Required, TypedDict

from pydantic import ValidationError

from shared_utilities.repo_governance.policy_config import PagesPolicy
from shared_utilities.subprocess_errors import stderr_text
from shared_utilities.typed_json import JsonObject, JsonValue, decode_json

__all__ = [
    "align_pages",
    "inspect_pages",
]


class PagesInspection(TypedDict, total=False):
    """A repo's GitHub Pages configuration against its policy."""

    enabled: Required[bool]
    cname: Required[str | None]
    build_type: Required[str | None]
    https_enforced: Required[bool]
    status: Required[str | None]
    html_url: Required[str | None]
    is_aligned: Required[bool]
    drift_reasons: Required[list[str]]
    raw: JsonObject
    error: str | None


class PagesAlignResult(TypedDict, total=False):
    """Outcome of aligning a repo's GitHub Pages with its policy."""

    status: Required[str]
    repo: Required[str]
    details: str
    action: str
    error: str
    actions: list[str]
    actions_taken: list[str]
    drift_reasons: list[str]


@dataclass(frozen=True, slots=True)
class _Pages:
    cname: str | None = None
    build_type: str | None = None
    https_enforced: bool = False
    status: str | None = None
    html_url: str | None = None


def inspect_pages(repo_name: str, expected: PagesPolicy | None = None) -> PagesInspection:
    """Inspects the current GitHub Pages configuration for *repo_name* via gh API.

    Returns a status dict detailing whether Pages is enabled, the build type,
    assigned custom domain, and whether HTTPS is enforced.
    """
    try:
        res = subprocess.run(
            ["gh", "api", f"repos/{repo_name}/pages"],
            capture_output=True,
            text=True,
            check=True,
        )
        data = decode_json(dict[str, JsonValue], res.stdout)
        pages = decode_json(_Pages, res.stdout)

        cname = pages.cname
        build_type = pages.build_type
        https_enforced = pages.https_enforced
        status = pages.status
        html_url = pages.html_url

        is_aligned = True
        drift_reasons: list[str] = []

        if expected and expected.enabled:
            if expected.build_type and build_type != expected.build_type:
                is_aligned = False
                drift_reasons.append(f"build_type is '{build_type}', expected '{expected.build_type}'")
            if expected.cname and cname != expected.cname:
                is_aligned = False
                drift_reasons.append(f"cname is '{cname}', expected '{expected.cname}'")
            if expected.https_enforced and not https_enforced:
                is_aligned = False
                drift_reasons.append("https_enforced is False, expected True")
        elif expected and not expected.enabled:
            is_aligned = False
            drift_reasons.append("Pages is enabled, expected disabled")

        return {
            "enabled": True,
            "cname": cname,
            "build_type": build_type,
            "https_enforced": https_enforced,
            "status": status,
            "html_url": html_url,
            "is_aligned": is_aligned,
            "drift_reasons": drift_reasons,
            "raw": data,
        }

    except subprocess.CalledProcessError as e:
        # 404 indicates Pages is disabled on this repo
        is_disabled = "404" in stderr_text(e) or "Not Found" in stderr_text(e)
        is_aligned = expected is not None and not expected.enabled if is_disabled else False
        drift = ["Pages is disabled"] if expected and expected.enabled else []

        return {
            "enabled": False,
            "cname": None,
            "build_type": None,
            "https_enforced": False,
            "status": "disabled",
            "html_url": None,
            "is_aligned": is_aligned,
            "drift_reasons": drift,
            "error": None if is_disabled else stderr_text(e).strip(),
        }
    except (OSError, ValidationError) as e:
        return {
            "enabled": False,
            "cname": None,
            "build_type": None,
            "https_enforced": False,
            "status": "error",
            "html_url": None,
            "is_aligned": False,
            "drift_reasons": [str(e)],
            "error": str(e),
        }


def align_pages(repo_name: str, policy: PagesPolicy, dry_run: bool = False) -> PagesAlignResult:
    """Applies GitHub Pages configuration according to *policy*.

    - Enables Pages with build_type='workflow' if not currently enabled.
    - Configures custom domain CNAME and enforces HTTPS.
    """
    current = inspect_pages(repo_name, expected=policy)

    if current.get("is_aligned"):
        return {"status": "aligned", "repo": repo_name, "details": "Pages already aligned with policy"}

    planned_actions: list[str] = []

    # 1. Enable Pages if disabled
    if policy.enabled and not current.get("enabled"):
        enable_cmd = [
            "gh",
            "api",
            "--method",
            "POST",
            f"repos/{repo_name}/pages",
            "-H",
            "Accept: application/vnd.github+json",
            "-f",
            f"build_type={policy.build_type}",
        ]
        planned_actions.append(" ".join(enable_cmd))

        if not dry_run:
            try:
                subprocess.run(enable_cmd, capture_output=True, text=True, check=True)
            except subprocess.CalledProcessError as e:
                return {
                    "status": "error",
                    "action": "enable_pages",
                    "repo": repo_name,
                    "error": stderr_text(e).strip(),
                }

    # 2. Update CNAME / HTTPS if needed
    if policy.enabled and (policy.cname or policy.https_enforced):
        put_cmd = [
            "gh",
            "api",
            "--method",
            "PUT",
            f"repos/{repo_name}/pages",
            "-H",
            "Accept: application/vnd.github+json",
        ]
        if policy.cname:
            put_cmd.extend(["-f", f"cname={policy.cname}"])
        if policy.https_enforced:
            put_cmd.extend(["-F", "https_enforced=true"])

        planned_actions.append(" ".join(put_cmd))

        if not dry_run:
            try:
                subprocess.run(put_cmd, capture_output=True, text=True, check=True)
            except subprocess.CalledProcessError as e:
                return {
                    "status": "error",
                    "action": "configure_pages_cname",
                    "repo": repo_name,
                    "error": stderr_text(e).strip(),
                }

    if dry_run:
        return {
            "status": "dry_run",
            "repo": repo_name,
            "actions": planned_actions,
            "drift_reasons": current.get("drift_reasons", []),
        }

    return {
        "status": "success",
        "repo": repo_name,
        "actions_taken": planned_actions,
    }
