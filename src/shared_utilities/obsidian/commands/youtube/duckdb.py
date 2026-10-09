"""DuckDB relational storage and engagement analysis for YouTube triage and channel protection."""

from __future__ import annotations

import json
from dataclasses import astuple, dataclass
from pathlib import Path

import duckdb
from rich.console import Console
from rich.table import Table

from shared_utilities.obsidian.commands.youtube.paths import (
    get_triage_cache_path,
    get_youtube_data_dir,
)

console = Console()


@dataclass(frozen=True, slots=True)
class _CuratedVideo:
    """One `curated_playlists` row, in column order."""

    playlist: str
    video_id: str
    title: str
    channel_title: str


@dataclass(frozen=True, slots=True)
class _EvaluatedChannel:
    """One `evaluated_subscriptions` row, in column order."""

    channel_id: str
    channel_title: str
    subscribers: int | None
    watched: int
    in_watch_later: int
    in_curated: int
    triaged_videos: int
    avg_quality: float
    vault_tier_videos: int
    domains: str
    tier: str
    recommendation: str
    channel_url: str
    description: str | None


@dataclass(frozen=True, slots=True)
class SubscriptionUsage:
    """How much a subscribed channel is actually watched, queued or curated."""

    channel_title: str
    subscribers: int | None
    watched: int
    in_watch_later: int
    in_curated: int
    status: str


def get_duckdb_path() -> Path:
    """Return the path to the YouTube DuckDB database inside data/youtube/."""
    return get_youtube_data_dir() / "youtube.duckdb"


def get_db_connection() -> duckdb.DuckDBPyConnection:
    """Get a DuckDB connection to the local database."""
    db_path = get_duckdb_path()
    return duckdb.connect(str(db_path))


def init_duckdb_tables() -> None:
    """Create or replace relational tables in DuckDB from downloaded JSON files."""
    data_dir = get_youtube_data_dir()
    con = get_db_connection()

    # 1. Subscriptions table
    con.execute("""
    CREATE OR REPLACE TABLE subscriptions (
        channel_id VARCHAR,
        channel_title VARCHAR,
        channel_url VARCHAR,
        subscribers BIGINT,
        description VARCHAR
    )
    """)
    subs_path = data_dir / "subscriptions.json"
    if subs_path.exists():
        try:
            subs = json.loads(subs_path.read_text(encoding="utf-8")).get("entries", [])
            sub_rows = [
                (
                    s.get("channel_id") or s.get("id") or "",
                    (s.get("channel") or s.get("title") or "").strip(),
                    s.get("channel_url") or s.get("url") or "",
                    int(s.get("channel_follower_count") or 0),
                    s.get("description") or "",
                )
                for s in subs
                if s
            ]
            con.executemany("INSERT INTO subscriptions VALUES (?, ?, ?, ?, ?)", sub_rows)
        except Exception as e:
            console.print(f"[yellow]Warning loading subscriptions to DuckDB: {e}[/yellow]")

    # 2. Watch History
    con.execute("""
    CREATE OR REPLACE TABLE watch_history (
        video_id VARCHAR,
        title VARCHAR,
        channel_title VARCHAR
    )
    """)
    hist_path = data_dir / "watch_history_full.json"
    if not hist_path.exists():
        hist_path = data_dir / "watch_history.json"
    if hist_path.exists():
        try:
            hist = json.loads(hist_path.read_text(encoding="utf-8")).get("entries", [])
            hist_rows = [
                (
                    h.get("id") or "",
                    h.get("title") or "",
                    (h.get("channel") or h.get("uploader") or "").strip(),
                )
                for h in hist
                if h
            ]
            con.executemany("INSERT INTO watch_history VALUES (?, ?, ?)", hist_rows)
        except Exception as e:
            console.print(f"[yellow]Warning loading watch history to DuckDB: {e}[/yellow]")

    # 3. Watch Later
    con.execute("""
    CREATE OR REPLACE TABLE watch_later (
        video_id VARCHAR,
        title VARCHAR,
        channel_title VARCHAR,
        duration_sec BIGINT,
        view_count BIGINT
    )
    """)
    wl_path = data_dir / "watch_later.json"
    if wl_path.exists():
        try:
            wl = json.loads(wl_path.read_text(encoding="utf-8")).get("entries", [])
            wl_rows = [
                (
                    w.get("id") or "",
                    w.get("title") or "",
                    (w.get("uploader") or w.get("channel") or "").strip(),
                    int(w.get("duration") or 0),
                    int(w.get("view_count") or 0),
                )
                for w in wl
                if w
            ]
            con.executemany("INSERT INTO watch_later VALUES (?, ?, ?, ?, ?)", wl_rows)
        except Exception as e:
            console.print(f"[yellow]Warning loading watch later to DuckDB: {e}[/yellow]")

    # 4. Curated Playlists (to_watch + development)
    con.execute("""
    CREATE OR REPLACE TABLE curated_playlists (
        playlist VARCHAR,
        video_id VARCHAR,
        title VARCHAR,
        channel_title VARCHAR
    )
    """)
    curated_rows: list[_CuratedVideo] = []
    for p_name, fname in [("to_watch", "to_watch.json"), ("development", "development.json")]:
        fpath = data_dir / fname
        if fpath.exists():
            try:
                pl_entries = json.loads(fpath.read_text(encoding="utf-8")).get("entries", [])
                for e in pl_entries:
                    if not e:
                        continue
                    curated_rows.append(
                        _CuratedVideo(
                            playlist=p_name,
                            video_id=e.get("id") or "",
                            title=e.get("title") or "",
                            channel_title=(e.get("uploader") or e.get("channel") or "").strip(),
                        )
                    )
            except Exception:
                pass
    if curated_rows:
        con.executemany("INSERT INTO curated_playlists VALUES (?, ?, ?, ?)", [astuple(row) for row in curated_rows])

    # 5. Triage Cache
    con.execute("""
    CREATE OR REPLACE TABLE triage_cache (
        video_id VARCHAR,
        title VARCHAR,
        channel_title VARCHAR,
        time_sensitivity VARCHAR,
        domain VARCHAR,
        quality DOUBLE,
        raw_action VARCHAR
    )
    """)
    t_cache_path = get_triage_cache_path()
    if t_cache_path.exists():
        try:
            t_cache = json.loads(t_cache_path.read_text(encoding="utf-8"))
            triage_rows = [
                (
                    vid,
                    val.get("title") or "",
                    (val.get("channel") or "").strip(),
                    val.get("time_sensitivity") or "",
                    val.get("domain") or "",
                    float(val.get("quality") or 0.0),
                    val.get("action") or "",
                )
                for vid, val in t_cache.items()
            ]
            con.executemany("INSERT INTO triage_cache VALUES (?, ?, ?, ?, ?, ?, ?)", triage_rows)
        except Exception:
            pass

    con.close()


