"""Typed dictionaries for domain objects that flow through the system.

These replace ``dict[str, Any]`` in function signatures so that consumers get
real key-completion and type-narrowing instead of opaque ``Any``.

Guideline
---------
* ``QueueItemDict`` – the **read** shape (every field present, mirrors a DB row).
* Other TypedDicts – used at API boundaries for data that has a known, stable shape.
* Genuinely dynamic data (external API responses, arbitrary config) should stay
  ``dict[str, Any]``.
"""

from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path
from typing import TypedDict

# ── Queue pipeline ────────────────────────────────────────────────────────────


class QueueItemDict(TypedDict):
    """Full queue item as returned by the DB layer (all fields present)."""

    bid: str
    source: str
    url: str
    title: str
    cat: str
    cat_s: str
    notes: str
    summary: str
    error: str
    depth: int
    priority: int
    enrichment_attempted: bool
    status: str
    folder_path: list[str]
    tags: list[str]
    draft_content: str
    quality_score: float
    created_at: int
    updated_at: int


class QualityQueuedRow(TypedDict):
    """Partial projection returned by ``get_quality_queued``."""

    bid: str
    title: str
    quality_score: float
    status: str


# ── Browser bookmarks ─────────────────────────────────────────────────────────


class BookmarkRow(TypedDict):
    """A single bookmark as extracted from Chrome, Firefox, or Netscape HTML."""

    url: str
    title: str
    folder_path: list[str]
    source: str


# ── Quality / ranking ─────────────────────────────────────────────────────────


class QualityMetrics(TypedDict):
    """Inner metrics dict produced by ``calculate_item_score``."""

    words: int
    in_links: int
    out_links: int
    pagerank: float
    tag_value: float
    completeness: bool
    duplicate_penalty: float


class QualityScore(TypedDict):
    """Return value of ``calculate_item_score``."""

    score: float
    metrics: QualityMetrics


class RankedNote(TypedDict):
    """A single note in the ranked quality results."""

    path: str
    title: str
    score: float
    metrics: QualityMetrics
    tags: list[str]
    created_at: int
    updated_at: int


# ── Link integrity ────────────────────────────────────────────────────────────


@dataclass(frozen=True, slots=True)
class BrokenLink:
    """A wikilink pointing to a non-existent note."""

    source: str
    target: str
    line: int
    context: str


@dataclass(frozen=True, slots=True)
class UnlinkedMention:
    """A note title appearing in text without a wikilink."""

    source: str
    mention: str
    target: str


@dataclass(frozen=True, slots=True)
class LinkReport:
    """Combined output of ``run_list_links``."""

    broken: tuple[BrokenLink, ...]
    unlinked: tuple[UnlinkedMention, ...]


@dataclass(frozen=True, slots=True)
class FixLinksResult:
    """Output of ``run_fix_links``."""

    broken_found: int
    fixed: int


# ── Web cache ─────────────────────────────────────────────────────────────────


class WebCacheMeta(TypedDict):
    """Metadata written alongside cached web content."""

    url: str
    status: int | None
    content_type: str
    fetched_at: int
    raw_path: str
    title: str
    error: str


class WebCacheResult(TypedDict):
    """Return value of ``write_web_cache``."""

    norm_url: str
    paths: dict[str, Path]
    meta: WebCacheMeta
    used_cache: bool


# ── Enrichment ────────────────────────────────────────────────────────────────


class EnrichmentContext(TypedDict, total=False):
    """Optional context passed to enrichment plugins."""

    x_session: dict[str, str] | None
    user_data_dir: str | None


# ── Conflict detection ────────────────────────────────────────────────────────


class ConflictFile(TypedDict):
    """A sync conflict file found in the vault."""

    type: str
    conflict_path: Path
    original_path: Path | None


# ── Host rules ────────────────────────────────────────────────────────────────


class HostRuleDict(TypedDict):
    """A single host rule row as returned by the DB layer."""

    host: str
    category: str
    note_type: str
    blocked: bool
    redirector: bool
    match_subdomains: bool
    enabled: bool
    priority: int
    reason: str
    source: str
    created_at: int
    updated_at: int


class HostRuleInput(TypedDict, total=False):
    """Writable host rule fields for inserts and updates."""

    category: str
    note_type: str
    blocked: bool
    redirector: bool
    match_subdomains: bool
    enabled: bool
    priority: int
    reason: str
    source: str


class HostRuleMatchResult(TypedDict):
    """Resolved host-rule evaluation details for a URL."""

    original_url: str
    normalized_url: str
    original_host: str
    initial_rule: HostRuleDict | None
    resolved: bool
    final_url: str
    final_host: str
    final_rule: HostRuleDict | None
    blocked: bool
    category: str
    note_type: str


# ── DB consistency ────────────────────────────────────────────────────────────


class DbConsistencyResult(TypedDict):
    """Return value of ``db_consistency``."""

    path: str
    exists: bool
    version_expected: str
    added_columns: list[str]
    status: str
