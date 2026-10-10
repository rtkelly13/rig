"""YouTube Watch Later cleanup via InnerTube API with randomized anti-bot jitter and burst rests."""

from __future__ import annotations

import csv
import hashlib
import http.cookiejar
import os
import random
import tempfile
import time
from dataclasses import dataclass
from pathlib import Path
from typing import Annotated

import httpx
import typer
from pydantic import Field, StrictStr
from rich.console import Console

from shared_utilities.obsidian.commands.youtube.paths import (
    DEFAULT_CHROME_PROFILE,
    get_triage_tsv_path,
    get_youtube_data_dir,
)
from shared_utilities.obsidian.commands.youtube.tsv import decode_row
from shared_utilities.tracing import init_tracing, span
from shared_utilities.tracing import run as traced_run
from shared_utilities.typed_json import JsonValue, Lenient, decode, try_decode, try_decode_json

console = Console()


@dataclass(frozen=True, slots=True)
class _EditResult:
    """The InnerTube edit_playlist response fields that say whether a removal took."""

    status: JsonValue = None
    actions: list[JsonValue] | None = None


@dataclass(frozen=True, slots=True)
class _WatchLater:
    """watch_later.json as yt-dlp dumps the playlist."""

    entries: list[object] | None = None


@dataclass(frozen=True, slots=True)
class _WatchLaterEntry:
    id: StrictStr = ""


@dataclass(frozen=True, slots=True)
class _AuthCookies:
    """The session cookies a SAPISIDHASH can be derived from."""

    sapisid: Annotated[Lenient[StrictStr], Field(alias="SAPISID")] = None
    secure_3papisid: Annotated[Lenient[StrictStr], Field(alias="__Secure-3PAPISID")] = None


@dataclass(frozen=True, slots=True)
class _TriageRow:
    """The triage ledger cells Watch Later cleanup reads."""

    id: str = ""
    title: str = ""
    action: str = ""
    reason: str = ""
    removed: str = ""


@dataclass(frozen=True, slots=True)
class _ChannelRow:
    """One row of the unsubscribe manifest."""

    channel_id: str = ""
    channel_title: str = ""
    subscribers: str = ""
    unsubscribed: str = ""


def extract_youtube_cookies(profile: str) -> dict[str, str]:
    """Extract YouTube cookies from browser profile into a dictionary."""
    tmp_path = Path(tempfile.gettempdir()) / f"yt_cookies_{os.getpid()}_{random.randint(1000, 9999)}.txt"

    try:
        cmd = [
            "uvx",
            "yt-dlp",
            "--cookies-from-browser",
            profile,
            "--cookies",
            str(tmp_path),
            "https://www.youtube.com",
            "--dump-json",
            "--playlist-items",
            "0",
        ]
        res = traced_run(cmd, capture_output=True, text=True, check=False)
        if res.returncode != 0:
            console.print(f"[red]Failed to extract cookies via yt-dlp:[/red] {res.stderr[:300]}")
            return {}

        cj = http.cookiejar.MozillaCookieJar(str(tmp_path))
        cj.load(ignore_discard=True, ignore_expires=True)
        return {c.name: (c.value or "") for c in cj if "youtube.com" in c.domain and c.value is not None}
    finally:
        tmp_path.unlink(missing_ok=True)


def generate_sapisid_auth(cookies: dict[str, str], origin: str = "https://www.youtube.com") -> str:
    """Generate YouTube InnerTube SAPISIDHASH Authorization header."""
    auth = decode(_AuthCookies, cookies)
    sapisid = auth.sapisid or auth.secure_3papisid or ""
    if not sapisid:
        return ""
    ts = int(time.time())
    h = hashlib.sha1(f"{ts} {sapisid} {origin}".encode(), usedforsecurity=False).hexdigest()
    return f"SAPISIDHASH {ts}_{h}"


def remove_video_from_watch_later(
    client: httpx.Client,
    headers: dict[str, str],
    cookies: dict[str, str],
    video_id: str,
) -> bool:
    """Send InnerTube request to remove a video from Watch Later ('WL')."""
    payload = {
        "context": {
            "client": {
                "clientName": "WEB",
                "clientVersion": "2.20240313.01.00",
                "hl": "en",
                "gl": "US",
            }
        },
        "playlistId": "WL",
        "actions": [
            {
                "action": "ACTION_REMOVE_VIDEO_BY_VIDEO_ID",
                "removedVideoId": video_id,
            }
        ],
    }
    try:
        resp = client.post(
            "https://www.youtube.com/youtubei/v1/browse/edit_playlist",
            headers=headers,
            cookies=cookies,
            json=payload,
            timeout=15.0,
        )
        if resp.status_code == 200:
            result = try_decode_json(_EditResult, resp.content)
            return result is not None and (result.status == "STATUS_SUCCEEDED" or result.actions is not None)
        return False
    except (httpx.HTTPError, ValueError, AttributeError):
        return False


