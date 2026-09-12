"""Vercel deployment-creation gating for repos in the estate.

Vercel's Hobby plan allows 100 deployments *created* per day, account-wide, and the
count is spent at creation — a deployment that ``ignoreCommand`` cancels one second
later still burns the budget it took to create it. Gating at the build step is
therefore not gating at all: on 2026-09-11 the design-system repo's PR traffic created
83 deployments in a day, 79 canceled. The same repo's production Storybook had served
the same stale build for two days meanwhile — its real cause (an unexposed system-env
project setting that left ``ignoreCommand`` comparing an empty branch name) was found
only once the empirical rules below started counting what Vercel actually did instead
of what the config claimed.

The rule this module checks: a Vercel-linked project must never *create* a deployment
for a push that cannot serve anything — feature branches and PRs. Either the project
does not create deployments on branch pushes at all (the legacy flag absent, or
``createDeployments: disabled``), or the repo's ``vercel.json`` declares a
``git.deploymentEnabled`` allowlist with a deny-all fallback. Observed deployments in
a recent window back that up empirically: whatever the flags claim, a deployment
created off the allowed refs is budget burning down.

Like the other checks here, the judgement is a pure function over facts
(``plan_project_findings``); reading Vercel and the local checkout is separate, so
this is testable without an account.
"""

from __future__ import annotations

import fnmatch
import json
import os
import pathlib
import shutil
import subprocess
import time
import urllib.parse
import urllib.request
from dataclasses import dataclass
from typing import Any, cast

__all__ = [
    "CreatedDeployment",
    "Finding",
    "ProjectFacts",
    "audit_projects",
    "plan_project_findings",
    "ref_is_allowed",
    "token_is_live",
    "vercel_token",
]

# Where the Vercel CLI persists its OAuth token, in preference order. The CLI is the
# credential; requiring a second, hand-copied token is how config drifts stale.
_CLI_AUTH_CANDIDATES = (
    pathlib.Path("Library/Application Support/com.vercel.cli/auth.json"),
    pathlib.Path(".config/com.vercel.cli/auth.json"),
)

API = "https://api.vercel.com"


@dataclass(frozen=True)
class CreatedDeployment:
    """One deployment as Vercel *created* it, in the audit window."""

    ref: str
    target: str | None
    state: str
    created_at_ms: int
    commit_sha: str | None = None


@dataclass(frozen=True)
class ProjectFacts:
    """Everything the audit knows about one Vercel project. Pure input.

    ``allow``/``deny`` are the true/false values of a ``git.deploymentEnabled`` map
    in the repo's own ``vercel.json``; ``allow is None`` means the repo declares no
    map at all. ``head_sha`` is the tip of the production branch in the local
    checkout, when there is one.
    """

    name: str
    repo: str | None
    create_deployments: str | None
    production_ref: str
    allow: tuple[str, ...] | None
    deny: tuple[str, ...] | None
    recent_deployments: tuple[CreatedDeployment, ...]
    head_sha: str | None = None


@dataclass(frozen=True)
class Finding:
    project: str
    rule: str
    severity: str  # "error" | "warn"
    detail: str


def ref_is_allowed(ref: str, facts: ProjectFacts) -> bool:
    """Return True if a deployment created from *ref* is within budget etiquette."""
    if ref == facts.production_ref:
        return True
    return bool(facts.allow and any(fnmatch.fnmatch(ref, pattern) for pattern in facts.allow))


def plan_project_findings(facts: ProjectFacts, *, now_ms: int, window_days: int) -> list[Finding]:
    """Audit one project's facts. All three rules, no I/O.

    Severity split: a *creation* finding is an error because it spends money-or-equals
    (the quota) on every push whether or not anything is broken yet; a freshness
    finding is a warning because a quiet production branch is legitimately quiet.
    """
    findings: list[Finding] = []
    window_ms = now_ms - window_days * 86_400_000
    recent = [d for d in facts.recent_deployments if d.created_at_ms >= window_ms]

    # 1. The creation gate. ``enabled`` with no repo-level deny-all means every
    #    branch push creates a deployment; skipping happens after creation.
    if facts.create_deployments == "enabled" and not _has_deny_all(facts):
        findings.append(
            Finding(
                facts.name,
                "creation-gate",
                "error",
                "creates a deployment for every branch push; ignored builds still "
                "count toward the 100/day. Add a git.deploymentEnabled allowlist with "
                "a '**: false' fallback to the repo's vercel.json, or turn off "
                "deployment creation for branches in project settings.",
            )
        )
    elif facts.allow is not None and not _has_deny_all(facts):
        findings.append(
            Finding(
                facts.name,
                "allowlist-has-no-deny-all",
                "warn",
                "git.deploymentEnabled lists no deny-all fallback, so unlisted "
                "branches still create deployments by default.",
            )
        )

    # 2. The empirical leak: whatever the flags say, deployments were *created* off
    #    the allowed refs in the window. This is the rule that cannot be fooled by
    #    a pattern that silently does not match (e.g. '*' against slashed branches).
    leaked = [d for d in recent if not ref_is_allowed(d.ref, facts)]
    if leaked:
        by_ref: dict[str, int] = {}
        for d in leaked:
            by_ref[d.ref] = by_ref.get(d.ref, 0) + 1
        listing = ", ".join(f"{ref} ×{n}" for ref, n in sorted(by_ref.items()))
        findings.append(
            Finding(
                facts.name,
                "budget-leak",
                "error",
                f"created {len(leaked)} deployment(s) off the allowed refs in the "
                f"last {window_days}d — each one burns the daily budget: {listing}",
            )
        )

    # 3. Production freshness, the stale-storybook class: the served build is behind
    #    the branch it is supposed to serve.
    findings.extend(_freshness_findings(facts, recent))

    return findings


