from pathlib import Path

from typer.testing import CliRunner

from shared_utilities.obsidian.cli import app
from shared_utilities.obsidian.commands.youtube import (
    determine_action,
    determine_action_with_reason,
    find_vault_indexed_video_ids,
    get_triage_tsv_path,
    get_youtube_data_dir,
)

runner = CliRunner()


def test_youtube_cli_help():
    result = runner.invoke(app, ["youtube", "--help"])
    assert result.exit_code == 0
    assert "YouTube" in result.output
    assert "fetch" in result.output
    assert "triage" in result.output
    assert "promote" in result.output
    assert "cleanup" in result.output


def test_find_vault_indexed_video_ids(tmp_path: Path):
    note1 = tmp_path / "Note1.md"
    note1.write_text(
        "Check this out: https://www.youtube.com/watch?v=fJduAvm70Ds and also https://youtu.be/Xr92U_8bXjU.",
        encoding="utf-8",
    )
    note2 = tmp_path / "Note2.md"
    note2.write_text("No youtube links here.", encoding="utf-8")

    ids = find_vault_indexed_video_ids(tmp_path)
    assert ids == {"fJduAvm70Ds", "Xr92U_8bXjU"}


def test_paths_helpers(monkeypatch, tmp_path: Path):
    vault_dir = tmp_path / "Vault"
    vault_dir.mkdir()
    monkeypatch.setenv("VAULT_PATH", str(vault_dir))

    data_dir = get_youtube_data_dir()
    assert data_dir == tmp_path / "data" / "youtube"
    assert data_dir.is_dir()

    tsv_path = get_triage_tsv_path()
    assert tsv_path == tmp_path / "data" / "youtube_triage.tsv"


def test_determine_action():
    # Watched evergreen content in substantive domains SHOULD be indexed to the vault
    assert (
        determine_action(
            is_watched=True,
            quality=2.5,
            time_sensitivity="evergreen",
            raw_action="keep_to_watch",
            domain="science_math",
        )
        == "index_to_vault"
    )

    # Watched non-evergreen content gets cleared
    assert (
        determine_action(
            is_watched=True,
            quality=1.2,
            time_sensitivity="versioned",
            raw_action="keep_to_watch",
            domain="engineering",
        )
        == "clear_down"
    )

    # Ephemeral or low quality (< 0.35) clear_down
    assert (
        determine_action(is_watched=False, quality=0.2, time_sensitivity="evergreen", raw_action="keep_to_watch")
        == "clear_down"
    )
    assert (
        determine_action(is_watched=False, quality=1.0, time_sensitivity="ephemeral", raw_action="keep_to_watch")
        == "clear_down"
    )

    # High quality evergreen tech / science -> index_to_vault
    assert (
        determine_action(
            is_watched=False,
            quality=2.0,
            time_sensitivity="evergreen",
            raw_action="keep_to_watch",
            domain="science_math",
        )
        == "index_to_vault"
    )
    assert (
        determine_action(
            is_watched=False,
            quality=1.9,
            time_sensitivity="slow_moving",
            raw_action="keep_to_watch",
            domain="architecture",
        )
        == "index_to_vault"
    )

    # Entertainment or sports -> keep_to_watch even if high quality, never index_to_vault
    assert (
        determine_action(
            is_watched=False,
            quality=2.2,
            time_sensitivity="evergreen",
            raw_action="index_to_vault",
            domain="sports",
        )
        == "keep_to_watch"
    )
    assert (
        determine_action(
            is_watched=False,
            quality=2.0,
            time_sensitivity="evergreen",
            raw_action="keep_to_watch",
            domain="entertainment",
        )
        == "keep_to_watch"
    )

    # Medium quality unwatched substantive content -> keep_to_watch
    assert (
        determine_action(
            is_watched=False,
            quality=1.2,
            time_sensitivity="slow_moving",
            raw_action="keep_to_watch",
            domain="engineering",
        )
        == "keep_to_watch"
    )

    # Comedy / satire / protected creators are NEVER purged even if ephemeral
    assert (
        determine_action(
            is_watched=False,
            quality=0.44,
            time_sensitivity="ephemeral",
            raw_action="keep_to_watch",
            domain="leadership",
            title="Will taking ayahuasca help you maximize shareholder value?",
            channel="Good Work",
        )
        == "keep_to_watch"
    )
    assert (
        determine_action(
            is_watched=False,
            quality=0.47,
            time_sensitivity="ephemeral",
            raw_action="keep_to_watch",
            domain="entertainment",
            title="U.S. Marines vs. UK Special Forces - Who Wins Paintball?",
            channel="Max Fosh",
        )
        == "keep_to_watch"
    )

    # Test explicit reasons
    decision = determine_action_with_reason(
        is_watched=True,
        quality=1.2,
        time_sensitivity="versioned",
        raw_action="keep_to_watch",
        domain="engineering",
    )
    act, reason = decision.action, decision.reason
    assert act == "clear_down"
    assert reason == "watched_versioned_material"

    decision = determine_action_with_reason(
        is_watched=False,
        quality=0.2,
        time_sensitivity="evergreen",
        raw_action="keep_to_watch",
    )
    act, reason = decision.action, decision.reason
    assert act == "clear_down"
    assert reason == "low_quality_score"

    decision = determine_action_with_reason(
        is_watched=True,
        quality=2.5,
        time_sensitivity="evergreen",
        raw_action="keep_to_watch",
        domain="science_math",
    )
    act, reason = decision.action, decision.reason
    assert act == "index_to_vault"
    assert reason == "evergreen_technical_lecture"


