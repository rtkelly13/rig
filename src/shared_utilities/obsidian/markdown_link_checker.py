from __future__ import annotations

import json
import re
from collections.abc import Sequence
from pathlib import Path
from typing import TypedDict

_MARKDOWN_LINK_RE = re.compile(r"\[[^\]]+\]\(([^)#]+)(?:#[^)]+)?\)")


class MarkdownLinkIssue(TypedDict):
    path: str
    line: int
    link: str
    resolved_path: str


class MarkdownLinkReport(TypedDict):
    ok: bool
    checked_files: list[str]
    broken: list[MarkdownLinkIssue]


def _iter_markdown_files(path: Path) -> list[Path]:
    if path.is_file():
        return [path] if path.suffix.lower() == ".md" else []
    if not path.is_dir():
        return []
    return sorted(candidate for candidate in path.rglob("*.md") if candidate.is_file())


def _normalize_input_paths(paths: Sequence[Path]) -> list[Path]:
    ordered: list[Path] = []
    seen: set[Path] = set()
    for raw_path in paths:
        resolved = raw_path.expanduser().resolve()
        if resolved in seen:
            continue
        seen.add(resolved)
        ordered.append(resolved)
    return ordered


def _should_check_link(target: str) -> bool:
    if not target:
        return False
    if "://" in target:
        return False
    if target.startswith("mailto:"):
        return False
    if "*" in target or "{{" in target or "<" in target:
        return False
    return target.endswith(".md")


def _scan_markdown_file(path: Path) -> list[MarkdownLinkIssue]:
    issues: list[MarkdownLinkIssue] = []
    for line_number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), start=1):
        for match in _MARKDOWN_LINK_RE.finditer(line):
            target = match.group(1)
            if not _should_check_link(target):
                continue
            resolved_target = (path.parent / target).resolve()
            if resolved_target.exists():
                continue
            issues.append(
                {
                    "path": str(path),
                    "line": line_number,
                    "link": target,
                    "resolved_path": str(resolved_target),
                }
            )
    return issues


def check_markdown_links(paths: Sequence[Path]) -> MarkdownLinkReport:
    normalized_paths = _normalize_input_paths(paths)
    files_to_check: list[Path] = []
    for path in normalized_paths:
        files_to_check.extend(_iter_markdown_files(path))

    seen_files: set[Path] = set()
    ordered_files: list[Path] = []
    for file_path in files_to_check:
        if file_path in seen_files:
            continue
        seen_files.add(file_path)
        ordered_files.append(file_path)

    broken: list[MarkdownLinkIssue] = []
    for file_path in ordered_files:
        broken.extend(_scan_markdown_file(file_path))

    return {
        "ok": not broken,
        "checked_files": [str(path) for path in ordered_files],
        "broken": broken,
    }


def format_markdown_link_report_json(report: MarkdownLinkReport) -> str:
    return json.dumps(report, indent=2, sort_keys=True)
