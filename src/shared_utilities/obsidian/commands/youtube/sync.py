"""End-to-end continuous fetch and incremental triage loop."""

from __future__ import annotations

import typer
from rich.console import Console

from shared_utilities.obsidian.commands.youtube.fetch import fetch_youtube_data
from shared_utilities.obsidian.commands.youtube.paths import DEFAULT_CHROME_PROFILE
from shared_utilities.obsidian.commands.youtube.triage import triage_videos

console = Console()


def sync_all(
    source: str = typer.Option("watch_later.json", help="Primary source to triage after fetch"),
    profile: str = typer.Option(DEFAULT_CHROME_PROFILE, help="Chrome profile for yt-dlp cookies"),
    workers: int = typer.Option(10, help="Concurrent workers for Jev classification"),
) -> None:
    """Full continuous loop: fetch latest playlists & watch history, then run incremental Jev triage."""
    console.print("[bold blue]=== Step 1: Fetching YouTube Data ===[/bold blue]")
    fetch_youtube_data(target="all", profile=profile, limit=None)

    console.print("\n[bold blue]=== Step 2: Incremental Jev Triage ===[/bold blue]")
    triage_videos(source=source, sample=None, workers=workers, apply=True, force=False)