def get_protected_channels_from_db() -> set[str]:
    """Query DuckDB for channels that should be protected from queue deletion.

    A channel is protected if:
    1. It has been actively watched (present in watch_history).
    2. It was hand-curated into to_watch or development playlists.
    3. It has multiple queued items in Watch Later (frequently saved, >= 3 items).
    """
    db_path = get_duckdb_path()
    if not db_path.exists():
        init_duckdb_tables()

    con = get_db_connection()
    try:
        res = con.execute("""
        SELECT DISTINCT LOWER(s.channel_title)
        FROM subscriptions s
        LEFT JOIN (
            SELECT LOWER(channel_title) as l_ch, COUNT(*) as cnt 
            FROM watch_history 
            WHERE channel_title != '' AND channel_title != 'Unknown' 
            GROUP BY LOWER(channel_title)
        ) h ON LOWER(s.channel_title) = h.l_ch
        LEFT JOIN (
            SELECT LOWER(channel_title) as l_ch, COUNT(*) as cnt 
            FROM watch_later 
            WHERE channel_title != '' AND channel_title != 'Unknown' 
            GROUP BY LOWER(channel_title)
        ) w ON LOWER(s.channel_title) = w.l_ch
        LEFT JOIN (
            SELECT LOWER(channel_title) as l_ch, COUNT(*) as cnt 
            FROM curated_playlists 
            WHERE channel_title != '' AND channel_title != 'Unknown' 
            GROUP BY LOWER(channel_title)
        ) c ON LOWER(s.channel_title) = c.l_ch
        WHERE COALESCE(h.cnt, 0) > 0 
           OR COALESCE(c.cnt, 0) > 0 
           OR COALESCE(w.cnt, 0) >= 3
        """).fetchall()
        return {r[0].strip() for r in res if r[0]}
    finally:
        con.close()


