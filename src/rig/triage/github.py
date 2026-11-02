"""Strict, paginated GitHub reads. A failed repository never becomes an empty queue."""

from __future__ import annotations

import hashlib
import subprocess
from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import Annotated

from pydantic import Field

from rig.github_prs import PrRef
from rig.triage.models import Activity, Item, Kind
from rig.typed_json import decode_json
from rig.workspace.engine import config_file_path


@dataclass(frozen=True, slots=True)
class Project:
    repo: str
    enabled: bool = True
    archived: bool = False


@dataclass(frozen=True, slots=True)
class Registry:
    projects: list[Project]


def repositories(config: Path | None = None) -> list[str]:
    """Enabled, nonarchived managed repositories; invalid config is a hard error."""
    registry = decode_json(Registry, (config or config_file_path()).read_text(encoding="utf-8"))
    slugs: set[str] = set()
    for project in registry.projects:
        if not project.enabled or project.archived:
            continue
        slug = project.repo.removeprefix("git@github.com:").removeprefix("https://github.com/").removesuffix(".git")
        slugs.add(PrRef.parse(f"{slug}#1").slug)
    if not slugs:
        raise ValueError("No enabled managed repositories")
    return sorted(slugs)


@dataclass(frozen=True, slots=True)
class Label:
    name: str


@dataclass(frozen=True, slots=True)
class Labels:
    nodes: list[Label] = field(default_factory=list[Label])


@dataclass(frozen=True, slots=True)
class Node:
    number: int
    title: str
    state: str
    created_at: Annotated[str, Field(alias="createdAt")]
    updated_at: Annotated[str, Field(alias="updatedAt")]
    labels: Labels = field(default_factory=Labels)
    head_ref_oid: Annotated[str, Field(alias="headRefOid")] = ""
    is_draft: Annotated[bool, Field(alias="isDraft")] = False
    merge_state_status: Annotated[str, Field(alias="mergeStateStatus")] = "UNKNOWN"
    additions: int = 0
    deletions: int = 0
    body: str | None = None

    def item(self, repo: str, kind: Kind) -> Item:
        priorities = [
            int(label.name[-1])
            for label in self.labels.nodes
            if label.name.lower()
            in {"p0", "p1", "p2", "p3", "priority: p0", "priority: p1", "priority: p2", "priority: p3"}
        ]
        readiness = 0 if self.merge_state_status == "CLEAN" else 1 if self.merge_state_status == "BEHIND" else 2
        if self.is_draft or self.merge_state_status == "UNKNOWN":
            readiness = 3
        return Item(
            repo,
            self.number,
            kind,
            self.title,
            self.state,
            self.created_at,
            self.updated_at,
            self.head_ref_oid,
            min(priorities, default=4),
            readiness if kind == "pr" else 0,
            self.additions + self.deletions,
            body=self.body,
        )


@dataclass(frozen=True, slots=True)
class Connection:
    nodes: list[Node]


@dataclass(frozen=True, slots=True)
class Repository:
    items: Connection


@dataclass(frozen=True, slots=True)
class Data:
    repository: Repository


@dataclass(frozen=True, slots=True)
class Page:
    data: Data
    errors: list[object] = field(default_factory=list[object])


COMMON_FIELDS = "number title body state createdAt updatedAt labels(first:100) { nodes { name } }"
PR_FIELDS = "headRefOid isDraft mergeStateStatus additions deletions"


def run(args: list[str]) -> str:
    """Bounded, read-only authenticated gh transport."""
    result = subprocess.run(
        ["gh", *args],
        capture_output=True,
        text=True,
        encoding="utf-8",
        check=True,
        timeout=60,
        stdin=subprocess.DEVNULL,
    )
    return result.stdout


