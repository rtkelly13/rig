"""Jev System One video evaluation with incremental semantic caching and TSV ledger recording."""

from __future__ import annotations

import csv
import json
import logging
from collections.abc import Mapping
from concurrent.futures import ThreadPoolExecutor, as_completed
from dataclasses import asdict, dataclass, fields, replace
from pathlib import Path
from typing import TYPE_CHECKING, Protocol

import typer
from pydantic import StrictFloat, StrictInt, StrictStr, ValidationError
from rich.console import Console
from rich.table import Table

from shared_utilities.obsidian.commands.youtube.paths import (
    find_vault_indexed_video_ids,
    get_api_key,
    get_triage_cache_path,
    get_triage_tsv_path,
    get_youtube_data_dir,
)
from shared_utilities.obsidian.commands.youtube.taxonomy import (
    ACTION_CHOICES,
    DOMAIN_CHOICES,
    QUALITY_LEVELS,
    TIME_SENSITIVITY,
    determine_action_with_reason,
)
from shared_utilities.obsidian.config import Config
from shared_utilities.tracing import init_tracing, span, submit
from shared_utilities.typed_json import decode_json, try_decode

if TYPE_CHECKING:
    from typesafe_sdk import Question, SystemOneResponse

console = Console()
logger = logging.getLogger(__name__)


class _JevClient(Protocol):
    def system_one(self, state: Mapping[str, str], questions: Mapping[str, Question]) -> SystemOneResponse: ...


@dataclass(frozen=True, slots=True)
class _Playlist:
    """A yt-dlp playlist dump; entries are decoded one at a time so a bad one is skipped, not fatal."""

    entries: list[object] | None = None


@dataclass(frozen=True, slots=True)
class _VideoEntry:
    id: StrictStr | None = None
    title: StrictStr | None = None
    uploader: StrictStr | None = None
    channel: StrictStr | None = None
    duration: StrictInt | StrictFloat | None = None


@dataclass(frozen=True, slots=True)
class TriageResult:
    """One video's triage verdict: a triage-cache value and a ledger row, keyed by `id`."""

    id: str
    title: str = ""
    channel: str = ""
    duration_min: int = 0
    url: str = ""
    watched: str = "no"
    in_vault: str = "no"
    time_sensitivity: str = "ephemeral"
    still_current: str = ""
    domain: str = ""
    quality: float = 0.0
    action: str = "keep_to_watch"
    confidence: str = ""
    reason: str = ""


@dataclass(frozen=True, slots=True)
class _LedgerRow:
    """One row of the TSV ledger, as text; rows from earlier runs are carried over verbatim."""

    id: str
    title: str = ""
    channel: str = ""
    duration_min: str = ""
    url: str = ""
    watched: str = ""
    in_vault: str = ""
    time_sensitivity: str = ""
    still_current: str = ""
    domain: str = ""
    quality: str = ""
    action: str = ""
    confidence: str = ""
    reason: str = ""

    @classmethod
    def of(cls, result: TriageResult) -> _LedgerRow:
        return cls(
            id=result.id,
            title=result.title,
            channel=result.channel,
            duration_min=str(result.duration_min),
            url=result.url,
            watched=result.watched,
            in_vault=result.in_vault,
            time_sensitivity=result.time_sensitivity,
            still_current=result.still_current,
            domain=result.domain,
            quality=str(result.quality),
            action=result.action,
            confidence=result.confidence,
            reason=result.reason,
        )

    @classmethod
    def read(cls, row: Mapping[str | None, str | list[str] | None]) -> _LedgerRow:
        values = {name: row.get(name) for name in _LEDGER_FIELDS}
        return cls(**{name: value for name, value in values.items() if isinstance(value, str)})


_LEDGER_FIELDS = [f.name for f in fields(_LedgerRow)]


def _playlist_entries(text: str) -> list[_VideoEntry]:
    playlist = decode_json(_Playlist, text)
    entries = (try_decode(_VideoEntry, item) for item in playlist.entries or [])
    return [entry for entry in entries if entry is not None]


def _load_cache(text: str) -> dict[str, TriageResult]:
    videos = decode_json(dict[str, object], text)
    results = {video_id: try_decode(TriageResult, value) for video_id, value in videos.items()}
    return {video_id: result for video_id, result in results.items() if result is not None}


def _write_cache(cache_path: Path, cache: Mapping[str, TriageResult]) -> None:
    payload = {video_id: asdict(result) for video_id, result in cache.items()}
    cache_path.write_text(json.dumps(payload, indent=2), encoding="utf-8")


