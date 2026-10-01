"""Pull-request state and merge chains from GitHub, through the already-authenticated ``gh`` CLI.

Self-contained on purpose (standard library only, no imports from other ``shared_utilities`` packages), so
every caller that needs PR state shares this one resolver. Public API:

- ``PrRef`` / ``PrRef.parse`` / ``parse_ref``: an ``owner/repo#n`` reference, lowercased and validated.
- ``resolve_pr_states(refs) -> dict[PrRef, PrState]``: the state of each PR.
- ``resolve(refs) -> Resolution``: the states plus the stack and queue chains that include a requested PR.
- ``build_chains(open_prs) -> list[Chain]``: pure chain building from one repo's open PRs.

Per repository, one ``gh api graphql`` query lists the open PRs and looks each requested PR up by alias.
Nothing raises for a GitHub problem: a PR that cannot be resolved comes back ``UNKNOWN`` with the reason.
"""

from __future__ import annotations

import json
import re
import subprocess
import sys
import time
from collections import Counter, defaultdict, deque
from collections.abc import Callable, Iterable, Sequence
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from typing import Literal, cast

LOCK_LABEL = "locked-merging"
AUTOMERGE_LABEL = "automerge"
GH_TIMEOUT_SECONDS = 30.0
MAX_OPEN_PAGES = 10
LOOKUPS_PER_QUERY = 100

_REF = re.compile(r"^([a-z0-9-]+)/([a-z0-9._-]+)#([1-9][0-9]*)$")

State = Literal["OPEN", "MERGED", "CLOSED", "UNKNOWN"]
ChainKind = Literal["stack", "queue"]


# -- gh transport --------------------------------------------------------------


@dataclass(frozen=True)
class GhResult:
    returncode: int
    stdout: str
    stderr: str


GhRunner = Callable[[str], GhResult]


def run_gh(query: str) -> GhResult:
    """Run one GraphQL query. stdin is never inherited, so a caller speaking a protocol on stdio is safe."""
    flags = getattr(subprocess, "CREATE_NO_WINDOW", 0) if sys.platform == "win32" else 0
    try:
        done = subprocess.run(
            ["gh", "api", "graphql", "-f", f"query={query}"],
            stdin=subprocess.DEVNULL,
            capture_output=True,
            text=True,
            encoding="utf-8",
            timeout=GH_TIMEOUT_SECONDS,
            creationflags=flags,
        )
    except FileNotFoundError:
        return GhResult(127, "", "gh is not on PATH")
    except subprocess.TimeoutExpired:
        return GhResult(124, "", f"gh timed out after {GH_TIMEOUT_SECONDS:.0f}s")
    return GhResult(done.returncode, done.stdout or "", done.stderr or "")


# -- model ---------------------------------------------------------------------


@dataclass(frozen=True, order=True)
class PrRef:
    owner: str
    repo: str
    number: int

    def __post_init__(self) -> None:
        object.__setattr__(self, "owner", self.owner.lower())
        object.__setattr__(self, "repo", self.repo.lower())

    @property
    def slug(self) -> str:
        return f"{self.owner}/{self.repo}"

    def __str__(self) -> str:
        return f"{self.slug}#{self.number}"

    @classmethod
    def parse(cls, text: str) -> PrRef:
        """Like ``parse_ref``, but raises ``ValueError`` for anything that is not ``owner/repo#n``."""
        ref = parse_ref(text)
        if ref is None:
            raise ValueError(f"not an owner/repo#n reference: {text!r}")
        return ref


def parse_ref(text: str) -> PrRef | None:
    """``owner/repo#n``, lowercased. ``None`` for anything else, so nothing unvalidated reaches a query."""
    match = _REF.match(text.strip().lower())
    if match is None:
        return None
    return PrRef(match[1], match[2], int(match[3]))


@dataclass(frozen=True)
class PrDetails:
    """What a PR asks of the viewer, from the same lookup that reads its state."""

    additions: int = 0
    deletions: int = 0
    changed_files: int = 0
    draft: bool = False
    #: ``APPROVED``, ``CHANGES_REQUESTED``, ``REVIEW_REQUIRED``, or "" when the repo requires no review.
    review_decision: str = ""
    #: The head commit's check rollup: ``SUCCESS``, ``FAILURE``, ``ERROR``, ``PENDING``, ``EXPECTED``, or "".
    checks: str = ""
    authored_by_viewer: bool = False
    #: The viewer is personally requested (team requests are not attributed to the viewer).
    review_requested: bool = False

    @property
    def changed_lines(self) -> int:
        return self.additions + self.deletions

    @property
    def checks_failing(self) -> bool:
        return self.checks in ("FAILURE", "ERROR")