def evaluate_subscription_usage() -> list[SubscriptionUsage]:
    """Evaluate subscription watch usage across history, queues, and curated playlists."""
    db_path = get_duckdb_path()
    if not db_path.exists():
        init_duckdb_tables()

    con = get_db_connection()
    try:
        query = """
        WITH hist_counts AS (
            SELECT LOWER(channel_title) as l_channel, COUNT(*) as watched_count
            FROM watch_history
            WHERE channel_title != '' AND channel_title != 'Unknown'
            GROUP BY LOWER(channel_title)
        ),
        wl_counts AS (
            SELECT LOWER(channel_title) as l_channel, COUNT(*) as wl_count
            FROM watch_later
            WHERE channel_title != '' AND channel_title != 'Unknown'
            GROUP BY LOWER(channel_title)
        ),
        curated_counts AS (
            SELECT LOWER(channel_title) as l_channel, COUNT(*) as curated_count
            FROM curated_playlists
            WHERE channel_title != '' AND channel_title != 'Unknown'
            GROUP BY LOWER(channel_title)
        )
        SELECT 
            s.channel_title,
            s.subscribers,
            COALESCE(h.watched_count, 0) as watched,
            COALESCE(w.wl_count, 0) as in_watch_later,
            COALESCE(c.curated_count, 0) as in_curated,
            CASE 
                WHEN COALESCE(h.watched_count, 0) > 0 THEN 'Active Watch'
                WHEN COALESCE(c.curated_count, 0) > 0 THEN 'Curated Priority'
                WHEN COALESCE(w.wl_count, 0) >= 5 THEN 'Frequent Queue'
                WHEN COALESCE(w.wl_count, 0) > 0 THEN 'Occasional Queue'
                ELSE 'Dormant Subscription'
            END as status
        FROM subscriptions s
        LEFT JOIN hist_counts h ON LOWER(s.channel_title) = h.l_channel
        LEFT JOIN wl_counts w ON LOWER(s.channel_title) = w.l_channel
        LEFT JOIN curated_counts c ON LOWER(s.channel_title) = c.l_channel
        ORDER BY watched DESC, in_curated DESC, in_watch_later DESC
        """
        rows = con.execute(query).fetchall()
        return [
            SubscriptionUsage(
                channel_title=r[0],
                subscribers=r[1],
                watched=r[2],
                in_watch_later=r[3],
                in_curated=r[4],
                status=r[5],
            )
            for r in rows
        ]
    finally:
        con.close()


def print_subscription_usage_report(limit: int = 40) -> None:
    """Print a rich terminal summary of subscription watch usage."""
    rows = evaluate_subscription_usage()
    if not rows:
        console.print("[yellow]No subscription usage data found. Run 'vault youtube fetch' first.[/yellow]")
        return

    table = Table(title=f"YouTube Subscriptions Usage Analysis (Total: {len(rows)})")
    table.add_column("Channel", style="cyan", no_wrap=True)
    table.add_column("Status", style="bold")
    table.add_column("Watched", justify="right", style="green")
    table.add_column("In Watch Later", justify="right", style="yellow")
    table.add_column("In Curated", justify="right", style="magenta")
    table.add_column("Subscribers", justify="right", style="dim")

    status_styles = {
        "Active Watch": "[green]Active Watch[/green]",
        "Curated Priority": "[magenta]Curated Priority[/magenta]",
        "Frequent Queue": "[blue]Frequent Queue[/blue]",
        "Occasional Queue": "[dim yellow]Occasional Queue[/dim yellow]",
        "Dormant Subscription": "[dim red]Dormant[/dim red]",
    }

    for r in rows[:limit]:
        table.add_row(
            r.channel_title[:30],
            status_styles.get(r.status, r.status),
            str(r.watched),
            str(r.in_watch_later),
            str(r.in_curated),
            f"{r.subscribers:,}" if r.subscribers else "-",
        )

    console.print(table)


