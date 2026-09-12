"""Tests for virtual monorepo estate workspace CLI and engine."""

import json
import pathlib

import pytest
from typer.testing import CliRunner

from shared_utilities.workspace.cli import app
from shared_utilities.workspace.engine import (
    audit_estate,
    clean_estate_item,
    load_managed_specs,
)
from shared_utilities.workspace.models import (
    EstateItem,
    EstateItemKind,
)

runner = CliRunner()


@pytest.fixture
def mock_estate(tmp_path: pathlib.Path) -> tuple[pathlib.Path, pathlib.Path]:
    """Sets up a temporary estate with managed clones, worktrees, and unmanaged items."""
    estate_dir = tmp_path / "personal"
    estate_dir.mkdir()

    # 1. Managed repo clone
    managed_repo = estate_dir / "my-managed-app"
    managed_repo.mkdir()
    (managed_repo / ".git").mkdir()

    # 2. Linked worktree (where .git is a file)
    worktree = estate_dir / "my-managed-app-golden"
    worktree.mkdir()
    (worktree / ".git").write_text("gitdir: /some/path\n")

    # 3. Known system files
    (estate_dir / "personal.code-workspace").write_text("{}")
    (estate_dir / ".claude").mkdir()

    # 4. Unmanaged repo
    unmanaged_repo = estate_dir / "rogue-repo"
    unmanaged_repo.mkdir()
    (unmanaged_repo / ".git").mkdir()

    # 5. Unmanaged stray dir
    unmanaged_dir = estate_dir / "random-scratch"
    unmanaged_dir.mkdir()

    # 6. Unmanaged stray file
    (estate_dir / "junk.txt").write_text("debris")

    # Managed projects JSON
    config_file = tmp_path / "managed-projects.json"
    config_payload = {
        "projects": [
            {
                "name": "my-managed-app",
                "repo": "git@github.com:rtkelly13/my-managed-app.git",
                "description": "Core app",
            },
            {
                "name": "missing-app",
                "repo": "git@github.com:rtkelly13/missing-app.git",
                "description": "Remote only",
            },
        ]
    }
    config_file.write_text(json.dumps(config_payload), encoding="utf-8")

    return estate_dir, config_file


def test_load_managed_specs(mock_estate: tuple[pathlib.Path, pathlib.Path]):
    _, config_file = mock_estate
    specs = load_managed_specs(config_file)
    assert len(specs) == 2
    assert specs[0].name == "my-managed-app"
    assert specs[1].name == "missing-app"


def test_audit_estate(mock_estate: tuple[pathlib.Path, pathlib.Path]):
    estate_dir, config_file = mock_estate
    specs = load_managed_specs(config_file)
    result = audit_estate(estate_dir, specs=specs)

    assert not result.is_clean
    assert len(result.managed_repos) == 1
    assert result.managed_repos[0].name == "my-managed-app"
    assert len(result.linked_worktrees) == 1
    assert result.linked_worktrees[0].name == "my-managed-app-golden"
    assert len(result.known_system_items) == 2
    assert len(result.missing_managed_repos) == 1
    assert result.missing_managed_repos[0].name == "missing-app"

    unmanaged_names = {item.name for item in result.unmanaged_items}
    assert unmanaged_names == {"rogue-repo", "random-scratch", "junk.txt"}


def test_clean_estate_item(tmp_path: pathlib.Path):
    # 1. Unmanaged file
    stray_file = tmp_path / "stray.log"
    stray_file.write_text("temp")
    item_file = EstateItem(
        name="stray.log",
        path=stray_file,
        kind=EstateItemKind.UNMANAGED_FILE,
        is_dir=False,
    )
    ok, msg = clean_estate_item(item_file, dry_run=True)
    assert ok
    assert "[dry-run]" in msg
    assert stray_file.exists()

    ok, msg = clean_estate_item(item_file, dry_run=False)
    assert ok
    assert not stray_file.exists()

    # 2. Refusal on managed item
    managed_item = EstateItem(
        name="managed",
        path=tmp_path,
        kind=EstateItemKind.MANAGED_REPO,
        is_dir=True,
    )
    ok, msg = clean_estate_item(managed_item, dry_run=False)
    assert not ok
    assert "Refused" in msg


def test_cli_audit_and_json(mock_estate: tuple[pathlib.Path, pathlib.Path]):
    estate_dir, config_file = mock_estate
    res = runner.invoke(
        app,
        ["audit", "--root", str(estate_dir), "--config", str(config_file), "--json"],
    )
    assert res.exit_code == 0
    data = json.loads(res.stdout)
    assert not data["is_clean"]
    assert len(data["managed_repos"]) == 1
    assert len(data["unmanaged_items"]) == 3


def test_cli_audit_strict(mock_estate: tuple[pathlib.Path, pathlib.Path]):
    estate_dir, config_file = mock_estate
    res = runner.invoke(
        app,
        ["audit", "--root", str(estate_dir), "--config", str(config_file), "--strict"],
    )
    assert res.exit_code == 1
