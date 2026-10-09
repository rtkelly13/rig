"""Compatibility facade for the canonical :mod:`shared_utilities.skills` system."""

from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path
from typing import Final

from rich.console import Console

from shared_utilities.skills.engine import (
    SkillFrontmatter,
    discover_all_skills,
    get_system_directory,
    install_skill_link,
    sync_skill_symlinks,
)
from shared_utilities.skills.models import CLI_SYSTEM_DISPLAY_NAMES, CliSystem

from ...config.loader import load_user_config, save_user_config
from ...config.models import SkillPluginSource

console = Console()
VENDORS_DIR: Final = Path.home() / ".config" / "devenv" / "vendors"


@dataclass
class SkillManifest:
    """Legacy manifest shape retained for existing callers."""

    name: str
    description: str
    folder_path: Path
    skill_md_path: Path
    plugin_name: str = "local"


def parse_skill_frontmatter(skill_md: Path) -> SkillFrontmatter:
    """Use the canonical YAML-aware parser."""
    from shared_utilities.skills.engine import parse_skill_frontmatter as parse

    return parse(skill_md)


def get_global_agent_skill_dirs() -> dict[str, Path]:
    """Canonical target directories by display name, including the cross-agent path."""
    return {CLI_SYSTEM_DISPLAY_NAMES[system]: get_system_directory(system) for system in CliSystem}


def get_registered_plugins() -> list[SkillPluginSource]:
    """Return legacy plugin registrations for compatibility commands."""
    return list(load_user_config().skill_plugins)


def register_plugin_source(name: str, location: str) -> None:
    cfg = load_user_config()
    existing = next((plugin for plugin in cfg.skill_plugins if plugin.name == name), None)
    if existing:
        existing.location = location
        existing.enabled = True
    else:
        cfg.skill_plugins.append(SkillPluginSource(name=name, location=location, enabled=True))
    save_user_config(cfg)
    console.print(f"[bold green]✓ Registered skill plugin source:[/bold green] {name} ({location})")


def unregister_plugin_source(name: str) -> bool:
    cfg = load_user_config()
    initial_len = len(cfg.skill_plugins)
    cfg.skill_plugins = [plugin for plugin in cfg.skill_plugins if plugin.name != name]
    if len(cfg.skill_plugins) == initial_len:
        console.print(f"[yellow]Plugin source not found:[/yellow] {name}")
        return False
    save_user_config(cfg)
    console.print(f"[green]✓ Removed skill plugin source:[/green] {name}")
    return True


def sync_plugin_source(plugin: SkillPluginSource, base_vendors_dir: Path = VENDORS_DIR) -> bool:
    """Retain the legacy source-sync contract; discovery remains canonical."""
    from shared_utilities.skills.vendor import UpstreamVendor, clone_or_update_vendor

    if not plugin.enabled:
        return False
    if Path(plugin.location).expanduser().is_dir():
        return True
    try:
        clone_or_update_vendor(
            UpstreamVendor(name=plugin.name, url=plugin.location),
            clones_dir=base_vendors_dir,
        )
        return True
    except (OSError, RuntimeError):
        return False


def sync_all_plugins(base_vendors_dir: Path = VENDORS_DIR) -> dict[str, bool]:
    return {
        plugin.name: sync_plugin_source(plugin, base_vendors_dir)
        for plugin in get_registered_plugins()
        if plugin.enabled
    }


def discover_skills(search_paths: list[Path] | None = None) -> list[SkillManifest]:
    """Discover through the canonical engine and adapt manifests for legacy callers."""
    manifests = discover_all_skills(search_paths=search_paths)
    return [
        SkillManifest(
            name=manifest.name,
            description=manifest.description,
            folder_path=manifest.folder_path,
            skill_md_path=manifest.skill_md_path,
            plugin_name=manifest.source_name,
        )
        for manifest in manifests
    ]


def install_skill_to_target(skill: SkillManifest, target_dir: Path, dry_run: bool = False) -> bool:
    """Install one skill through the canonical link primitive."""
    return install_skill_link(skill.name, skill.folder_path, target_dir, dry_run=dry_run)


def install_skills_globally(search_paths: list[Path] | None = None, dry_run: bool = False) -> int:
    """Delegate global mirroring to the canonical engine across all targets."""
    results = sync_skill_symlinks(
        systems=list(CliSystem),
        dry_run=dry_run,
        search_paths=search_paths,
    )
    return min(results.values(), default=0)
