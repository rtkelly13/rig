"""The `work list --json` schema. Consumers depend on it: add fields freely, rename or remove only with a version bump.

See docs/work-items.md for the field-by-field description.
"""

from __future__ import annotations

import datetime as dt
from collections.abc import Sequence

from desktop_manager.work.model import BranchRef, Checkout, PrInfo, SessionFacts, WorkItem, WorkReport
from shared_utilities.typed_json import JsonObject, JsonValue

SCHEMA_VERSION = 1


def _when(moment: dt.datetime | None) -> str | None:
    return moment.isoformat() if moment else None


def _checkout(checkout: Checkout) -> JsonObject:
    return {
        "path": str(checkout.path),
        "is_main_checkout": checkout.is_main_checkout,
        "dirty": checkout.dirty,
    }


def _branch(ref: BranchRef | None) -> JsonObject | None:
    if ref is None:
        return None
    return {
        "upstream": ref.upstream or None,
        "upstream_gone": ref.upstream_gone,
        "ahead": ref.ahead,
        "behind": ref.behind,
        "unpushed": ref.unpushed,
        "last_commit": _when(ref.last_commit),
    }


def _pr(pr: PrInfo | None) -> JsonObject | None:
    if pr is None:
        return None
    return {"number": pr.number, "state": pr.status.value, "url": pr.url, "updated_at": _when(pr.updated_at)}


def _session(session: SessionFacts) -> JsonObject:
    return {
        "session_id": session.session_id,
        "title": session.title,
        "state": session.state.value,
        "last_activity": _when(session.last_activity),
        "last_cwd": session.last_cwd,
        "start_cwd": session.start_cwd,
        "prompt_count": session.prompt_count,
        "pid": session.pid,
    }


def item_json(item: WorkItem) -> JsonObject:
    checkouts: list[JsonValue] = [_checkout(c) for c in item.checkouts]
    sessions: list[JsonValue] = [_session(s) for s in item.sessions]
    reasons: list[JsonValue] = list(item.reasons)
    return {
        "key": item.key,
        "repo": item.repo,
        "repo_path": str(item.repo_path) if item.repo_path else None,
        "branch": item.branch,
        "ticket": item.ticket,
        "is_trunk": item.is_trunk,
        "state": item.state.value,
        "reasons": reasons,
        "last_activity": _when(item.last_activity),
        "dirty": item.dirty,
        "unpushed": item.unpushed,
        "checkouts": checkouts,
        "branch_ref": _branch(item.branch_ref),
        "pr": _pr(item.pr),
        "pr_lookup": item.pr_lookup.value,
        "sessions": sessions,
    }


def report_json(report: WorkReport, items: Sequence[WorkItem]) -> JsonObject:
    """The whole payload. *items* is the filtered view of `report.items`."""
    rendered: list[JsonValue] = [item_json(i) for i in items]
    warnings: list[JsonValue] = list(report.warnings)
    return {
        "schema_version": SCHEMA_VERSION,
        "generated_at": report.generated_at.isoformat(),
        "code_root": str(report.code_root),
        "warnings": warnings,
        "items": rendered,
    }
