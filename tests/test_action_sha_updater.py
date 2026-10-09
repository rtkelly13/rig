from unittest.mock import MagicMock, patch

from typer.testing import CliRunner

from shared_utilities.repo_governance.action_sha_updater import app, fetch_latest_release
from shared_utilities.repo_governance.repo_hygiene import ActionPin

runner = CliRunner()


def test_fetch_latest_release_success():
    with patch("urllib.request.urlopen") as mock_urlopen:
        mock_resp_latest = MagicMock()
        mock_resp_latest.read.return_value = b'{"tag_name": "v4.2.2"}'

        mock_resp_commit = MagicMock()
        mock_resp_commit.read.return_value = b'{"sha": "11bd71901bbe5b1630ceea73d27597364c9af683"}'

        mock_urlopen.side_effect = [
            MagicMock(__enter__=MagicMock(return_value=mock_resp_latest)),
            MagicMock(__enter__=MagicMock(return_value=mock_resp_commit)),
        ]

        assert fetch_latest_release("actions/checkout") == ActionPin(
            sha="11bd71901bbe5b1630ceea73d27597364c9af683", tag="v4.2.2"
        )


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
