"""Project discovery and symlink management for the shared-utilities virtual monorepo.

The ``projects/`` directory at the repository root acts as a virtual monorepo —
peer repositories under the same parent directory (``C:\\code\\personal\\``) are
symlinked (Windows junctions) into ``projects/`` so that tooling can enumerate
all related repos from a single location.

This module provides:
- **Path helpers** — locate the repo root, projects dir, and peer directory.
- **Discovery** — scan the peer directory for git repos not yet linked.
- **Linking / unlinking** — create or remove junctions in ``projects/``.
- **Listing** — enumerate linked projects with summaries from AGENTS.md / README.md.
"""

from __future__ import annotations

import os
import re
import subprocess
from dataclasses import dataclass
from pathlib import Path

# ---------------------------------------------------------------------------
# Path helpers
# ---------------------------------------------------------------------------


def get_repo_root() -> Path:
    """Return the root of this repository (two levels above ``src/desktop_manager/``)."""
    return Path(__file__).resolve().parents[2]


def get_projects_dir() -> Path:
    """Return the ``projects/`` directory at the repo root (may not exist yet)."""
    return get_repo_root() / "projects"


def get_peer_dir() -> Path:
    """Return the parent directory where sibling repos live (e.g. ``C:\\code\\personal\\``)."""
    return get_repo_root().parent


# ---------------------------------------------------------------------------
# Repo summary extraction (mirrors workspace repo pattern)
# ---------------------------------------------------------------------------


def extract_repo_summary(repo_path: Path) -> str:
    """Return a one-line description from ``AGENTS.md`` or ``README.md``.

    Looks for the first non-blank paragraph after the top-level ``#`` heading.
    Falls back to an ``## OVERVIEW`` section if the first paragraph looks like
    auto-generated front-matter.
    """
    for filename in ("AGENTS.md", "README.md"):
        candidate = repo_path / filename
        if not candidate.is_file():
            continue
        summary = _extract_summary_from_file(candidate)
        if summary:
            return summary
    return ""


def _extract_summary_from_file(path: Path) -> str:
    """Read *path* and return the first descriptive paragraph after the H1."""
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return ""

    lines = text.splitlines()

    # Pass 1: first paragraph after H1
    found_h1 = False
    paragraph_lines: list[str] = []

    for line in lines:
        stripped = line.strip()

        if not found_h1:
            if re.match(r"^#\s+\S", stripped):
                found_h1 = True
            continue

        if re.match(r"^#{1,6}\s", stripped):
            break

        if stripped:
            paragraph_lines.append(stripped)
        elif paragraph_lines:
            break

    candidate = _strip_markdown_inline(" ".join(paragraph_lines)) if paragraph_lines else ""

    # Discard auto-generated front-matter and fall back to OVERVIEW
    if candidate and re.match(r"^\s*(Generated:|Parent:|Commit:|Version:)", candidate, re.IGNORECASE):
        candidate = ""

    if candidate:
        return candidate

    # Pass 2: first paragraph under ## OVERVIEW
    in_overview = False
    overview_lines: list[str] = []

    for line in lines:
        stripped = line.strip()

        if re.match(r"^##\s+OVERVIEW\s*$", stripped, re.IGNORECASE):
            in_overview = True
            continue

        if not in_overview:
            continue

        if re.match(r"^#{1,6}\s", stripped):
            break

        if stripped:
            overview_lines.append(stripped)
        elif overview_lines:
            break

    if overview_lines:
        return _strip_markdown_inline(" ".join(overview_lines))

    return ""


def _strip_markdown_inline(text: str) -> str:
    """Remove common Markdown inline markup, returning plain text."""
    text = re.sub(r"\[([^\]]+)\]\([^)]*\)", r"\1", text)  # links
    text = re.sub(r"\*{1,3}([^*]+)\*{1,3}", r"\1", text)  # bold / italic
    text = re.sub(r"_{1,2}([^_]+)_{1,2}", r"\1", text)  # underscores
    text = re.sub(r"`([^`]+)`", r"\1", text)  # inline code
    return text.strip()


# ---------------------------------------------------------------------------
# Data model
# ---------------------------------------------------------------------------


@dataclass
class ProjectInfo:
    """Metadata for a discovered or linked project."""

    name: str
    path: Path
    summary: str
    is_linked: bool


def infer_repo_name(repo_url: str) -> str:
    """Infer a local directory name from a git URL or path-like remote."""
    candidate = repo_url.rstrip("/")
    candidate = candidate.rsplit(":", maxsplit=1)[-1] if "://" not in candidate else candidate
    candidate = candidate.rstrip("/")
    name = Path(candidate).name
    if name.endswith(".git"):
        name = name[:-4]
    return name


# ---------------------------------------------------------------------------
# Discovery
# ---------------------------------------------------------------------------


