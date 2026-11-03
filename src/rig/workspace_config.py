"""This machine's `~/.workspace/config.json`: settings that differ between machines.

`WORKSPACE_HOME` overrides the folder. A missing or malformed file reads as empty, so
every setting here falls back to its default.

`tools.estate.skip_repos` lists managed-project names (as in
`config/managed-projects.json`) that must never be cloned or registered in Orca on this
machine, while other machines still get them:

```json
{ "tools": { "estate": { "skip_repos": ["hearth"] } } }
```
"""

from __future__ import annotations

import os
from dataclasses import dataclass
from pathlib import Path

from pydantic import StrictStr

from rig.typed_json import Lenient, try_decode_json

#: Where the skip list lives, as shown in messages.
SKIP_REPOS_KEY = "tools.estate.skip_repos"


def workspace_config_path() -> Path:
    """`~/.workspace/config.json`, or `config.json` in `WORKSPACE_HOME` when that is set."""
    configured = os.environ.get("WORKSPACE_HOME")
    return (Path(configured).expanduser() if configured else Path.home() / ".workspace") / "config.json"


@dataclass(frozen=True, slots=True)
class _EstateConfig:
    skip_repos: Lenient[tuple[StrictStr, ...]] = None


@dataclass(frozen=True, slots=True)
class _Tools:
    estate: Lenient[_EstateConfig] = None


@dataclass(frozen=True, slots=True)
class _WorkspaceConfig:
    tools: Lenient[_Tools] = None


def load_skip_repos(config_path: Path | None = None) -> frozenset[str]:
    """The managed-project names this machine never clones or registers; empty when none are listed."""
    try:
        text = (config_path or workspace_config_path()).read_text(encoding="utf-8")
    except OSError:
        return frozenset()
    config = try_decode_json(_WorkspaceConfig, text)
    estate = config.tools.estate if config and config.tools else None
    if estate is None or not estate.skip_repos:
        return frozenset()
    return frozenset(name.strip() for name in estate.skip_repos if name.strip())


def skip_reason() -> str:
    """Why a skipped repo is left alone, for action lines and findings."""
    return f"listed in {SKIP_REPOS_KEY} on this machine"
