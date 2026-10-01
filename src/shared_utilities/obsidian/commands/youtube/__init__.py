"""YouTube data ingestion, watch-history cross-referencing, Jev triage, and cleanup."""

from __future__ import annotations

import typer

from shared_utilities.obsidian.commands.youtube.cleanup import cleanup_subscriptions, cleanup_watch_later
from shared_utilities.obsidian.commands.youtube.duckdb import (
    evaluate_subscription_usage,
    init_duckdb_tables,
    print_subscription_usage_report,
)
from shared_utilities.obsidian.commands.youtube.fetch import fetch_youtube_data
from shared_utilities.obsidian.commands.youtube.paths import (
    DEFAULT_CHROME_PROFILE,
    SPECIAL_PLAYLISTS,
    find_vault_indexed_video_ids,
    get_api_key,
    get_triage_cache_path,
    get_triage_tsv_path,
    get_youtube_data_dir,
)
from shared_utilities.obsidian.commands.youtube.promote import build_video_index_content, promote_to_vault
from shared_utilities.obsidian.commands.youtube.sync import sync_all
from shared_utilities.obsidian.commands.youtube.taxonomy import (
    ACTION_CHOICES,
    DOMAIN_CHOICES,
    DOMAIN_TO_VAULT_FOLDER,
    QUALITY_LEVELS,
    TIME_SENSITIVITY,
    determine_action,
    determine_action_with_reason,
)
from shared_utilities.obsidian.commands.youtube.triage import triage_videos

app = typer.Typer(
    help="[bold red]YouTube[/bold red]: Ingest playlists, cross-reference watch history, and run Jev triage.",
    no_args_is_help=True,
)

app.command("fetch")(fetch_youtube_data)
app.command("triage")(triage_videos)
app.command("promote")(promote_to_vault)
app.command("sync")(sync_all)
app.command("cleanup")(cleanup_watch_later)
app.command("cleanup-subs")(cleanup_subscriptions)
app.command("subscriptions")(print_subscription_usage_report)

__all__ = [
    "ACTION_CHOICES",
    "DEFAULT_CHROME_PROFILE",
    "DOMAIN_CHOICES",
    "DOMAIN_TO_VAULT_FOLDER",
    "QUALITY_LEVELS",
    "SPECIAL_PLAYLISTS",
    "TIME_SENSITIVITY",
    "app",
    "build_video_index_content",
    "cleanup_watch_later",
    "determine_action",
    "determine_action_with_reason",
    "evaluate_subscription_usage",
    "fetch_youtube_data",
    "find_vault_indexed_video_ids",
    "get_api_key",
    "get_triage_cache_path",
    "get_triage_tsv_path",
    "get_youtube_data_dir",
    "init_duckdb_tables",
    "promote_to_vault",
    "sync_all",
    "triage_videos",
]