def cleanup_watch_later(
    dry_run: bool = typer.Option(True, "--dry-run/--apply", help="Preview deletions or actually remove from YouTube"),
    deleted_only: bool = typer.Option(
        False, "--deleted-only", help="Only remove dead [Deleted video] or [Private video] placeholders"
    ),
    batch_size: int = typer.Option(0, help="Maximum number of videos to remove (0 means all remaining candidates)"),
    min_delay: float = typer.Option(3.0, help="Minimum randomized delay between removals in seconds"),
    max_delay: float = typer.Option(6.0, help="Maximum randomized delay between removals in seconds"),
    burst_every: int = typer.Option(25, help="Pause for a burst rest after this many removals"),
    burst_pause: float = typer.Option(60.0, help="Seconds to pause during burst rest"),
    profile: str = typer.Option(DEFAULT_CHROME_PROFILE, help="Chrome profile for cookie extraction"),
) -> None:
    """Safely remove 'clear_down' videos from YouTube Watch Later with anti-bot jitter and staggered rate pacing."""
    tsv_path = get_triage_tsv_path()
    if not tsv_path.exists():
        console.print(f"[red]Ledger missing at {tsv_path}. Run 'vault youtube triage --apply' first.[/red]")
        raise typer.Exit(1)

    with tsv_path.open(encoding="utf-8") as f:
        reader = list(csv.DictReader(f, delimiter="\t"))
    rows = [decode_row(_TriageRow, row) for row in reader]

    # Load watch later playlist IDs to ensure we only attempt to remove items that are in WL
    wl_path = get_youtube_data_dir() / "watch_later.json"
    wl_ids: set[str] = set()
    if wl_path.exists():
        try:
            wl_raw = wl_path.read_text(encoding="utf-8")
            playlist = try_decode_json(_WatchLater, wl_raw)
            for item in (playlist.entries or []) if playlist else []:
                entry = try_decode(_WatchLaterEntry, item)
                if entry is not None and entry.id:
                    wl_ids.add(entry.id)
        except (OSError, ValueError):
            pass

    # Select candidates marked clear_down that are in WL and have not yet been marked removed
    candidates = [r for r in rows if r.action == "clear_down" and r.removed != "yes" and (not wl_ids or r.id in wl_ids)]

    if deleted_only:
        candidates = [
            r
            for r in candidates
            if r.reason == "video_deleted_or_private" or r.title in ("[Deleted video]", "[Private video]")
        ]

    console.print(f"Found [bold yellow]{len(candidates)}[/bold yellow] candidates to clear from Watch Later.")

    if not candidates:
        console.print("[green]No remaining videos to clear down![/green]")
        return

    batch = candidates if batch_size <= 0 else candidates[:batch_size]

    if dry_run:
        label = "all candidates" if batch_size <= 0 else f"batch limit {batch_size}"
        console.print(f"\n[cyan]Dry run: Would remove up to {len(batch)} videos ({label}):[/cyan]")
        for r in batch[:10]:
            console.print(f"  [dim]- {r.title} ({r.id})[/dim]")
        if len(batch) > 10:
            console.print(f"  [dim]... and {len(batch) - 10} more in this run.[/dim]")
        console.print("\n[dim]Run with --apply to execute cleanup on YouTube.[/dim]")
        return

    init_tracing("vault-youtube")
    with span("cleanup_watch_later", batch_size=len(batch)):
        console.print(f"\n[bold green]Extracting session cookies from {profile}...[/bold green]")
        cookies = extract_youtube_cookies(profile)
        if not cookies:
            console.print("[red]Could not extract YouTube session cookies. Aborting.[/red]")
            raise typer.Exit(1)

        auth_header = generate_sapisid_auth(cookies)
        if not auth_header:
            console.print("[red]Missing SAPISID in session cookies. Make sure you are logged in. Aborting.[/red]")
            raise typer.Exit(1)

        headers = {
            "Authorization": auth_header,
            "X-Origin": "https://www.youtube.com",
            "Origin": "https://www.youtube.com",
            "User-Agent": (
                "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) "
                "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36"
            ),
            "Content-Type": "application/json",
            "X-YouTube-Client-Name": "1",
            "X-YouTube-Client-Version": "2.20240313.01.00",
        }

        console.print(
            f"[bold blue]Actioning removal of {len(batch)} videos with custom anti-bot jitter "
            f"({min_delay:.1f}s-{max_delay:.1f}s delay, {burst_pause:.0f}s rest every {burst_every})...[/bold blue]\n"
        )

        removed_count = 0
        removed_ids: set[str] = set()

        def flush_ledger() -> None:
            if not removed_ids:
                return
            fieldnames = list(reader[0].keys())
            if "removed" not in fieldnames:
                fieldnames.append("removed")
            for row, decoded in zip(reader, rows, strict=True):
                if decoded.id in removed_ids:
                    row["removed"] = "yes"
            with tsv_path.open("w", newline="", encoding="utf-8") as f:
                writer = csv.DictWriter(
                    f, fieldnames=fieldnames, delimiter="\t", lineterminator="\n", extrasaction="ignore"
                )
                writer.writeheader()
                writer.writerows(reader)

        with httpx.Client() as client:
            for idx, r in enumerate(batch, start=1):
                v_id = r.id
                v_title = r.title or "Unknown"

                success = remove_video_from_watch_later(client, headers, cookies, v_id)
                if success:
                    removed_count += 1
                    removed_ids.add(v_id)
                    console.print(f"  [{idx}/{len(batch)}] [green]✓ Removed:[/green] {v_title[:55]} ({v_id})")
                else:
                    console.print(f"  [{idx}/{len(batch)}] [red]✗ Failed to remove:[/red] {v_title[:55]} ({v_id})")

                # Flush ledger periodically
                if removed_count % 5 == 0:
                    flush_ledger()

                # If we've hit the burst boundary (and aren't at the end of the batch), take a rest
                if idx < len(batch) and idx % burst_every == 0:
                    console.print(
                        f"\n  [yellow]Taking a {burst_pause:.0f}s burst rest to avoid bot detection...[/yellow]"
                    )
                    time.sleep(burst_pause)
                elif idx < len(batch):
                    jitter = random.uniform(min_delay, max_delay)
                    time.sleep(jitter)

        # Final ledger flush
        flush_ledger()

        remaining = len(candidates) - removed_count
        console.print(
            f"\n[green]✓ Cleanup complete: removed {removed_count} videos from Watch Later. "
            f"({remaining} remaining to clear)[/green]"
        )