@dataclass(frozen=True)
class PrState:
    state: State
    error: str = ""
    #: None when the lookup failed. Not part of equality, so a state compares by state alone.
    details: PrDetails | None = field(default=None, compare=False)


@dataclass(frozen=True)
class OpenPr:
    number: int
    head: str
    base: str
    created_at: str = ""
    cross_repo: bool = False
    queue_position: int | None = None
    labels: frozenset[str] = frozenset()
    # Label name -> when it was last added.
    labeled_at: dict[str, str] = field(default_factory=dict[str, str])


@dataclass(frozen=True)
class Chain:
    kind: ChainKind
    base: str
    # Lowest (next to merge) first.
    members: tuple[int, ...]


@dataclass(frozen=True)
class RepoChain:
    kind: ChainKind
    slug: str
    base: str
    members: tuple[PrRef, ...]

    @classmethod
    def of(cls, owner: str, repo: str, chain: Chain) -> RepoChain:
        members = tuple(PrRef(owner, repo, number) for number in chain.members)
        return cls(chain.kind, f"{owner}/{repo}".lower(), chain.base, members)


@dataclass(frozen=True)
class Resolution:
    states: dict[PrRef, PrState]
    chains: list[RepoChain]
    # Repository slug -> why it could not be resolved. Its chains are unknowable, so none are returned for it.
    failed_repos: dict[str, str] = field(default_factory=dict[str, str])
    elapsed_ms: int = 0

    @property
    def errors(self) -> list[str]:
        return [f"{slug}: {error}" for slug, error in sorted(self.failed_repos.items())]


# -- chains --------------------------------------------------------------------


def build_stack_chains(open_prs: Iterable[OpenPr]) -> list[Chain]:
    """PR X sits on PR Y when X's base is Y's head. One chain per bottom PR, walked breadth-first.

    A stack can branch (two PRs on the same head), so members are ordered by depth, then number. PRs from
    forks are never a base, since their head branch is not in this repository, and neither is a head two open
    PRs share, since which one is below would be a guess.
    """
    prs = sorted(open_prs, key=lambda pr: pr.number)
    head_counts = Counter(pr.head for pr in prs if not pr.cross_repo)
    by_head = {pr.head: pr for pr in prs if not pr.cross_repo and head_counts[pr.head] == 1}
    children: dict[int, list[OpenPr]] = defaultdict(list)
    roots: list[OpenPr] = []
    for pr in prs:
        parent = by_head.get(pr.base)
        if parent is None or parent.number == pr.number:
            roots.append(pr)
        else:
            children[parent.number].append(pr)

    chains: list[Chain] = []
    for root in roots:
        members: list[int] = []
        pending = deque([root])
        while pending:
            node = pending.popleft()
            members.append(node.number)
            pending.extend(children.get(node.number, []))
        if len(members) > 1:
            chains.append(Chain("stack", root.base, tuple(members)))
    return chains


def _label_order(pr: OpenPr, label: str) -> tuple[str, int]:
    return (pr.labeled_at.get(label) or pr.created_at, pr.number)


def build_queue_chains(open_prs: Iterable[OpenPr]) -> list[Chain]:
    """Per base branch: the native merge queue by position, and the label queue.

    The label queue is whoever holds ``locked-merging``, then ``automerge`` PRs in the order that label was
    last added, falling back to when the PR was created. A PR in the native queue is not also label-queued.
    """
    by_base: dict[str, list[OpenPr]] = defaultdict(list)
    for pr in open_prs:
        by_base[pr.base].append(pr)

    chains: list[Chain] = []
    for base in sorted(by_base):
        prs = by_base[base]
        native = sorted(
            (pr for pr in prs if pr.queue_position is not None), key=lambda pr: (pr.queue_position or 0, pr.number)
        )
        labelled = [pr for pr in prs if pr.queue_position is None]
        holders = sorted(
            (pr for pr in labelled if LOCK_LABEL in pr.labels), key=lambda pr: _label_order(pr, LOCK_LABEL)
        )
        waiting = sorted(
            (pr for pr in labelled if AUTOMERGE_LABEL in pr.labels and LOCK_LABEL not in pr.labels),
            key=lambda pr: _label_order(pr, AUTOMERGE_LABEL),
        )
        for members in ([pr.number for pr in native], [pr.number for pr in holders + waiting]):
            if len(members) > 1:
                chains.append(Chain("queue", base, tuple(members)))
    return chains