def test_build_video_index_content():
    from shared_utilities.obsidian.commands.youtube.promote import IndexedVideo, build_video_index_content

    videos = [
        IndexedVideo(
            title="Scaling Up to 10 Million Users [REPEAT]",
            channel="AWS Events",
            url="https://www.youtube.com/watch?v=repeat123",
            duration_min="60",
        ),
        IndexedVideo(
            title="A Well-Architected Journey",
            channel="AWS Events",
            url="https://www.youtube.com/watch?v=arch123",
            duration_min="45",
        ),
        IndexedVideo(
            title="A Well-Architected Journey Duplicate",
            channel="AWS Events",
            url="https://www.youtube.com/watch?v=arch123",
            duration_min="45",
        ),
    ]

    content = build_video_index_content("Resources/Engineering/Architecture", videos)

    assert "type: resource-hub" in content
    assert "status: active" in content
    assert "- architecture" in content
    assert "- video" in content
    assert "- index" in content
    assert "curation_source: youtube_triage" in content
    assert "by: process:youtube-triage" in content
    assert "# Software Architecture & Distributed Systems — Video Index" in content
    assert "## Videos" in content
    # Ensure deduplicated: arch123 should appear only once
    assert content.count("https://www.youtube.com/watch?v=arch123") == 1
    # Check link formatting and bracket escaping: [REPEAT] -> (REPEAT)
    assert "[Scaling Up to 10 Million Users (REPEAT)]" in content
    assert "— **AWS Events** (60m)" in content


def test_promote_command(monkeypatch, tmp_path: Path):
    vault_dir = tmp_path / "Vault"
    vault_dir.mkdir()
    data_dir = tmp_path / "data"
    data_dir.mkdir()

    monkeypatch.setenv("VAULT_PATH", str(vault_dir))

    tsv = data_dir / "youtube_triage.tsv"
    tsv.write_text(
        "id\ttitle\tchannel\tduration_min\turl\twatched\tin_vault\ttime_sensitivity\tstill_current\tdomain\tquality\taction\tconfidence\n"
        "123\tGreat Talk\tTechConf\t45\thttps://www.youtube.com/watch?v=123\tno\tno\tevergreen\t0.9\tarchitecture\t2.0\tindex_to_vault\t0.9\n"
        "456\tSkip Me\tCasual\t5\thttps://www.youtube.com/watch?v=456\tno\tno\tephemeral\t0.1\tentertainment\t0.2\tclear_down\t0.9\n",
        encoding="utf-8",
    )

    # Dry run
    res_dry = runner.invoke(app, ["youtube", "promote", "--dry-run"])
    assert res_dry.exit_code == 0
    assert "Would create: Resources/Engineering/Architecture/Video Index.md" in res_dry.output
    arch_index = vault_dir / "Resources" / "Engineering" / "Architecture" / "Video Index.md"
    assert not arch_index.exists()

    # Apply
    res_apply = runner.invoke(app, ["youtube", "promote", "--apply"])
    assert res_apply.exit_code == 0
    assert "Created: Resources/Engineering/Architecture/Video Index.md" in res_apply.output
    assert arch_index.exists()
    content = arch_index.read_text(encoding="utf-8")
    assert "https://www.youtube.com/watch?v=123" in content
    assert "https://www.youtube.com/watch?v=456" not in content
