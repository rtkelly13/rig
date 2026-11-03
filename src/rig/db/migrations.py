"""Database migration runner for SQLite schema management."""

from __future__ import annotations

import sqlite3
from collections.abc import Sequence
from dataclasses import dataclass
from datetime import UTC, datetime


@dataclass(frozen=True, slots=True)
class MigrationRecord:
    version: int
    name: str
    applied_at: str


@dataclass(frozen=True, slots=True)
class Migration:
    version: int
    name: str
    sql: str


MIGRATIONS: Sequence[Migration] = (
    Migration(
        version=1,
        name="001_initial_schema",
        sql="""
        CREATE TABLE IF NOT EXISTS job_runs (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            job_name TEXT NOT NULL,
            trigger TEXT NOT NULL,
            environment TEXT NOT NULL,
            started_at TEXT NOT NULL,
            finished_at TEXT,
            status TEXT NOT NULL,
            exit_code INTEGER,
            output TEXT
        );

        CREATE INDEX IF NOT EXISTS idx_job_runs_started_at ON job_runs(started_at DESC);

        CREATE TABLE IF NOT EXISTS optical_presets (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL,
            project TEXT NOT NULL,
            ior REAL NOT NULL,
            dispersion REAL NOT NULL,
            roughness REAL NOT NULL,
            thickness REAL NOT NULL,
            distortion REAL NOT NULL,
            caustic_color TEXT NOT NULL,
            created_at TEXT NOT NULL
        );
        """,
    ),
    Migration(
        version=2,
        name="002_triage",
        sql="""
        CREATE TABLE triage_items (
            repo TEXT NOT NULL,
            number INTEGER NOT NULL,
            payload TEXT NOT NULL,
            PRIMARY KEY (repo, number)
        );
        CREATE TABLE triage_events (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            repo TEXT NOT NULL,
            number INTEGER NOT NULL,
            at TEXT NOT NULL,
            action TEXT NOT NULL,
            head TEXT NOT NULL,
            note TEXT NOT NULL,
            actor TEXT NOT NULL DEFAULT 'local',
            source_key TEXT UNIQUE,
            FOREIGN KEY (repo, number) REFERENCES triage_items(repo, number)
        );
        CREATE INDEX triage_event_item ON triage_events(repo, number, id);
        """,
    ),
    Migration(
        version=3,
        name="003_feature_flags",
        sql="""
        CREATE TABLE IF NOT EXISTS feature_flags (
            name TEXT PRIMARY KEY,
            enabled INTEGER NOT NULL CHECK (enabled IN (0, 1)),
            updated_at TEXT NOT NULL
        );
        """,
    ),
)


def _init_migrations_table(conn: sqlite3.Connection) -> None:
    conn.execute(
        """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            version INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            applied_at TEXT NOT NULL
        );
        """
    )


def current_schema_version(conn: sqlite3.Connection) -> int:
    """Return the highest applied schema version, or 0 if uninitialized."""
    _init_migrations_table(conn)
    cursor = conn.cursor()
    cursor.execute("SELECT COALESCE(MAX(version), 0) FROM schema_migrations")
    row = cursor.fetchone()
    if row is None or row[0] is None:
        return 0
    return int(str(row[0]))


def get_applied_migrations(conn: sqlite3.Connection) -> list[MigrationRecord]:
    """Return all applied schema migrations ordered by version."""
    _init_migrations_table(conn)
    cursor = conn.cursor()
    cursor.execute("SELECT version, name, applied_at FROM schema_migrations ORDER BY version ASC")
    results: list[MigrationRecord] = []
    for row in cursor.fetchall():
        results.append(
            MigrationRecord(
                version=int(str(row[0])),
                name=str(row[1]),
                applied_at=str(row[2]),
            )
        )
    return results


def run_migrations(conn: sqlite3.Connection) -> int:
    """Apply any pending schema migrations in an immediate transaction.

    Returns the count of new migrations applied.
    """
    _init_migrations_table(conn)
    current_ver = current_schema_version(conn)
    applied_count = 0

    for migration in MIGRATIONS:
        if migration.version > current_ver:
            # Execute within transaction
            conn.execute("BEGIN IMMEDIATE")
            try:
                conn.executescript(migration.sql)
                now_str = datetime.now(UTC).isoformat()
                conn.execute(
                    "INSERT INTO schema_migrations (version, name, applied_at) VALUES (?, ?, ?)",
                    (migration.version, migration.name, now_str),
                )
                conn.execute(f"PRAGMA user_version = {migration.version}")
                conn.commit()
                applied_count += 1
            except Exception:
                conn.rollback()
                raise

    return applied_count