def build_chains(open_prs: Iterable[OpenPr]) -> list[Chain]:
    """Stack chains, then queue chains, for one repository's full open-PR list. Only chains of 2+ members."""
    prs = list(open_prs)
    return build_stack_chains(prs) + build_queue_chains(prs)


# -- GraphQL -------------------------------------------------------------------

_OPEN_FIELDS = (
    "pageInfo { hasNextPage endCursor } nodes { number headRefName baseRefName createdAt isCrossRepository "
    "mergeQueueEntry { position } labels(first: 20) { nodes { name } } "
    "timelineItems(itemTypes: [LABELED_EVENT], last: 25) "
    "{ nodes { ... on LabeledEvent { createdAt label { name } } } } }"
)
_LOOKUP_FIELDS = (
    "number state merged baseRefName headRefName additions deletions changedFiles isDraft reviewDecision "
    "viewerDidAuthor reviewRequests(first: 20) { nodes { requestedReviewer { ... on User { isViewer } } } } "
    "commits(last: 1) { nodes { commit { statusCheckRollup { state } } } }"
)


def build_query(owner: str, repo: str, numbers: Sequence[int], *, open_list: bool, after: str | None = None) -> str:
    parts: list[str] = []
    if open_list:
        cursor = f", after: {json.dumps(after)}" if after else ""
        parts.append(f"open: pullRequests(states: OPEN, first: 100{cursor}) {{ {_OPEN_FIELDS} }}")
    parts.extend(f"pr{number}: pullRequest(number: {number}) {{ {_LOOKUP_FIELDS} }}" for number in numbers)
    return f"query {{ repository(owner: {json.dumps(owner)}, name: {json.dumps(repo)}) {{ {' '.join(parts)} }} }}"


def _dict(value: object) -> dict[str, object]:
    return cast(dict[str, object], value) if isinstance(value, dict) else {}


def _list(value: object) -> list[object]:
    return cast(list[object], value) if isinstance(value, list) else []


def _nodes(value: object) -> list[dict[str, object]]:
    return [_dict(node) for node in _list(_dict(value).get("nodes"))]


def parse_open_pr(node: dict[str, object]) -> OpenPr:
    labels = frozenset(str(label.get("name", "")).lower() for label in _nodes(node.get("labels")))
    labeled_at: dict[str, str] = {}
    for event in _nodes(node.get("timelineItems")):
        name = str(_dict(event.get("label")).get("name", "")).lower()
        when = str(event.get("createdAt") or "")
        if name and when > labeled_at.get(name, ""):
            labeled_at[name] = when
    position = _dict(node.get("mergeQueueEntry")).get("position")
    return OpenPr(
        number=int(str(node.get("number"))),
        head=str(node.get("headRefName") or ""),
        base=str(node.get("baseRefName") or ""),
        created_at=str(node.get("createdAt") or ""),
        cross_repo=bool(node.get("isCrossRepository")),
        queue_position=int(str(position)) if position is not None else None,
        labels=labels,
        labeled_at=labeled_at,
    )


class _GhError(RuntimeError):
    pass


def _run(runner: GhRunner, query: str) -> tuple[dict[str, object], dict[str, str]]:
    """The repository object, plus GraphQL errors keyed by alias. Raises _GhError when there is no data.

    ``gh`` exits 1 when any alias fails (a PR number that does not exist) but still prints the data.
    """
    result = runner(query)
    try:
        body = _dict(json.loads(result.stdout)) if result.stdout.strip() else {}
    except json.JSONDecodeError:
        body = {}
    alias_errors: dict[str, str] = {}
    messages: list[str] = []
    for raw in _list(body.get("errors")):
        error = _dict(raw)
        message = str(error.get("message") or error.get("type") or "error")
        path = [str(part) for part in _list(error.get("path"))]
        if len(path) >= 2:
            alias_errors[path[1]] = message
        else:
            messages.append(message)
    repository = _dict(body.get("data")).get("repository")
    if not isinstance(repository, dict):
        detail = "; ".join(messages) or result.stderr.strip() or f"gh exited {result.returncode}"
        raise _GhError(detail)
    return cast(dict[str, object], repository), alias_errors


def _lookup_state(repository: dict[str, object], alias_errors: dict[str, str], number: int) -> PrState:
    alias = f"pr{number}"
    node = repository.get(alias)
    if not isinstance(node, dict):
        return PrState("UNKNOWN", alias_errors.get(alias, "not found"))
    lookup = cast(dict[str, object], node)
    details = parse_details(lookup)
    if lookup.get("merged") is True:
        return PrState("MERGED", details=details)
    state = str(lookup.get("state") or "")
    if state in ("OPEN", "MERGED", "CLOSED"):
        return PrState(cast(State, state), details=details)
    return PrState("UNKNOWN", f"unexpected state {state!r}")