def collect_linked_projects() -> list[ProjectInfo]:
    """Return metadata for every project currently linked in ``projects/``.

    Each entry in ``projects/`` that is a directory or symlink pointing at a
    git repo is included.  The list is sorted by name.
    """
    projects_dir = get_projects_dir()
    if not projects_dir.exists():
        return []

    results: list[ProjectInfo] = []
    for item in sorted(projects_dir.iterdir(), key=lambda p: p.name):
        if not (item.is_dir() or item.is_symlink()):
            continue
        real = item.resolve()
        if not (real / ".git").exists():
            continue
        results.append(
            ProjectInfo(
                name=item.name,
                path=real,
                summary=extract_repo_summary(real),
                is_linked=True,
            )
        )
    return results


def discover_unlinked_projects() -> list[ProjectInfo]:
    """Scan the peer directory for git repos not yet linked in ``projects/``.

    The repo containing this code (``shared-utilities``) is excluded since it
    is the monorepo root itself.
    """
    peer_dir = get_peer_dir()
    if not peer_dir.exists():
        return []

    # Build set of already-linked real paths
    linked_paths: set[Path] = set()
    for proj in collect_linked_projects():
        linked_paths.add(proj.path)

    repo_root_resolved = get_repo_root().resolve()
    results: list[ProjectInfo] = []

    for item in sorted(peer_dir.iterdir(), key=lambda p: p.name):
        if not item.is_dir():
            continue
        resolved = item.resolve()
        # Skip ourselves
        if resolved == repo_root_resolved:
            continue
        # Must be a git repo
        if not (resolved / ".git").exists():
            continue
        # Skip already linked
        if resolved in linked_paths:
            continue
        results.append(
            ProjectInfo(
                name=item.name,
                path=resolved,
                summary=extract_repo_summary(resolved),
                is_linked=False,
            )
        )
    return results


# ---------------------------------------------------------------------------
# Link / unlink operations
# ---------------------------------------------------------------------------


def link_project(project_path: Path, *, name: str | None = None) -> Path:
    """Create a junction (Windows) or symlink (Unix) in ``projects/``.

    Parameters
    ----------
    project_path:
        Absolute path to the git repo to link.
    name:
        Name for the link inside ``projects/``.  Defaults to the directory
        name of *project_path*.

    Returns
    -------
    Path
        The created link path.

    Raises
    ------
    FileExistsError
        If a link with the same name already exists.
    ValueError
        If *project_path* does not contain a ``.git`` directory.
    """
    resolved = project_path.resolve()
    if not (resolved / ".git").exists():
        msg = f"Not a git repository: {resolved}"
        raise ValueError(msg)

    link_name = name or resolved.name
    projects_dir = get_projects_dir()
    projects_dir.mkdir(exist_ok=True)

    link_path = projects_dir / link_name
    if link_path.exists() or link_path.is_symlink():
        msg = f"Already exists: {link_path}"
        raise FileExistsError(msg)

    _create_directory_link(link_path, resolved)
    return link_path


def clone_project(
    repo_url: str,
    *,
    name: str | None = None,
    branch: str | None = None,
    link: bool = True,
) -> tuple[Path, Path | None]:
    """Clone a repository into the peer dir and optionally link it into ``projects/``."""
    repo_name = name or infer_repo_name(repo_url)
    target_path = get_peer_dir() / repo_name
    if target_path.exists():
        msg = f"Already exists: {target_path}"
        raise FileExistsError(msg)

    command = ["git", "clone"]
    if branch:
        command.extend(["--branch", branch])
    command.extend([repo_url, str(target_path)])
    subprocess.run(command, check=True)

    link_path = link_project(target_path, name=repo_name) if link else None
    return target_path, link_path


def _create_directory_link(link_path: Path, resolved: Path) -> None:
    """Create a directory junction or symlink for *resolved* at *link_path*."""
    if os.name == "nt":
        import _winapi  # noqa: PLC0415

        _winapi.CreateJunction(str(resolved), str(link_path))
    else:
        link_path.symlink_to(resolved)


def unlink_project(name: str) -> Path:
    """Remove a junction/symlink from ``projects/``.

    Parameters
    ----------
    name:
        Name of the link to remove.

    Returns
    -------
    Path
        The removed link path.

    Raises
    ------
    FileNotFoundError
        If no link with *name* exists.
    ValueError
        If the path exists but is not a symlink or junction.
    """
    link_path = get_projects_dir() / name

    if not link_path.exists() and not link_path.is_symlink():
        msg = f"No linked project named '{name}'"
        raise FileNotFoundError(msg)

    if link_path.is_symlink() or _is_junction(link_path):
        link_path.rmdir()  # junctions and symlinks are removed with rmdir on Windows
    else:
        msg = f"'{link_path}' is not a symlink or junction — refusing to remove"
        raise ValueError(msg)

    return link_path


def _is_junction(path: Path) -> bool:
    """Return True if *path* is a Windows junction point."""
    if os.name != "nt":
        return False
    try:
        import ctypes  # noqa: PLC0415

        _reparse_point = 0x0400
        attrs = ctypes.windll.kernel32.GetFileAttributesW(str(path))  # pyright: ignore[reportAttributeAccessIssue]
        return bool(attrs != -1 and attrs & _reparse_point)
    except (OSError, AttributeError):
        return False
