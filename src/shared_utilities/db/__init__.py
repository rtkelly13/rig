"""SQLite persistence, migration engine, and backup management for rig."""

from __future__ import annotations

from shared_utilities.db.backup import backup_database, default_backup_dir
from shared_utilities.db.connection import default_db_path, get_db_connection
from shared_utilities.db.jobs_repo import JobRunRecord, get_recent_job_runs, record_job_run, update_job_run
from shared_utilities.db.migrations import (
    MigrationRecord,
    current_schema_version,
    get_applied_migrations,
    run_migrations,
)
from shared_utilities.db.presets_repo import (
    OpticalPresetRecord,
    get_presets_for_project,
    save_optical_preset,
)

__all__ = [
    "JobRunRecord",
    "MigrationRecord",
    "OpticalPresetRecord",
    "backup_database",
    "current_schema_version",
    "default_backup_dir",
    "default_db_path",
    "get_applied_migrations",
    "get_db_connection",
    "get_presets_for_project",
    "get_recent_job_runs",
    "record_job_run",
    "run_migrations",
    "save_optical_preset",
    "update_job_run",
]
