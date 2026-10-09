"""YouTube metadata extraction via yt-dlp."""

from __future__ import annotations

import json

import typer
from rich.console import Console

from shared_utilities.obsidian.commands.youtube.paths import (
    DEFAULT_CHROME_PROFILE,
    SPECIAL_PLAYLISTS,
    PlaylistSource,
    get_youtube_data_dir,
)
from shared_utilities.tracing import init_tracing, span
from shared_utilities.tracing import run as traced_run

console = Console()


def fetch_youtube_data(
    target: str = typer.Option(
        "all",
        help=(
            "What to fetch: 'all', 'watch-later', 'to-watch', 'development', 'playlists', 'history', or 'subscriptions'"
        ),
    ),
    profile: str = typer.Option(DEFAULT_CHROME_PROFILE, help="Chrome profile specification for yt-dlp cookies"),
    limit: int | None = typer.Option(None, help="Optional maximum number of items to fetch"),
) -> None:
    """Extract YouTube playlist and watch history metadata via yt-dlp into data/youtube/."""
    data_dir = get_youtube_data_dir()
    console.print(f"[cyan]Output directory:[/cyan] {data_dir}")
    console.print(f"[cyan]Using Chrome profile:[/cyan] {profile}")

    selected: dict[str, PlaylistSource]
    if target == "all":
        selected = SPECIAL_PLAYLISTS
    elif target in SPECIAL_PLAYLISTS:
        selected = {target: SPECIAL_PLAYLISTS[target]}
    else:
        console.print(f"[red]Unknown target '{target}'. Choose from: {list(SPECIAL_PLAYLISTS.keys())}[/red]")
        raise typer.Exit(1)

    init_tracing("vault-youtube")
    with span("fetch_youtube_data", target=target):
        for name, source in selected.items():
            url = source.url
            out_file = data_dir / source.filename
            console.print(f"\n[bold green]Fetching {name}...[/bold green] ({url})")
            cmd = [
                "uvx",
                "yt-dlp",
                "--cookies-from-browser",
                profile,
                "--flat-playlist",
                "--dump-single-json",
                url,
            ]
            if limit:
                cmd.extend(["--playlist-items", f"1:{limit}"])

            res = traced_run(cmd, capture_output=True, text=True, check=False)
            if res.returncode != 0:
                console.print(f"[red]Failed to fetch {name}:[/red] {res.stderr[:300]}")
                raise typer.Exit(1)

            try:
                parsed = json.loads(res.stdout)
                out_file.write_text(json.dumps(parsed, indent=2), encoding="utf-8")
                entries_count = len(parsed.get("entries") or [])
                console.print(f"✓ Saved [bold]{entries_count}[/bold] items to {out_file.name}")
            except json.JSONDecodeError as err:
                console.print(f"[red]JSON parse error for {name}:[/red] {err}")
                raise typer.Exit(1) from err

        # Update local DuckDB tables with freshly fetched data
        try:
            from shared_utilities.obsidian.commands.youtube.duckdb import init_duckdb_tables

            init_duckdb_tables()
            console.print("[green]✓ Synced YouTube metadata into DuckDB database (youtube.duckdb)[/green]")
        except Exception as e:
            console.print(f"[yellow]DuckDB sync skipped: {e}[/yellow]")
