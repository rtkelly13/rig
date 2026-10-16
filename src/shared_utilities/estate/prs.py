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

import pathlib
import subprocess
from collections.abc import Callable
from dataclasses import dataclass
from typing import Annotated

from pydantic import Field

from shared_utilities.typed_json import try_decode_json

#: One GraphQL page. GitHub caps `first` at 100.
PAGE = 100
DEFAULT_LIMIT = 200

_RECENT = """
query($owner:String!,$name:String!,$page:Int!,$cursor:String){
  repository(owner:$owner,name:$name){
    pullRequests(first:$page, after:$cursor, orderBy:{field:UPDATED_AT,direction:DESC}){
      pageInfo{hasNextPage endCursor}
      nodes{number state headRefName headRefOid}
    }
  }
}
"""

_MINE = """
query($q:String!,$page:Int!,$cursor:String){
  search(query:$q, type:ISSUE, first:$page, after:$cursor){
    pageInfo{hasNextPage endCursor}
    nodes{ ... on PullRequest { number state headRefName headRefOid } }
  }
}
"""


@dataclass(frozen=True)
class PullRequest:
    """The PR that most recently described a head ref."""

    number: int
    state: str
    head_ref: str
    #: The PR's last head commit; for a merged PR, what was merged.
    head_oid: str = ""

    @property
    def merged(self) -> bool:
        return self.state == "MERGED"

    @property
    def open(self) -> bool:
        return self.state == "OPEN"


@dataclass(slots=True, frozen=True)
class RepoSlug:
    owner: str
    name: str


@dataclass(slots=True, frozen=True)
class _PageInfo:
    has_next_page: Annotated[bool, Field(alias="hasNextPage")] = False
    end_cursor: Annotated[str | None, Field(alias="endCursor")] = None


@dataclass(slots=True, frozen=True)
class _PullNode:
    """A search hit that is an issue, not a PR, arrives as ``{}`` and decodes to the defaults."""

    number: int | None = None
    state: str | None = None
    head_ref_name: Annotated[str | None, Field(alias="headRefName")] = None
    head_oid: Annotated[str | None, Field(alias="headRefOid")] = None


@dataclass(slots=True, frozen=True)
class _Connection:
    page_info: Annotated[_PageInfo, Field(alias="pageInfo")] = _PageInfo()
    nodes: tuple[_PullNode | None, ...] = ()


@dataclass(slots=True, frozen=True)
class _Repository:
    pull_requests: Annotated[_Connection | None, Field(alias="pullRequests")] = None


@dataclass(slots=True, frozen=True)
class _RecentData:
    repository: _Repository | None = None


@dataclass(slots=True, frozen=True)
class _RecentResponse:
    data: _RecentData | None = None

    @property
    def connection(self) -> _Connection | None:
        if self.data is None or self.data.repository is None:
            return None
        return self.data.repository.pull_requests


@dataclass(slots=True, frozen=True)
class _MineData:
    search: _Connection | None = None


@dataclass(slots=True, frozen=True)
class _MineResponse:
    data: _MineData | None = None

    @property
    def connection(self) -> _Connection | None:
        return self.data.search if self.data else None


@dataclass(slots=True, frozen=True)
class _Owner:
    login: str | None = None


@dataclass(slots=True, frozen=True)
class _RepoView:
    owner: _Owner | None = None
    name: str | None = None


def _gh_json[T](kind: type[T], args: list[str], cwd: pathlib.Path, timeout: int) -> T | None:
    """Run one `gh` call and decode its JSON stdout. Returns None on any failure."""
    try:
        done = subprocess.run(
            ["gh", *args],
            cwd=cwd,
            capture_output=True,
            text=True,
            check=False,
            timeout=timeout,
        )
    except (OSError, subprocess.SubprocessError):
        return None
    if done.returncode != 0 or not done.stdout.strip():
        return None
    return try_decode_json(kind, done.stdout)


type _Extract = Callable[[list[str], pathlib.Path], _Connection | None]


def _recent(args: list[str], cwd: pathlib.Path) -> _Connection | None:
    response = _gh_json(_RecentResponse, ["api", "graphql", *args], cwd, timeout=60)
    return response.connection if response else None


def _mine(args: list[str], cwd: pathlib.Path) -> _Connection | None:
    response = _gh_json(_MineResponse, ["api", "graphql", *args], cwd, timeout=60)
    return response.connection if response else None


def _collect(connection: _Connection, into: dict[str, PullRequest]) -> None:
    """Fold one page into *into*.

    The newest PR number wins per head ref, and it brings its own state. That
    ordering is the whole point: a branch reused after a merge has a higher
    open PR number, so the open state is what a caller sees.
    """
    for node in connection.nodes:
        if node is None or not node.head_ref_name or node.number is None:
            continue
        head = node.head_ref_name
        existing = into.get(head)
        if existing is None or node.number > existing.number:
            into[head] = PullRequest(
                number=node.number, state=node.state or "", head_ref=head, head_oid=node.head_oid or ""
            )


def _paged(query: str, base: list[str], extract: _Extract, cwd: pathlib.Path, limit: int) -> dict[str, PullRequest]:
    """Page a GraphQL connection until exhausted or *limit* nodes are seen."""
    found: dict[str, PullRequest] = {}
    cursor = ""
    seen = 0
    while seen < limit:
        args = [*base, "-f", f"query={query}", "-F", f"page={min(PAGE, limit - seen)}"]
        if cursor:
            args += ["-f", f"cursor={cursor}"]
        connection = extract(args, cwd)
        if connection is None:
            break
        _collect(connection, found)
        seen += PAGE
        cursor = connection.page_info.end_cursor or ""
        if not connection.page_info.has_next_page or not cursor:
            break
    return found


def origin_slug(repo: pathlib.Path) -> RepoSlug | None:
    """Return the clone's origin owner and name, or None when `gh` cannot tell."""
    view = _gh_json(_RepoView, ["repo", "view", "--json", "owner,name"], repo, timeout=30)
    if view is None or view.owner is None or not view.owner.login or not view.name:
        return None
    return RepoSlug(owner=view.owner.login, name=view.name)


def pr_heads(repo: pathlib.Path, *, limit: int = DEFAULT_LIMIT, include_mine: bool = True) -> dict[str, PullRequest]:
    """Return ``{head_ref: PullRequest}`` — the newest PR per branch, with state.

    Two passes, merged so that the higher PR number always wins. Set
    *include_mine* to False to skip the author-filtered pass when the repo has a
    single contributor and the recent window is already complete.
    """
    slug = origin_slug(repo)
    if slug is None:
        return {}

    heads = _paged(_RECENT, ["-f", f"owner={slug.owner}", "-f", f"name={slug.name}"], _recent, repo, limit)

    if include_mine:
        mine = _paged(_MINE, ["-f", f"q=repo:{slug.owner}/{slug.name} is:pr author:@me"], _mine, repo, limit)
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
