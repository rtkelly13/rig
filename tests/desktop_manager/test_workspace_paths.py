import os
import time
from pathlib import Path

from desktop_manager.windows_workspace import resolve_versioned_path


def test_resolve_versioned_path_keeps_existing_path(tmp_path: Path):
    exe = tmp_path / "tool.exe"
    exe.write_text("", encoding="utf-8")

    assert resolve_versioned_path(str(exe)) == str(exe)


def test_resolve_versioned_path_returns_original_when_no_search_root_exists(tmp_path: Path):
    missing = tmp_path / "missing" / "deeper" / "tool.exe"

    assert resolve_versioned_path(str(missing)) == str(missing)


def test_resolve_versioned_path_picks_newest_matching_invariant_exe(tmp_path: Path):
    older_dir = tmp_path / "app-1"
    newer_dir = tmp_path / "app-2"
    older_dir.mkdir()
    newer_dir.mkdir()
    older = older_dir / "slack.exe"
    newer = newer_dir / "slack.exe"
    older.write_text("old", encoding="utf-8")
    newer.write_text("new", encoding="utf-8")

    now = time.time()
    os.utime(older, (now - 10, now - 10))
    os.utime(newer, (now, now))

    requested = tmp_path / "app-9" / "slack.exe"

    assert resolve_versioned_path(str(requested)) == str(newer)
