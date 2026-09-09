"""What GitHub knows about a clone's branches, in as few calls as possible.

`repo_governance.branch_cleanup` asks `gh pr list` once per state, so learning
whether a branch landed costs two round trips per clone and returns the two
states as separate maps that never get compared. That second part is a hazard,
not just a cost: a **reused** branch can carry an old merged PR and a new open
one, and a caller holding only the merged map will happily authorise deleting
live work.

GraphQL returns `number`, `state` and `headRefName` together, so one page of 100
answers both questions at once and the newest PR per head wins with its state
attached. On `rtkelly13/blog` — 143 PRs — that is two calls instead of two, but
with the states reconciled and no silent truncation.

Two passes, because "most recent 200" and "mine" are different windows:

1. **Recently updated, any author.** Catches everything active, which is what a
   cleanup pass is about.
2. **`author:@me`.** On a repo with other contributors the first window can push
   the user's own older PRs out, and those are exactly the branches still
   sitting in their local clone.
"""

from __future__ import annotations

import json
import pathlib
import subprocess
from dataclasses import dataclass
from typing import Any, cast

#: One GraphQL page. GitHub caps `first` at 100.
PAGE = 100
DEFAULT_LIMIT = 200

_RECENT = """
query($owner:String!,$name:String!,$page:Int!,$cursor:String){
  repository(owner:$owner,name:$name){
    pullRequests(first:$page, after:$cursor, orderBy:{field:UPDATED_AT,direction:DESC}){
      pageInfo{hasNextPage endCursor}
      nodes{number state headRefName}
    }
  }
}
"""

_MINE = """
query($q:String!,$page:Int!,$cursor:String){
  search(query:$q, type:ISSUE, first:$page, after:$cursor){
    pageInfo{hasNextPage endCursor}
    nodes{ ... on PullRequest { number state headRefName } }
  }
}
"""


@dataclass(frozen=True)
class PullRequest:
    """The PR that most recently described a head ref."""

    number: int
    state: str
    head_ref: str

    @property
    def merged(self) -> bool:
        return self.state == "MERGED"

    @property
    def open(self) -> bool:
        return self.state == "OPEN"


def _graphql(args: list[str], cwd: pathlib.Path) -> dict[str, Any]:
    """Run one `gh api graphql` call. Returns {} on any failure."""
    try:
        done = subprocess.run(
            ["gh", "api", "graphql", *args],
            cwd=cwd,
            capture_output=True,
            text=True,
            check=False,
            timeout=60,
        )
    except (OSError, subprocess.SubprocessError):
        return {}
    if done.returncode != 0 or not done.stdout.strip():
        return {}
    try:
        parsed = json.loads(done.stdout)
    except json.JSONDecodeError:
        return {}
    return cast("dict[str, Any]", parsed) if isinstance(parsed, dict) else {}


def _nested(payload: dict[str, Any], *path: str) -> dict[str, Any]:
    """Walk a GraphQL response, returning {} rather than raising on any gap."""
    node: Any = payload
    for key in path:
        if not isinstance(node, dict):
            return {}
        node = cast("dict[str, Any]", node).get(key)
    return cast("dict[str, Any]", node) if isinstance(node, dict) else {}


def _collect(connection: dict[str, Any], into: dict[str, PullRequest]) -> tuple[bool, str]:
    """Fold one page into *into*. Returns (has_next, cursor).

    The newest PR number wins per head ref, and it brings its own state. That
    ordering is the whole point: a branch reused after a merge has a higher
    open PR number, so the open state is what a caller sees.
    """
    for raw in cast("list[Any]", connection.get("nodes") or []):
        if not isinstance(raw, dict):
            continue
        node = cast("dict[str, Any]", raw)
        head = str(node.get("headRefName") or "")
        number = node.get("number")
        state = str(node.get("state") or "")
        if not head or not isinstance(number, int):
            continue
        existing = into.get(head)
        if existing is None or number > existing.number:
            into[head] = PullRequest(number=number, state=state, head_ref=head)

    info = cast("dict[str, Any]", connection.get("pageInfo") or {})
    return bool(info.get("hasNextPage")), str(info.get("endCursor") or "")


def _paged(query: str, base: list[str], root: tuple[str, ...], cwd: pathlib.Path, limit: int) -> dict[str, PullRequest]:
    """Page a GraphQL connection until exhausted or *limit* nodes are seen."""
    found: dict[str, PullRequest] = {}
    cursor = ""
    seen = 0
    while seen < limit:
        args = [*base, "-f", f"query={query}", "-F", f"page={min(PAGE, limit - seen)}"]
        if cursor:
            args += ["-f", f"cursor={cursor}"]
        connection = _nested(_graphql(args, cwd), *root)
        if not connection:
            break
        before = len(found)
        has_next, cursor = _collect(connection, found)
        seen += PAGE
        if not has_next or not cursor or len(found) == before and not has_next:
            break
    return found


def origin_slug(repo: pathlib.Path) -> tuple[str, str]:
    """Return ``(owner, name)`` for the clone's origin, or ``("", "")``."""
    try:
        done = subprocess.run(
            ["gh", "repo", "view", "--json", "owner,name"],
            cwd=repo,
            capture_output=True,
            text=True,
            check=False,
            timeout=30,
        )
    except (OSError, subprocess.SubprocessError):
        return "", ""
    if done.returncode != 0:
        return "", ""
    try:
        data = cast("dict[str, Any]", json.loads(done.stdout))
    except json.JSONDecodeError:
        return "", ""
    owner = cast("dict[str, Any]", data.get("owner") or {}).get("login")
    return str(owner or ""), str(data.get("name") or "")


def pr_heads(repo: pathlib.Path, *, limit: int = DEFAULT_LIMIT, include_mine: bool = True) -> dict[str, PullRequest]:
    """Return ``{head_ref: PullRequest}`` — the newest PR per branch, with state.

    Two passes, merged so that the higher PR number always wins. Set
    *include_mine* to False to skip the author-filtered pass when the repo has a
    single contributor and the recent window is already complete.
    """
    owner, name = origin_slug(repo)
    if not owner or not name:
        return {}

    heads = _paged(
        _RECENT,
        ["-f", f"owner={owner}", "-f", f"name={name}"],
        ("data", "repository", "pullRequests"),
        repo,
        limit,
    )

    if include_mine:
        mine = _paged(
            _MINE,
            ["-f", f"q=repo:{owner}/{name} is:pr author:@me"],
            ("data", "search"),
            repo,
            limit,
        )
        for head, pull in mine.items():
            existing = heads.get(head)
            if existing is None or pull.number > existing.number:
                heads[head] = pull

    return heads


def merged_heads(repo: pathlib.Path, *, limit: int = DEFAULT_LIMIT) -> dict[str, int]:
    """Return ``{head_ref: pr_number}`` for heads whose **newest** PR merged.

    A head whose newest PR is open is deliberately absent: the branch was reused
    and the open PR is the live fact, so nothing here should authorise deleting
    it. Returning the plain int keeps the shape `estate.cleanup` already takes.
    """
    return {head: pull.number for head, pull in pr_heads(repo, limit=limit).items() if pull.merged}
