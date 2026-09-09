"""Audit and synchronize GitHub deployment environments across the estate.

The `release` environment is the target release workflows publish against. On
personal repos it is deliberately bare: required reviewers are an org-only
feature, and even if served, GitHub forbids self-approval, so a sole maintainer
cannot gate themselves — the environment buys deployment history and a future
secrets namespace, not an approval pause. Reviewer support exists here for the
day a repo moves to an org with a second human.

The plan step is pure (desired policy in, current state in, actions out) so the
judgement is testable without touching GitHub; only the apply step shells out.
"""

from __future__ import annotations

import json
import subprocess
from dataclasses import dataclass
from typing import Any, cast

from .policy_config import EnvironmentPolicy

__all__ = [
    "Action",
    "CurrentEnvironment",
    "fetch_current_environments",
    "plan_environment_actions",
    "sync_repo_environments",
]


@dataclass(frozen=True)
class CurrentEnvironment:
    """What GitHub reports for one environment today.

    ``reviewers`` is ``None`` when the protection-rule endpoints are not
    served for this repo (a plan entitlement, not a config choice) — "cannot
    tell" must not collapse into "empty".
    """

    name: str
    wait_timer: int = 0
    reviewers: tuple[str, ...] | None = None


@dataclass(frozen=True)
class Action:
    """One mutation (or one report-only finding) the plan decided on."""

    kind: str  # create | wait-timer | add-reviewers | reviewers-unavailable | undeclared
    environment: str
    detail: str = ""

    @property
    def mutates(self) -> bool:
        return self.kind in {"create", "wait-timer", "add-reviewers"}


def plan_environment_actions(
    desired: dict[str, EnvironmentPolicy],
    current: dict[str, CurrentEnvironment],
) -> list[Action]:
    """Decide what to do. Pure — every fact is supplied by the caller."""
    actions: list[Action] = []

    for name in sorted(desired):
        policy = desired[name]
        env = current.get(name)

        if env is None:
            actions.append(Action("create", name, f"wait_timer={policy.wait_timer}"))
            continue

        if policy.wait_timer and env.wait_timer != policy.wait_timer:
            actions.append(Action("wait-timer", name, f"{env.wait_timer} -> {policy.wait_timer}"))

        if policy.reviewers:
            if env.reviewers is None:
                actions.append(
                    Action("reviewers-unavailable", name, "GitHub does not serve protection rules for this repo's plan")
                )
            else:
                missing = sorted(set(policy.reviewers) - set(env.reviewers))
                if missing:
                    actions.append(Action("add-reviewers", name, ", ".join(missing)))

    for name in sorted(set(current) - set(desired)):
        actions.append(Action("undeclared", name, "exists on GitHub but no profile declares it"))

    return actions


def _gh_api(
    method: str, endpoint: str, payload: dict[str, Any] | None = None
) -> tuple[int, dict[str, Any] | list[Any] | None, str]:
    """Run one `gh api` call. Returns (exit code, parsed body or None, stderr)."""
    cmd = ["gh", "api", "-X", method, endpoint]
    if payload is not None:
        cmd.extend(["--input", "-"])
    res = subprocess.run(
        cmd, input=json.dumps(payload) if payload is not None else None, capture_output=True, text=True
    )
    body: dict[str, Any] | list[Any] | None = None
    if res.stdout.strip():
        try:
            parsed = json.loads(res.stdout)
            body = cast("dict[str, Any] | list[Any] | None", parsed)
        except json.JSONDecodeError:
            body = None
    return res.returncode, body, res.stderr.strip()


def _user_id(login: str) -> int | None:
    code, body, _ = _gh_api("GET", f"users/{login}")
    if code != 0 or not isinstance(body, dict):
        return None
    raw = body.get("id")
    return int(raw) if isinstance(raw, int) else None


def fetch_current_environments(repo_name: str) -> dict[str, CurrentEnvironment]:
    """Read every environment on *repo_name*, tolerating unserved protection endpoints."""
    code, body, _ = _gh_api("GET", f"repos/{repo_name}/environments")
    if code != 0 or not isinstance(body, dict):
        return {}
    # The list endpoint wraps the array: {"total_count": n, "environments": [...]}.
    raw_list = body.get("environments")
    if not isinstance(raw_list, list):
        return {}

    envs: dict[str, CurrentEnvironment] = {}
    raw_envs = cast("list[dict[str, Any]]", raw_list)
    for item in raw_envs:
        name = str(item.get("name") or "")
        if not name:
            continue
        wait_timer = int(item.get("wait_timer") or 0)
        reviewers: tuple[str, ...] | None = None
        rc, rbody, _ = _gh_api("GET", f"repos/{repo_name}/environments/{name}/deploy_reviewers")
        if rc == 0 and isinstance(rbody, dict):
            raw_reviewers = rbody.get("reviewers")
            if isinstance(raw_reviewers, list):
                entries = cast("list[Any]", raw_reviewers)
                logins: list[str] = []
                for entry in entries:
                    if not isinstance(entry, dict):
                        continue
                    reviewer = cast("dict[str, Any]", entry).get("reviewer")
                    if isinstance(reviewer, dict):
                        login = cast("dict[str, Any]", reviewer).get("login")
                        if isinstance(login, str):
                            logins.append(login)
                reviewers = tuple(logins)
        envs[name] = CurrentEnvironment(name=name, wait_timer=wait_timer, reviewers=reviewers)
    return envs


def sync_repo_environments(
    repo_name: str,
    desired: dict[str, EnvironmentPolicy],
    *,
    dry_run: bool = False,
) -> tuple[list[Action], list[str]]:
    """Apply the plan. Returns (actions taken, log lines)."""
    current = fetch_current_environments(repo_name)
    actions = plan_environment_actions(desired, current)
    log: list[str] = []

    for action in actions:
        if not action.mutates:
            log.append(f"{action.kind}: {action.environment} — {action.detail}")
            continue
        if dry_run:
            log.append(f"dry-run {action.kind}: {action.environment} — {action.detail}")
            continue

        policy = desired[action.environment]
        if action.kind == "create":
            payload: dict[str, Any] = {"wait_timer": policy.wait_timer}
            code, _, err = _gh_api("PUT", f"repos/{repo_name}/environments/{action.environment}", payload)
            log.append(f"created {action.environment}" if code == 0 else f"FAILED create {action.environment}: {err}")

        elif action.kind == "wait-timer":
            code, _, err = _gh_api(
                "PUT",
                f"repos/{repo_name}/environments/{action.environment}",
                {"wait_timer": policy.wait_timer},
            )
            log.append(
                f"updated wait_timer on {action.environment}"
                if code == 0
                else f"FAILED wait_timer {action.environment}: {err}"
            )

        elif action.kind == "add-reviewers" and policy.reviewers:
            reviewers: list[dict[str, Any]] = []
            for login in policy.reviewers:
                uid = _user_id(login)
                if uid is None:
                    log.append(f"FAILED add-reviewers {action.environment}: cannot resolve user {login}")
                    reviewers = []
                    break
                reviewers.append({"reviewer_type": "User", "id": uid})
            if reviewers:
                code, _, err = _gh_api(
                    "PATCH",
                    f"repos/{repo_name}/environments/{action.environment}/deploy_reviewers",
                    {"reviewers": reviewers},
                )
                if code != 0:
                    log.append(f"FAILED add-reviewers {action.environment}: {err}")
                else:
                    log.append(f"configured reviewers on {action.environment}")

    return actions, log
