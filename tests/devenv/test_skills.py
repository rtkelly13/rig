"""Tests for custom skills discovery and global deployment."""

from pathlib import Path
from unittest.mock import MagicMock

import pytest

from shared_utilities.devenv.config.models import SkillPluginSource
from shared_utilities.devenv.steps.ai_tools.skills import (
    SkillManifest,
    discover_skills,
    get_registered_plugins,
    install_skill_to_target,
    parse_skill_frontmatter,
    register_plugin_source,
    sync_plugin_source,
    unregister_plugin_source,
)


@pytest.mark.ci
def test_parse_skill_frontmatter(tmp_path: Path):
    skill_file = tmp_path / "SKILL.md"
    skill_file.write_text(
        "---\nname: my-awesome-skill\ndescription: A test skill for AI agents\n---\n# Docs\n",
        encoding="utf-8",
    )

    frontmatter = parse_skill_frontmatter(skill_file)
    name, desc = frontmatter.name, frontmatter.description
    assert name == "my-awesome-skill"
    assert desc == "A test skill for AI agents"


@pytest.mark.ci
def test_parse_skill_frontmatter_supports_yaml_block_descriptions(tmp_path: Path):
    skill_file = tmp_path / "SKILL.md"
    skill_file.write_text(
        "---\nname: block-skill\ndescription: >\n  A folded description\n  with multiple lines.\n---\n",
        encoding="utf-8",
    )

    frontmatter = parse_skill_frontmatter(skill_file)
    name, desc = frontmatter.name, frontmatter.description

    assert name == "block-skill"
    assert desc == "A folded description with multiple lines."


@pytest.mark.ci
def test_legacy_discovery_uses_canonical_parser(tmp_path: Path):
    skill_dir = tmp_path / "tdd"
    skill_dir.mkdir()
    (skill_dir / "SKILL.md").write_text(
        "---\nname: tdd\ndescription: >\n  Canonical metadata parser\n---\n",
        encoding="utf-8",
    )

    assert discover_skills([tmp_path])[0].description == "Canonical metadata parser"


@pytest.mark.ci
def test_plugin_source_registration(tmp_path: Path, monkeypatch: pytest.MonkeyPatch):
    fake_config_path = tmp_path / "devenv" / "config.json"
    monkeypatch.setattr("shared_utilities.devenv.config.loader.CONFIG_PATH", fake_config_path)

    register_plugin_source("my-plugin", "https://github.com/example/skills.git")

    plugins = get_registered_plugins()
    assert any(p.name == "my-plugin" for p in plugins)

    removed = unregister_plugin_source("my-plugin")
    assert removed
    plugins_after = get_registered_plugins()
    assert not any(p.name == "my-plugin" for p in plugins_after)


@pytest.mark.ci
def test_discover_skills_recursive(tmp_path: Path):
    skills_root = tmp_path / "skills"
    skills_root.mkdir()

    # Nested engineering skill
    tdd_dir = skills_root / "engineering" / "tdd"
    tdd_dir.mkdir(parents=True)
    (tdd_dir / "SKILL.md").write_text(
        "---\nname: tdd\ndescription: Test-driven development workflow\n---\n",
        encoding="utf-8",
    )

    # Nested productivity skill
    handoff_dir = skills_root / "productivity" / "handoff"
    handoff_dir.mkdir(parents=True)
    (handoff_dir / "SKILL.md").write_text(
        "---\nname: handoff\ndescription: Context compacting skill\n---\n",
        encoding="utf-8",
    )

    discovered = discover_skills([skills_root])
    assert len(discovered) == 2
    names = {s.name for s in discovered}
    assert names == {"tdd", "handoff"}


@pytest.mark.ci
def test_sync_plugin_source_mock(tmp_path: Path, monkeypatch: pytest.MonkeyPatch):
    mock_run = MagicMock()
    mock_run.return_value.returncode = 0
    monkeypatch.setattr("subprocess.run", mock_run)

    plugin = SkillPluginSource(name="custom-repo", location="https://github.com/example/skills.git")
    ok = sync_plugin_source(plugin, base_vendors_dir=tmp_path / "vendors")
    assert ok
    mock_run.assert_called_once()


@pytest.mark.ci
def test_install_skill_to_target(tmp_path: Path):
    skill_dir = tmp_path / "source_skills" / "my-skill"
    skill_dir.mkdir(parents=True)
    (skill_dir / "SKILL.md").write_text("# Hello", encoding="utf-8")

    manifest = SkillManifest(
        name="my-skill",
        description="Demo",
        folder_path=skill_dir,
        skill_md_path=skill_dir / "SKILL.md",
    )

    target_agent_dir = tmp_path / "global_agent_skills"

    success = install_skill_to_target(manifest, target_agent_dir, dry_run=False)
    assert success
    installed_link = target_agent_dir / "my-skill"
    assert installed_link.exists()
    assert (installed_link / "SKILL.md").is_file()