def _answer[T](answers: Mapping[str, object], key: str, kind: type[T]) -> T:
    """Return ``answers[key]`` narrowed to the answer type its question was asked as."""
    answer = answers[key]
    if not isinstance(answer, kind):
        msg = f"Expected {kind.__name__} for {key!r}, got {type(answer).__name__}"
        raise TypeError(msg)
    return answer


def triage_videos(
    source: str = typer.Option("watch_later.json", help="Source JSON file in data/youtube/ to triage"),
    sample: int | None = typer.Option(None, help="Number of items to sample for triage"),
    workers: int = typer.Option(10, help="Concurrent workers for Jev classification"),
    apply: bool = typer.Option(False, "--apply", help="Write decisions to data/youtube_triage.tsv"),
    force: bool = typer.Option(False, "--force", help="Bypass cache and force re-evaluating with Jev"),
) -> None:
    """Run Jev System One question battery over extracted videos with incremental caching."""
    from typesafe_sdk import Choice, ChoiceAnswer, Noul, NoulAnswer, Score, ScoreAnswer, TypeSafeClient

    init_tracing("vault-youtube")
    with span("triage_videos", source=source, apply=apply):
        data_dir = get_youtube_data_dir()
        src_path = data_dir / source
        if not src_path.exists():
            console.print(f"[red]Source file not found: {src_path}[/red]. Run 'vault youtube fetch' first.")
            raise typer.Exit(1)

        cfg = Config()

        # Load watch history to detect watched status
        history_path = data_dir / "watch_history.json"
        watched_ids: set[str] = set()
        if history_path.exists():
            try:
                for entry in _playlist_entries(history_path.read_text(encoding="utf-8")):
                    if entry.id:
                        watched_ids.add(entry.id)
            except (OSError, ValueError):
                pass

        # Scan existing vault notes for already-indexed video IDs
        indexed_in_vault = find_vault_indexed_video_ids(cfg.vault_path)
        console.print(f"[cyan]Loaded {len(watched_ids)} watched video IDs from history.[/cyan]")
        console.print(f"[cyan]Found {len(indexed_in_vault)} video IDs already referenced in Vault.[/cyan]")

        # Load incremental Jev cache
        cache_path = get_triage_cache_path()
        cache: dict[str, TriageResult] = {}
        if cache_path.exists():
            try:
                cache = _load_cache(cache_path.read_text(encoding="utf-8"))
                console.print(f"[cyan]Loaded {len(cache)} cached Jev evaluations.[/cyan]")
            except (OSError, ValueError):
                cache = {}

        # Load target video entries
        try:
            raw_entries = _playlist_entries(src_path.read_text(encoding="utf-8"))
        except ValidationError as err:
            console.print(f"[red]Source file is not a valid playlist dump: {src_path}[/red] {err}")
            raise typer.Exit(1) from err
        if sample:
            raw_entries = raw_entries[:sample]

        # Separate cached entries from entries needing Jev evaluation
        needed_entries: list[_VideoEntry] = []
        final_results: list[TriageResult] = []

        for entry in raw_entries:
            v_id = entry.id or ""
            if not v_id:
                continue
            if v_id in cache and not force:
                # Reuse cached semantic evaluation, update dynamic flags (watched, in_vault)
                cached = cache[v_id]
                decision = determine_action_with_reason(
                    is_watched=v_id in watched_ids,
                    quality=cached.quality,
                    time_sensitivity=cached.time_sensitivity,
                    raw_action=cached.action,
                    domain=cached.domain,
                    title=cached.title,
                    channel=cached.channel,
                )
                final_results.append(
                    replace(
                        cached,
                        watched="yes" if v_id in watched_ids else "no",
                        in_vault="yes" if v_id in indexed_in_vault else "no",
                        action=decision.action,
                        reason=decision.reason,
                    )
                )
            else:
                needed_entries.append(entry)

        console.print(
            f"[bold green]Triaging {len(raw_entries)} videos:[/bold green] "
            f"[cyan]{len(final_results)} from cache[/cyan], "
            f"[yellow]{len(needed_entries)} new evaluations needed via Jev[/yellow]."
        )

        if needed_entries:
            api_key = get_api_key()
            client: _JevClient = TypeSafeClient(api_key=api_key)

            def classify_video(client: _JevClient, entry: _VideoEntry) -> TriageResult:
                video_id = entry.id or ""
                title = entry.title or "Unknown"
                channel = entry.uploader or entry.channel or "Unknown"
                duration = int(entry.duration or 0) // 60
                is_watched = video_id in watched_ids
                is_in_vault = video_id in indexed_in_vault

                doc = f"Video Title: {title}\nChannel: {channel}\nDuration: {duration} mins\nWatched: {is_watched}"

                res = client.system_one(
                    state={"document": doc},
                    questions={
                        "time_sensitivity": Choice(
                            instructions="How time-sensitive is the knowledge or content in this video?",
                            criteria=TIME_SENSITIVITY,
                        ),
                        "still_current": Noul(
                            instructions="Is this video likely still accurate, relevant, or worth watching today?"
                        ),
                        "domain": Choice(
                            instructions="Which primary domain does this video best belong to?",
                            criteria=DOMAIN_CHOICES,
                        ),
                        "quality": Score(
                            instructions=(
                                "How substantive, well-crafted, and intellectually or "
                                "practically valuable is this video?"
                            ),
                            criteria=QUALITY_LEVELS,
                        ),
                        "action": Choice(
                            instructions=(
                                "Given watch status, substance, and lasting value, what is the best triage action?"
                            ),
                            criteria=ACTION_CHOICES,
                        ),
                    },
                )

                ans = res.answers
                time_sens = _answer(ans, "time_sensitivity", ChoiceAnswer).choice
                qual_val = _answer(ans, "quality", ScoreAnswer).score
                action_ans = _answer(ans, "action", ChoiceAnswer)
                raw_action = action_ans.choice
                domain = _answer(ans, "domain", ChoiceAnswer).choice
                still_current = _answer(ans, "still_current", NoulAnswer).noul
                decision = determine_action_with_reason(
                    is_watched=is_watched,
                    quality=qual_val,
                    time_sensitivity=time_sens,
                    raw_action=raw_action,
                    domain=domain,
                    title=title,
                    channel=channel,
                )

                return TriageResult(
                    id=video_id,
                    title=title,
                    channel=channel,
                    duration_min=duration,
                    url=f"https://www.youtube.com/watch?v={video_id}",
                    watched="yes" if is_watched else "no",
                    in_vault="yes" if is_in_vault else "no",
                    time_sensitivity=time_sens,
                    still_current=f"{still_current:.2f}",
                    domain=domain,
                    quality=qual_val,
                    action=decision.action,
                    confidence=f"{action_ans.confidence:.2f}",
                    reason=decision.reason,
                )

            with ThreadPoolExecutor(max_workers=workers) as executor:
                futures = {submit(executor, classify_video, client, e): e for e in needed_entries}
                processed = 0
                for fut in as_completed(futures):
                    try:
                        res = fut.result()
                        final_results.append(res)
                        cache[res.id] = res
                        processed += 1
                        act = res.action.upper()
                        console.print(
                            f"  [{len(final_results)}/{len(raw_entries)}] [{act}] "
                            f"{res.title[:45]} ({res.domain}, {res.time_sensitivity})"
                        )
                        if processed % 50 == 0:
                            _write_cache(cache_path, cache)
                    except Exception as err:
                        logger.error("Jev triage failed for %s", futures[fut].id, exc_info=True)
                        console.print(f"[red]Error triaging item:[/red] {err}")

            # Final update cache file
            _write_cache(cache_path, cache)

        # Summary table
        table = Table(title="YouTube Triage Summary")
        table.add_column("Action", style="bold")
        table.add_column("Count", justify="right")
        table.add_column("Percentage", justify="right")

        action_counts: dict[str, int] = {}
        for r in final_results:
            action_counts[r.action] = action_counts.get(r.action, 0) + 1

        total = len(final_results) or 1
        for act, cnt in sorted(action_counts.items(), key=lambda x: -x[1]):
            table.add_row(act, str(cnt), f"{cnt / total * 100:.1f}%")

        console.print(table)

        if apply:
            tsv_path = get_triage_tsv_path()
            existing_ledger: dict[str, _LedgerRow] = {}
            if tsv_path.exists():
                try:
                    with tsv_path.open(encoding="utf-8") as f:
                        for row in csv.DictReader(f, delimiter="\t"):
                            if row.get("id"):
                                existing_ledger[row["id"]] = _LedgerRow.read(row)
                except (OSError, ValueError, TypeError, csv.Error):
                    pass

            for r in final_results:
                existing_ledger[r.id] = _LedgerRow.of(r)

            with tsv_path.open("w", newline="", encoding="utf-8") as f:
                writer = csv.DictWriter(f, fieldnames=_LEDGER_FIELDS, delimiter="\t", extrasaction="ignore")
                writer.writeheader()
                writer.writerows(asdict(row) for row in existing_ledger.values())
            console.print(
                f"\n[green]✓ Triage ledger updated at {tsv_path} ({len(existing_ledger)} total entries)[/green]"
            )
        else:
            console.print("\n[dim]Dry run complete. Pass --apply to write data/youtube_triage.tsv[/dim]")
