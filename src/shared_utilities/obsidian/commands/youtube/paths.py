"""Path helpers, environment configuration, and credential resolution for YouTube triage."""

from __future__ import annotations

import os
import re
import subprocess
import sys
from dataclasses import dataclass
from pathlib import Path

from rich.console import Console

from shared_utilities.obsidian.config import Config

console = Console()

DEFAULT_CHROME_PROFILE = "chrome:Profile 3"


@dataclass(frozen=True, slots=True)
class PlaylistSource:
    """A YouTube feed yt-dlp can dump, and the data file it lands in."""

    url: str
    filename: str


SPECIAL_PLAYLISTS: dict[str, PlaylistSource] = {
    "watch-later": PlaylistSource("https://www.youtube.com/playlist?list=WL", "watch_later.json"),
    "to-watch": PlaylistSource(
        "https://www.youtube.com/playlist?list=PLo9sP7bLtjB4lFCRAmbBa_WFO99TE29T5", "to_watch.json"
    ),
    "development": PlaylistSource(
        "https://www.youtube.com/playlist?list=PLo9sP7bLtjB4IXmj9PNSkUyx04-8gDRf0", "development.json"
    ),
    "playlists": PlaylistSource("https://www.youtube.com/feed/playlists", "playlists.json"),
    "history": PlaylistSource("https://www.youtube.com/feed/history", "watch_history.json"),
    "subscriptions": PlaylistSource("https://www.youtube.com/feed/channels", "subscriptions.json"),
}


def get_youtube_data_dir() -> Path:
    """Return the gitignored data/youtube directory in the git vault."""
    cfg = Config()
    vault_root = cfg.vault_path.parent
    data_dir = vault_root / "data" / "youtube"
    data_dir.mkdir(parents=True, exist_ok=True)
    return data_dir


def get_triage_tsv_path() -> Path:
    """Return path to data/youtube_triage.tsv."""
    cfg = Config()
    return cfg.vault_path.parent / "data" / "youtube_triage.tsv"


def get_triage_cache_path() -> Path:
    """Return path to incremental Jev decision cache."""
    return get_youtube_data_dir() / "triage_cache.json"


def get_api_key() -> str:
    """Resolve Jev API key from environment or 1Password."""
    key = os.environ.get("TYPESAFE_API_KEY")
    if key:
        return key

    try:
        res = subprocess.run(
            ["op", "read", "op://Dev/Jev API Key/credential"],
            capture_output=True,
            text=True,
            check=True,
            timeout=15,
        )
        return res.stdout.strip()
    except (OSError, subprocess.SubprocessError) as e:
        console.print(f"[red]Error retrieving TYPESAFE_API_KEY from 1Password: {e}[/red]")
        sys.exit(1)


def find_vault_indexed_video_ids(vault_path: Path) -> set[str]:
    """Scan markdown files in the vault to collect already-indexed YouTube video IDs."""
    ids: set[str] = set()
    yt_regex = re.compile(r"(?:youtube\.com/watch\?v=|youtu\.be/)([a-zA-Z0-9_-]{11})")
    for md in vault_path.rglob("*.md"):
        try:
            content = md.read_text(encoding="utf-8", errors="ignore")
            for m in yt_regex.finditer(content):
                ids.add(m.group(1))
        except OSError:
            continue
    return ids
