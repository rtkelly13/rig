"""Where the estate is: the code root, its clones, and paths rendered for a table.

Shared by the `estate` command modules. A leaf: it imports no command module,
so any of them can use it without an import cycle.
"""

from __future__ import annotations

import datetime as dt
import pathlib
import subprocess

from rich.console import Console

from shared_utilities.estate import discovery


def code_root(explicit: str | None) -> pathlib.Path:
    """Return the code root to scan.

    Prefers an explicit path, then `PERSONAL_REPOS_DIR` via the governance
    helper, so both tools agree on where the estate lives.
    """
    if explicit:
        return pathlib.Path(explicit).expanduser().resolve()
    from shared_utilities.repo_governance.align_repo_conventions import personal_repos_dir

    return personal_repos_dir().resolve()


def ago(delta: dt.timedelta | None) -> str:
    if delta is None:
        return "just now"
    hours = int(delta.total_seconds() // 3600)
    if hours < 1:
        return f"{int(delta.total_seconds() // 60)}m ago"
    return f"{hours}h ago" if hours < 48 else f"{hours // 24}d ago"


def clones(root: pathlib.Path, *, refresh: bool, quiet: bool, err: Console) -> list[pathlib.Path]:
    """Resolve the clone list, reporting cache provenance to *err*."""
    discovered = discovery.repos(root, refresh=refresh)
    if not quiet:
        age = discovery.cache_age(root)
        provenance = f"cached {ago(age)}" if discovered.from_cache and age else "freshly scanned"
        err.print(f"[dim]{len(discovered.paths)} clones under {root} ({provenance})[/dim]")
    return discovered.paths


def short(path: pathlib.Path | str, clone: pathlib.Path) -> str:
    """Render *path* relative to *clone* when it is inside it, else in full.

    A worktree can live outside its clone, so `relative_to` can raise here.
    """
    candidate = pathlib.Path(path)
    try:
        return candidate.relative_to(clone).as_posix()
    except ValueError:
        return str(candidate)


def one_clone(path: str | None) -> pathlib.Path:
    """Resolve a single clone: the given path, or the repo containing the cwd."""
    if path:
        return pathlib.Path(path).expanduser().resolve()
    done = subprocess.run(["git", "rev-parse", "--show-toplevel"], capture_output=True, text=True, check=False)
    return pathlib.Path(done.stdout.strip()) if done.returncode == 0 else pathlib.Path.cwd()