def _int(value: object) -> int:
    return value if isinstance(value, int) else 0


def parse_details(node: dict[str, object]) -> PrDetails:
    requested = any(
        _dict(request.get("requestedReviewer")).get("isViewer") is True
        for request in _nodes(node.get("reviewRequests"))
    )
    head = next(iter(_nodes(node.get("commits"))), dict[str, object]())
    rollup = _dict(_dict(head.get("commit")).get("statusCheckRollup"))
    return PrDetails(
        additions=_int(node.get("additions")),
        deletions=_int(node.get("deletions")),
        changed_files=_int(node.get("changedFiles")),
        draft=node.get("isDraft") is True,
        review_decision=str(node.get("reviewDecision") or ""),
        checks=str(rollup.get("state") or ""),
        authored_by_viewer=node.get("viewerDidAuthor") is True,
        review_requested=requested,
    )


@dataclass(frozen=True)
class RepoResolution:
    states: dict[int, PrState]
    chains: list[Chain]
    error: str = ""


def resolve_repo(owner: str, repo: str, numbers: Sequence[int], runner: GhRunner = run_gh) -> RepoResolution:
    """States for ``numbers`` and the repo's chains, built from its full open-PR list."""
    wanted = sorted(set(numbers))
    chunks = [wanted[i : i + LOOKUPS_PER_QUERY] for i in range(0, len(wanted), LOOKUPS_PER_QUERY)] or [[]]
    states: dict[int, PrState] = {}
    open_prs: list[OpenPr] = []
    try:
        cursor: str | None = None
        for page in range(MAX_OPEN_PAGES):
            lookups = chunks[0] if page == 0 else []
            repository, alias_errors = _run(runner, build_query(owner, repo, lookups, open_list=True, after=cursor))
            for number in lookups:
                states[number] = _lookup_state(repository, alias_errors, number)
            listing = _dict(repository.get("open"))
            open_prs.extend(parse_open_pr(node) for node in _nodes(listing))
            info = _dict(listing.get("pageInfo"))
            if not info.get("hasNextPage"):
                break
            cursor = str(info.get("endCursor") or "")
        else:
            raise _GhError(f"more than {MAX_OPEN_PAGES * 100} open PRs")
        for chunk in chunks[1:]:
            repository, alias_errors = _run(runner, build_query(owner, repo, chunk, open_list=False))
            for number in chunk:
                states[number] = _lookup_state(repository, alias_errors, number)
    except _GhError as exc:
        # Chains need the complete open list, so a partial answer yields none.
        return RepoResolution({n: states.get(n, PrState("UNKNOWN", str(exc))) for n in wanted}, [], str(exc))
    return RepoResolution(states, build_chains(open_prs))


def resolve(refs: Iterable[PrRef], *, runner: GhRunner = run_gh, max_workers: int = 8) -> Resolution:
    """States for ``refs``, and every chain that includes one of them. Repositories are queried in parallel."""
    started = time.perf_counter()
    by_repo: dict[tuple[str, str], list[int]] = defaultdict(list)
    for ref in refs:
        by_repo[(ref.owner, ref.repo)].append(ref.number)
    repos = sorted(by_repo)
    with ThreadPoolExecutor(max_workers=max(1, min(max_workers, len(repos) or 1))) as pool:

        def resolve_one(key: tuple[str, str]) -> RepoResolution:
            return resolve_repo(key[0], key[1], by_repo[key], runner)

        resolved = list(pool.map(resolve_one, repos))

    states: dict[PrRef, PrState] = {}
    chains: list[RepoChain] = []
    failed: dict[str, str] = {}
    for (owner, repo), result in zip(repos, resolved, strict=True):
        if result.error:
            failed[f"{owner}/{repo}"] = result.error
        for number, status in sorted(result.states.items()):
            states[PrRef(owner, repo, number)] = status
        wanted = set(by_repo[(owner, repo)])
        chains.extend(RepoChain.of(owner, repo, chain) for chain in result.chains if wanted.intersection(chain.members))
    return Resolution(states, chains, failed, round((time.perf_counter() - started) * 1000))


def resolve_pr_states(refs: Iterable[PrRef], *, runner: GhRunner = run_gh) -> dict[PrRef, PrState]:
    """Just the state of each PR in ``refs``."""
    return resolve(refs, runner=runner).states