def fetch(repo: str, kind: Kind) -> list[Item]:
    """GraphQL cursor pagination rather than an arbitrary PR/issue list limit."""
    ref = PrRef.parse(f"{repo}#1")
    connection = "pullRequests" if kind == "pr" else "issues"
    fields = f"{COMMON_FIELDS} {PR_FIELDS}" if kind == "pr" else COMMON_FIELDS
    query = (
        'query($endCursor: String) { repository(owner: "' + ref.owner + '", name: "' + ref.repo + '") { '
        f"items: {connection}(first:100, after:$endCursor, states:OPEN) {{ "
        f"nodes {{ {fields} }} pageInfo {{ hasNextPage endCursor }} " + "} } }"
    )
    pages = decode_json(list[Page], run(["api", "graphql", "--paginate", "--slurp", "-f", f"query={query}"]))
    if not pages or any(page.errors for page in pages):
        raise ValueError(f"Incomplete GitHub response for {repo}")
    return [node.item(ref.slug, kind) for page in pages for node in page.data.repository.items.nodes]


def observe(item: Item) -> Item:
    """Explicit lookup distinguishes merged/closed from a missing open-list entry."""
    command = "pr" if item.kind == "pr" else "issue"
    fields = "number,title,body,state,createdAt,updatedAt,labels"
    if item.kind == "pr":
        fields += ",headRefOid,isDraft,mergeStateStatus,additions,deletions"
    raw = run([command, "view", str(item.number), "--repo", item.repo, "--json", fields])
    # gh view returns labels as a list; GraphQL returns a connection.
    node = decode_json(ViewNode, raw)
    return replace(node.normalized().item(item.repo, item.kind), in_scope=item.in_scope)


@dataclass(frozen=True, slots=True)
class ViewNode:
    number: int
    title: str
    state: str
    created_at: Annotated[str, Field(alias="createdAt")]
    updated_at: Annotated[str, Field(alias="updatedAt")]
    labels: list[Label]
    head_ref_oid: Annotated[str, Field(alias="headRefOid")] = ""
    is_draft: Annotated[bool, Field(alias="isDraft")] = False
    merge_state_status: Annotated[str, Field(alias="mergeStateStatus")] = "UNKNOWN"
    additions: int = 0
    deletions: int = 0
    body: str | None = None

    def normalized(self) -> Node:
        return Node(
            self.number,
            self.title,
            self.state,
            self.created_at,
            self.updated_at,
            Labels(self.labels),
            self.head_ref_oid,
            self.is_draft,
            self.merge_state_status,
            self.additions,
            self.deletions,
            self.body,
        )


@dataclass(frozen=True, slots=True)
class Author:
    login: str


@dataclass(frozen=True, slots=True)
class Discussion:
    id: int
    user: Author | None
    body: str | None = None
    updated_at: str = ""
    submitted_at: str = ""
    state: str = "COMMENTED"
    commit_id: str = ""


def activity(item: Item) -> list[Activity]:
    """Paginated comments and submitted reviews, with actor and commit attribution."""
    ref = PrRef.parse(item.ref)
    result: list[Activity] = []
    routes = [f"issues/{ref.number}/comments"]
    if item.kind == "pr":
        routes.append(f"pulls/{ref.number}/reviews")
        routes.append(f"pulls/{ref.number}/comments")
    for route in routes:
        pages = decode_json(
            list[list[Discussion]], run(["api", f"repos/{ref.slug}/{route}?per_page=100", "--paginate", "--slurp"])
        )
        for page in pages:
            for row in page:
                at = row.updated_at or row.submitted_at
                if not at:  # A pending review is private, not a submitted interaction.
                    continue
                result.append(
                    Activity(
                        f"{ref.slug}/{route}/{row.id}/{at}/{row.state}/"
                        + hashlib.sha256((row.body or "").encode("utf-8")).hexdigest(),
                        at,
                        row.user.login if row.user else "deleted-user",
                        f"github:{row.state.lower()}",
                        row.commit_id,
                        row.body or "",
                    )
                )
    return sorted(result, key=lambda event: (event.at, event.key))
