"""Common .gitignore governance manager.

Audits, inspects, and synchronizes common .gitignore rules across repositories
in the personal estate virtual monorepo according to policy in config/repo_policies.json.
"""

from __future__ import annotations

import pathlib
from collections.abc import Sequence
from typing import Required, TypedDict

from shared_utilities.repo_governance.policy_config import (
    GitignoreEntry,
    PolicyConfig,
    load_policy_config,
)

__all__ = [
    "EstateGitignoreResult",
    "GitignoreResult",
    "align_gitignore",
    "audit_estate_gitignores",
    "inspect_gitignore",
    "sync_estate_gitignores",
]


class GitignoreResult(TypedDict, total=False):
    """Outcome of a .gitignore inspection or alignment, optionally tagged with its repo."""

    status: Required[str]
    is_aligned: bool
    file: str
    languages: list[str]
    missing: list[str]
    missing_lines: list[str]
    added: list[str]


class EstateGitignoreResult(GitignoreResult):
    """A :class:`GitignoreResult` tagged with the repository it describes."""

    repo_name: str
    repo_path: str


def inspect_gitignore(
    repo_path: pathlib.Path,
    config: PolicyConfig | None = None,
    languages: Sequence[str] | None = None,
) -> GitignoreResult:
    """Inspects whether the root .gitignore holds every configured entry.

    The required entries come from `config/repo_policies.json`, resolved for
    this repo's profile and detected or selected languages.
    """
    cfg = config or load_policy_config()
    resolved_languages = cfg.resolve_languages(repo_path.name, repo_path=repo_path, explicit_languages=languages)
    entries = cfg.gitignore_entries(repo_path.name, repo_path=repo_path, languages=resolved_languages)
    gitignore_file = repo_path / ".gitignore"

    if not entries:
        return {
            "status": "NO POLICY",
            "is_aligned": True,
            "languages": list(resolved_languages),
            "missing": [],
            "missing_lines": [],
            "file": str(gitignore_file),
        }

    if not gitignore_file.exists():
        missing_lines = [line for e in entries for line in e.write]
        return {
            "status": "MISSING",
            "is_aligned": False,
            "languages": list(resolved_languages),
            "missing": [e.name for e in entries],
            "missing_lines": missing_lines,
            "file": str(gitignore_file),
        }

    content = gitignore_file.read_text(encoding="utf-8")
    missing_entries: list[GitignoreEntry] = []
    missing_lines: list[str] = []

    for e in entries:
        unmet = e.missing_lines(content)
        if unmet:
            missing_entries.append(e)
            missing_lines.extend(unmet)

    if not missing_entries:
        return {
            "status": "CONFIGURED",
            "is_aligned": True,
            "languages": list(resolved_languages),
            "missing": [],
            "missing_lines": [],
            "file": str(gitignore_file),
        }

    listed = ", ".join(sorted(missing_lines))
    return {
        "status": f"MISSING {listed}",
        "is_aligned": False,
        "languages": list(resolved_languages),
        "missing": [e.name for e in missing_entries],
        "missing_lines": missing_lines,
        "file": str(gitignore_file),
    }


def align_gitignore(
    repo_path: pathlib.Path,
    dry_run: bool = False,
    config: PolicyConfig | None = None,
    languages: Sequence[str] | None = None,
) -> GitignoreResult:
    """Appends any configured .gitignore entries the file is missing.

    Only missing lines are appended, so re-running is a no-op rather than a
    source of duplicate lines.
    """
    cfg = config or load_policy_config()
    resolved_languages = cfg.resolve_languages(repo_path.name, repo_path=repo_path, explicit_languages=languages)
    entries = cfg.gitignore_entries(repo_path.name, repo_path=repo_path, languages=resolved_languages)
    gitignore_file = repo_path / ".gitignore"

    if not entries:
        return {
            "status": "no_policy",
            "file": str(gitignore_file),
            "languages": list(resolved_languages),
            "added": [],
        }

    content = gitignore_file.read_text(encoding="utf-8") if gitignore_file.exists() else ""

    missing_by_entry: dict[GitignoreEntry, list[str]] = {}
    for e in entries:
        unmet = e.missing_lines(content)
        if unmet:
            missing_by_entry[e] = unmet

    if not missing_by_entry:
        return {
            "status": "already_configured",
            "file": str(gitignore_file),
            "languages": list(resolved_languages),
            "added": [],
        }

    appended = "".join(e.render_missing(unmet) for e, unmet in missing_by_entry.items())
    new_content = (content + appended) if content else appended.lstrip("\n")

    if not dry_run:
        gitignore_file.write_text(new_content, encoding="utf-8")

    added_lines = [line for lines in missing_by_entry.values() for line in lines]
    return {
        "status": "aligned",
        "file": str(gitignore_file),
        "languages": list(resolved_languages),
        "added": added_lines,
    }


def _discover_repos(estate_root: pathlib.Path, repos: Sequence[str] | None = None) -> list[pathlib.Path]:
    """Discovers git repository roots within the estate directory."""
    if repos:
        targets: list[pathlib.Path] = []
        for name in repos:
            candidate = estate_root / name
            if candidate.is_dir() and (candidate / ".git").exists():
                targets.append(candidate)
        return sorted(targets)

    found: list[pathlib.Path] = []
    if not estate_root.is_dir():
        return found

    for child in estate_root.iterdir():
        if child.is_dir() and (child / ".git").exists():
            found.append(child)
    return sorted(found)


def audit_estate_gitignores(
    estate_root: pathlib.Path,
    repos: Sequence[str] | None = None,
    config: PolicyConfig | None = None,
    languages: Sequence[str] | None = None,
) -> list[EstateGitignoreResult]:
    """Audits common .gitignore alignment across repositories in the estate."""
    targets = _discover_repos(estate_root, repos)
    results: list[EstateGitignoreResult] = []

    for target in targets:
        inspection = inspect_gitignore(target, config=config, languages=languages)
        entry: EstateGitignoreResult = {"repo_name": target.name, "repo_path": str(target), **inspection}
        results.append(entry)

    return results


def sync_estate_gitignores(
    estate_root: pathlib.Path,
    repos: Sequence[str] | None = None,
    dry_run: bool = False,
    config: PolicyConfig | None = None,
    languages: Sequence[str] | None = None,
) -> list[EstateGitignoreResult]:
    """Synchronizes common .gitignore rules across repositories in the estate."""
    targets = _discover_repos(estate_root, repos)
    results: list[EstateGitignoreResult] = []

    for target in targets:
        alignment = align_gitignore(target, dry_run=dry_run, config=config, languages=languages)
        entry: EstateGitignoreResult = {"repo_name": target.name, "repo_path": str(target), **alignment}
        results.append(entry)

    return results