def build_evaluated_subscriptions_table() -> None:
    """Evaluate and persist subscription recommendations cross-referencing Jev cache and queues in DuckDB."""
    init_duckdb_tables()
    con = get_db_connection()
    try:
        res = con.execute("""
        WITH channel_stats AS (
            SELECT 
                LOWER(channel_title) as l_ch,
                COUNT(video_id) as cached_vids,
                ROUND(AVG(quality), 2) as avg_qual,
                COUNT(
                    CASE WHEN quality >= 1.50 AND time_sensitivity IN ('evergreen', 'slow_moving') THEN 1 END
                ) as vault_vids,
                STRING_AGG(DISTINCT domain, ', ') as domains
            FROM triage_cache
            GROUP BY LOWER(channel_title)
        ),
        hist_stats AS (
            SELECT LOWER(channel_title) as l_ch, COUNT(*) as watched_cnt
            FROM watch_history
            WHERE channel_title != '' AND channel_title != 'Unknown'
            GROUP BY LOWER(channel_title)
        ),
        wl_stats AS (
            SELECT LOWER(channel_title) as l_ch, COUNT(*) as wl_cnt
            FROM watch_later
            WHERE channel_title != '' AND channel_title != 'Unknown'
            GROUP BY LOWER(channel_title)
        ),
        curated_stats AS (
            SELECT LOWER(channel_title) as l_ch, COUNT(*) as curated_cnt
            FROM curated_playlists
            WHERE channel_title != '' AND channel_title != 'Unknown'
            GROUP BY LOWER(channel_title)
        )
        SELECT 
            s.channel_id,
            s.channel_title,
            s.subscribers,
            COALESCE(h.watched_cnt, 0) as watched,
            COALESCE(w.wl_cnt, 0) as in_wl,
            COALESCE(c.curated_cnt, 0) as in_curated,
            COALESCE(cs.cached_vids, 0) as cached_vids,
            COALESCE(cs.avg_qual, 0.0) as avg_quality,
            COALESCE(cs.vault_vids, 0) as vault_tier_vids,
            COALESCE(cs.domains, '') as domains,
            s.channel_url,
            s.description
        FROM subscriptions s
        LEFT JOIN channel_stats cs ON LOWER(s.channel_title) = cs.l_ch
        LEFT JOIN hist_stats h ON LOWER(s.channel_title) = h.l_ch
        LEFT JOIN wl_stats w ON LOWER(s.channel_title) = w.l_ch
        LEFT JOIN curated_stats c ON LOWER(s.channel_title) = c.l_ch
        """).fetchall()

        con.execute("""
        CREATE OR REPLACE TABLE evaluated_subscriptions (
            channel_id VARCHAR,
            channel_title VARCHAR,
            subscribers BIGINT,
            watched_count INT,
            watch_later_count INT,
            curated_count INT,
            triaged_videos_count INT,
            avg_quality DOUBLE,
            vault_tier_videos_count INT,
            domains VARCHAR,
            tier VARCHAR,
            recommendation VARCHAR,
            channel_url VARCHAR,
            description VARCHAR
        )
        """)

        rows_to_insert: list[_EvaluatedChannel] = []
        for r in res:
            cid, ch, subs, watched, in_wl, in_curated, cached_v, avg_q, vault_v, domains, url, desc = r
            if vault_v >= 2 or in_curated >= 2 or (cached_v >= 2 and avg_q >= 1.70):
                tier = "Evergreen Reference & Curated"
                rec = "KEEP (High-Value Evergreen)"
            elif watched >= 1:
                tier = "Active Daily Consumption"
                rec = "KEEP (Actively Watched)"
            elif in_wl >= 3:
                tier = "High-Priority Queue"
                rec = "KEEP (Saved Queue)"
            elif in_wl >= 1:
                tier = "Occasional Queue"
                rec = "KEEP (Occasional Interest)"
            elif (
                vault_v >= 1
                or avg_q >= 1.50
                or any(
                    k in ch.lower()
                    for k in ["mit opencourseware", "crashcourse", "3blue1brown", "freecodecamp", "vsauce", "stanford"]
                )
            ):
                tier = "High-Production Edu (Dormant History)"
                rec = "REVIEW (Valuable but Unused)"
            else:
                tier = "Dormant (0 History / 0 Queue)"
                rec = "CLEANUP CANDIDATE"

            rows_to_insert.append(
                _EvaluatedChannel(
                    channel_id=cid,
                    channel_title=ch,
                    subscribers=subs,
                    watched=watched,
                    in_watch_later=in_wl,
                    in_curated=in_curated,
                    triaged_videos=cached_v,
                    avg_quality=avg_q,
                    vault_tier_videos=vault_v,
                    domains=domains,
                    tier=tier,
                    recommendation=rec,
                    channel_url=url,
                    description=desc,
                )
            )

        con.executemany(
            "INSERT INTO evaluated_subscriptions VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            [astuple(row) for row in rows_to_insert],
        )

        # Export TSV dataset
        tsv_out = get_youtube_data_dir().parent / "youtube_subscriptions_evaluated.tsv"
        import csv

        with tsv_out.open("w", encoding="utf-8", newline="") as f:
            writer = csv.writer(f, delimiter="\t")
            writer.writerow(
                [
                    "channel_id",
                    "channel_title",
                    "subscribers",
                    "recommendation",
                    "tier",
                    "watched_count",
                    "watch_later_count",
                    "curated_count",
                    "triaged_videos_count",
                    "avg_quality",
                    "vault_tier_videos_count",
                    "domains",
                    "channel_url",
                    "description",
                ]
            )
            for r in sorted(rows_to_insert, key=lambda x: (x.recommendation, -(x.subscribers or 0))):
                writer.writerow(
                    [
                        r.channel_id,
                        r.channel_title,
                        r.subscribers,
                        r.recommendation,
                        r.tier,
                        r.watched,
                        r.in_watch_later,
                        r.in_curated,
                        r.triaged_videos,
                        r.avg_quality,
                        r.vault_tier_videos,
                        r.domains,
                        r.channel_url,
                        (r.description or "").replace("\n", " ")[:100],
                    ]
                )
        console.print(f"[green]✓ Subscriptions evaluated in DuckDB and saved to {tsv_out.name}[/green]")
    finally:
        con.close()