def unsubscribe_from_channel(
    client: httpx.Client,
    headers: dict[str, str],
    cookies: dict[str, str],
    channel_id: str,
) -> bool:
    """Send InnerTube request to unsubscribe from a channel."""
    payload = {
        "context": {
            "client": {
                "clientName": "WEB",
                "clientVersion": "2.20240313.01.00",
                "hl": "en",
                "gl": "US",
            }
        },
        "channelIds": [channel_id],
    }
    try:
        resp = client.post(
            "https://www.youtube.com/youtubei/v1/subscription/unsubscribe",
            headers=headers,
            cookies=cookies,
            json=payload,
            timeout=15.0,
        )
        return resp.status_code == 200
    except httpx.HTTPError:
        return False


def cleanup_subscriptions(
    dry_run: bool = typer.Option(True, "--dry-run/--apply", help="Preview unsubscriptions or execute live on YouTube"),
    batch_size: int = typer.Option(0, help="Maximum number of channels to unsubscribe (0 means all remaining)"),
    min_delay: float = typer.Option(3.0, help="Minimum randomized delay between unsubscriptions in seconds"),
    max_delay: float = typer.Option(6.0, help="Maximum randomized delay between unsubscriptions in seconds"),
    burst_every: int = typer.Option(20, help="Pause for a burst rest after this many unsubscriptions"),
    burst_pause: float = typer.Option(60.0, help="Seconds to pause during burst rest"),
    profile: str = typer.Option(DEFAULT_CHROME_PROFILE, help="Chrome profile for cookie extraction"),
) -> None:
    """Safely unsubscribe from confirmed cleanup candidate channels with randomized jitter and burst rests."""
    from shared_utilities.obsidian.config import Config

    cfg = Config()
    tsv_path = cfg.vault_path.parent / "data" / "youtube_channels_to_unsubscribe.tsv"
    if not tsv_path.exists():
        console.print(f"[red]Unsubscribe manifest missing at {tsv_path}.[/red]")
        raise typer.Exit(1)

    with tsv_path.open(encoding="utf-8") as f:
        reader = list(csv.DictReader(f, delimiter="\t"))

    channel_rows = [decode_row(_ChannelRow, row) for row in reader]
    candidates = [r for r in channel_rows if r.unsubscribed != "yes"]
    console.print(f"Found [bold yellow]{len(candidates)}[/bold yellow] channels queued for unsubscription.")

    if not candidates:
        console.print("[green]No remaining channels to unsubscribe from![/green]")
        return

    batch = candidates if batch_size <= 0 else candidates[:batch_size]

    if dry_run:
        label = "all candidates" if batch_size <= 0 else f"batch limit {batch_size}"
        console.print(f"\n[cyan]Dry run: Would unsubscribe from up to {len(batch)} channels ({label}):[/cyan]")
        for r in batch[:15]:
            subs = int(r.subscribers or 0)
            console.print(f"  [dim]- {r.channel_title} ({subs:,} subs, ID: {r.channel_id})[/dim]")
        if len(batch) > 15:
            console.print(f"  [dim]... and {len(batch) - 15} more in this run.[/dim]")
        console.print("\n[dim]Run with --apply to execute unsubscriptions on YouTube.[/dim]")
        return

    init_tracing("vault-youtube")
    with span("cleanup_subscriptions", batch_size=len(batch)):
        console.print(f"\n[bold green]Extracting session cookies from {profile}...[/bold green]")
        cookies = extract_youtube_cookies(profile)
        if not cookies:
            console.print("[red]Could not extract YouTube session cookies. Aborting.[/red]")
            raise typer.Exit(1)

        auth_header = generate_sapisid_auth(cookies)
        if not auth_header:
            console.print("[red]Missing SAPISID in session cookies. Make sure you are logged in. Aborting.[/red]")
            raise typer.Exit(1)

        headers = {
            "Authorization": auth_header,
            "X-Origin": "https://www.youtube.com",
            "Origin": "https://www.youtube.com",
            "User-Agent": (
                "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) "
                "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36"
            ),
            "Content-Type": "application/json",
            "X-YouTube-Client-Name": "1",
            "X-YouTube-Client-Version": "2.20240313.01.00",
        }

        console.print(
            f"[bold blue]Actioning unsubscription of {len(batch)} channels with custom anti-bot jitter "
            f"({min_delay:.1f}s-{max_delay:.1f}s delay, {burst_pause:.0f}s rest every {burst_every})...[/bold blue]\n"
        )

        unsub_count = 0
        unsub_ids: set[str] = set()

        def flush_unsub_ledger() -> None:
            if not unsub_ids:
                return
            fieldnames = list(reader[0].keys())
            if "unsubscribed" not in fieldnames:
                fieldnames.append("unsubscribed")
            for row, decoded in zip(reader, channel_rows, strict=True):
                if decoded.channel_id in unsub_ids:
                    row["unsubscribed"] = "yes"
            with tsv_path.open("w", newline="", encoding="utf-8") as out_f:
                writer = csv.DictWriter(
                    out_f, fieldnames=fieldnames, delimiter="\t", lineterminator="\n", extrasaction="ignore"
                )
                writer.writeheader()
                writer.writerows(reader)

        with httpx.Client() as client:
            for idx, r in enumerate(batch, start=1):
                c_id = r.channel_id
                c_title = r.channel_title or "Unknown"

                success = unsubscribe_from_channel(client, headers, cookies, c_id)
                if success:
                    unsub_count += 1
                    unsub_ids.add(c_id)
                    console.print(f"  [{idx}/{len(batch)}] [green]✓ Unsubscribed:[/green] {c_title} ({c_id})")
                else:
                    console.print(f"  [{idx}/{len(batch)}] [red]✗ Failed to unsubscribe:[/red] {c_title} ({c_id})")

                if unsub_count % 5 == 0:
                    flush_unsub_ledger()

                if idx < len(batch) and idx % burst_every == 0:
                    console.print(
                        f"\n  [yellow]Taking a {burst_pause:.0f}s burst rest to avoid bot detection...[/yellow]"
                    )
                    time.sleep(burst_pause)
                elif idx < len(batch):
                    jitter = random.uniform(min_delay, max_delay)
                    time.sleep(jitter)

        flush_unsub_ledger()

        remaining = len(candidates) - unsub_count
        console.print(
            f"\n[green]✓ Unsubscribe complete: unsubscribed from {unsub_count} channels. "
            f"({remaining} remaining to clean)[/green]"
        )
