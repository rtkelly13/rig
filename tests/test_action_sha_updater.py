from unittest.mock import patch

import httpx
from typer.testing import CliRunner

from shared_utilities.repo_governance.action_sha_updater import app, fetch_latest_release
from shared_utilities.repo_governance.repo_hygiene import ActionPin

runner = CliRunner()


def test_fetch_latest_release_success():
    responses = {
        "/repos/actions/checkout/releases/latest": b'{"tag_name": "v4.2.2"}',
        "/repos/actions/checkout/commits/v4.2.2": b'{"sha": "11bd71901bbe5b1630ceea73d27597364c9af683"}',
    }
    with patch("shared_utilities.repo_governance.action_sha_updater._fetch", side_effect=responses.__getitem__):
        assert fetch_latest_release("actions/checkout") == ActionPin(
            sha="11bd71901bbe5b1630ceea73d27597364c9af683", tag="v4.2.2"
        )


def test_fetch_latest_release_falls_back_to_tags_when_no_release():
    def fetch(path: str) -> bytes:
        if path.endswith("/releases/latest"):
            raise httpx.HTTPStatusError("404", request=httpx.Request("GET", path), response=httpx.Response(404))
        return {
            "/repos/o/r/tags": b'[{"name": "v1.0.0"}]',
            "/repos/o/r/commits/v1.0.0": b'{"sha": "abc"}',
        }[path]

    with patch("shared_utilities.repo_governance.action_sha_updater._fetch", side_effect=fetch):
        assert fetch_latest_release("o/r") == ActionPin(sha="abc", tag="v1.0.0")


def test_fetch_latest_release_encodes_tag_in_commit_path():
    responses = {
        "/repos/o/r/releases/latest": b'{"tag_name": "v1#beta"}',
        "/repos/o/r/commits/v1%23beta": b'{"sha": "abc"}',
    }
    with patch("shared_utilities.repo_governance.action_sha_updater._fetch", side_effect=responses.__getitem__):
        assert fetch_latest_release("o/r") == ActionPin(sha="abc", tag="v1#beta")


def test_fetch_latest_release_returns_none_when_unreachable():
    with patch(
        "shared_utilities.repo_governance.action_sha_updater._fetch",
        side_effect=httpx.ConnectError("down"),
    ):
        assert fetch_latest_release("o/r") is None


def test_update_map_dry_run(tmp_path):
    map_file = tmp_path / "action_shas.json"
    map_file.write_text('{\n  "actions/checkout@v4": ["old_sha", "v4.0.0"]\n}\n', encoding="utf-8")

    with patch(
        "shared_utilities.repo_governance.action_sha_updater.fetch_latest_release",
        return_value=ActionPin(sha="new_sha", tag="v4.2.2"),
    ):
        result = runner.invoke(app, ["--map-file", str(map_file), "--dry-run"])
        assert result.exit_code == 0
        assert "Update found" in result.output
        assert "v4.0.0 -> v4.2.2" in result.output