def _has_deny_all(facts: ProjectFacts) -> bool:
    """True if the repo's allowlist denies everything that is not named."""
    if facts.allow is None or not facts.deny:
        return False
    return any(pattern in ("*", "**") for pattern in facts.deny)


def _freshness_findings(facts: ProjectFacts, recent: list[CreatedDeployment]) -> list[Finding]:
    prod_ready = [d for d in recent if d.target == "production" and d.state == "READY"]
    if facts.head_sha is None:
        # No checkout to compare against; "no production build at all in the window"
        # is still reportable when there were pushes.
        pushes = [d for d in recent if d.ref == facts.production_ref]
        if pushes and not prod_ready:
            return [
                Finding(
                    facts.name,
                    "production-stale",
                    "warn",
                    f"{len(pushes)} push(es) to {facts.production_ref} in the window, "
                    "none with a Ready production deployment.",
                )
            ]
        return []
    if not prod_ready:
        return [
            Finding(
                facts.name,
                "production-stale",
                "warn",
                f"no Ready production deployment in the window while origin/{facts.production_ref} "
                f"is at {facts.head_sha[:7]}.",
            )
        ]
    served = prod_ready[0].commit_sha
    if served and served != facts.head_sha:
        return [
            Finding(
                facts.name,
                "production-stale",
                "warn",
                f"latest Ready production deployment is {served[:7]}, origin/"
                f"{facts.production_ref} is {facts.head_sha[:7]} — production is behind.",
            )
        ]
    return []


# -- I/O ------------------------------------------------------------


def token_is_live(entry: dict[str, Any], now_s: float) -> bool:
    """True if a CLI auth entry's token is usable right now.

    The CLI stores a rotating OAuth token with an ``expiresAt``; a direct API
    caller that reads the file without checking gets a 403 minutes after the
    CLI last refreshed it. Absent expiry is treated as a long-lived token.
    """
    expires_at = entry.get("expiresAt")
    if not isinstance(expires_at, (int, float)) or expires_at <= 0:
        return True
    # The CLI has written this both ways across versions: epoch seconds, and
    # epoch milliseconds. Anything past 1e12 can only be the latter.
    expires_s = expires_at / 1000 if expires_at > 1e12 else expires_at
    # Refresh 60s early; a request that starts valid and lands expired is worse
    # than one needless CLI round-trip.
    return expires_s > now_s + 60


def vercel_token() -> str:
    """The CLI's own token — refreshing through the CLI when it has expired.

    ``VERCEL_TOKEN`` (a long-lived API token) always wins. Otherwise the CLI's
    OAuth token is used, and an expired one is renewed by asking the CLI to do
    what it does on every command — run ``vercel whoami``, which rotates the
    pair and rewrites its own file. This tool never refreshes the OAuth grant
    itself and never writes to the CLI's state.
    """
    env = os.environ.get("VERCEL_TOKEN")
    if env:
        return env
    now_s = time.time()
    for candidate in _cli_auth_candidates():
        try:
            raw = json.loads(candidate.read_text())
        except (OSError, json.JSONDecodeError):
            continue
        entry = _dict(raw)
        if not isinstance(entry.get("token"), str):
            continue
        if not token_is_live(entry, now_s):
            refreshed = _refresh_through_cli(candidate)
            if refreshed:
                return refreshed
            if not token_is_live(entry, now_s):
                continue
        return str(entry["token"])
    raise RuntimeError("no usable Vercel token: `vercel login` or set VERCEL_TOKEN")


def _cli_auth_candidates() -> list[pathlib.Path]:
    home = pathlib.Path.home()
    return [home / rel for rel in _CLI_AUTH_CANDIDATES]


def _refresh_through_cli(auth_file: pathlib.Path) -> str | None:
    """Let the CLI rotate its own token, then re-read it. None if either step fails."""
    if shutil.which("vercel") is None:
        return None
    subprocess.run(["vercel", "whoami"], capture_output=True, text=True)
    try:
        entry = _dict(json.loads(auth_file.read_text()))
    except (OSError, json.JSONDecodeError):
        return None
    token = entry.get("token")
    return token if isinstance(token, str) and token else None


def _ms(raw: Any) -> int:
    return int(raw or 0)


def _open_https(req: urllib.request.Request) -> Any:
    """Open a request, refusing any scheme other than https.

    bandit flags urlopen (B310) because it will happily open file:// and custom
    schemes. Every URL here is built from the fixed https://api.vercel.com
    prefix; checking the scheme keeps that true if the construction changes.
    """
    if not req.full_url.startswith("https://"):
        raise ValueError(f"refusing to open non-https URL: {req.full_url}")
    return urllib.request.urlopen(req)  # nosec B310 - scheme checked immediately above


def _get(path: str, params: dict[str, str], token: str) -> Any:
    """One authenticated Vercel API GET, stdlib only — no new dependency to lock."""
    query = urllib.parse.urlencode(params)
    request = urllib.request.Request(
        f"{API}{path}?{query}",
        headers={"Authorization": f"Bearer {token}", "User-Agent": "shared-utilities-repo-governance"},
    )
    with _open_https(request) as response:
        return json.loads(response.read().decode("utf-8"))


def _dict(raw: Any) -> dict[str, Any]:
    """Typed view of a JSON object — bare ``{}`` literals infer as Unknown-valued."""
    return cast("dict[str, Any]", raw) if isinstance(raw, dict) else {}


def audit_projects(
    *,
    team_id: str,
    window_days: int,
    repos_dir: pathlib.Path | None = None,
    only_repo: str | None = None,
) -> list[tuple[ProjectFacts, list[Finding]]]:
    """Fetch facts per project and plan. ``only_repo`` narrows to one repo's projects."""
    token = vercel_token()
    now_ms = int(time.time() * 1000)
    listing = _get("/v9/projects", {"teamId": team_id, "limit": "100"}, token)
    projects = cast("list[dict[str, Any]]", listing["projects"])
    results: list[tuple[ProjectFacts, list[Finding]]] = []
    for project in projects:
        link = _dict(project.get("link"))
        repo = link.get("repo")
        if not isinstance(repo, str):
            continue  # CLI-deployed project: no pushes, no budget burn
        if only_repo and repo != only_repo:
            continue
        raw = _get(
            "/v6/deployments",
            {"teamId": team_id, "projectId": str(project["id"]), "limit": "100"},
            token,
        )
        deployments = cast("list[dict[str, Any]]", raw["deployments"])
        recent = tuple(
            CreatedDeployment(
                ref=str(_dict(d.get("meta")).get("githubCommitRef") or "?"),
                target=d.get("target"),
                state=str(d.get("state")),
                created_at_ms=_ms(d.get("createdAt")),
                commit_sha=_dict(d.get("meta")).get("githubCommitSha"),
            )
            for d in deployments
        )
        allow, deny, head_sha = _repo_facts(repo, project.get("rootDirectory"), repos_dir)
        facts = ProjectFacts(
            name=str(project["name"]),
            repo=repo,
            create_deployments=_dict(project.get("gitProviderOptions")).get("createDeployments"),
            production_ref=str(project.get("productionBranch") or "main"),
            allow=allow,
            deny=deny,
            recent_deployments=recent,
            head_sha=head_sha,
        )
        results.append((facts, plan_project_findings(facts, now_ms=now_ms, window_days=window_days)))
    return results


def _repo_facts(
    repo: str,
    root_directory: str | None,
    repos_dir: pathlib.Path | None,
) -> tuple[tuple[str, ...] | None, tuple[str, ...] | None, str | None]:
    """Read the local checkout: the vercel.json creation map and the branch tip.

    A repo that is not checked out contributes ``None``s — absence is not a finding,
    the rules degrade to the empirical one.
    """
    allow: tuple[str, ...] | None = None
    deny: tuple[str, ...] | None = None
    head_sha: str | None = None
    if repos_dir is None:
        return None, None, None
    checkout = repos_dir / repo
    if not checkout.is_dir():
        return None, None, None
    vercel_json = checkout / (root_directory or "") / "vercel.json"
    try:
        loaded: object = json.loads(vercel_json.read_text())
    except (OSError, json.JSONDecodeError):
        loaded = None
    config = cast("dict[str, Any]", loaded) if isinstance(loaded, dict) else {}
    git_section = _dict(config.get("git"))
    deployment_enabled = git_section.get("deploymentEnabled")
    if isinstance(deployment_enabled, dict):
        entries = cast("dict[str, Any]", deployment_enabled)
        allow = tuple(str(k) for k, v in entries.items() if v is True)
        deny = tuple(str(k) for k, v in entries.items() if v is False)
    elif deployment_enabled is False:
        allow, deny = (), ("**",)
    head = subprocess.run(
        ["git", "-C", str(checkout), "rev-parse", "origin/main"],
        capture_output=True,
        text=True,
    )
    if head.returncode == 0:
        head_sha = head.stdout.strip() or None
    return allow, deny, head_sha
