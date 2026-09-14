"""Plugin-based skill vendoring, discovery, and global installation across AI agents."""

from __future__ import annotations

import shutil
import subprocess
from collections.abc import Sequence
from dataclasses import dataclass
from pathlib import Path

from rich.console import Console
from rich.table import Table

from ...config.loader import load_user_config, save_user_config
from ...config.models import SkillPluginSource

console = Console()

VENDORS_DIR = Path.home() / ".config" / "devenv" / "vendors"

# Curated default plugin source
DEFAULT_COMMUNITY_PLUGIN = SkillPluginSource(
    name="community-engineering",
    location="https://github.com/mattpocock/skills.git",
    enabled=True,
)


@dataclass
class SkillManifest:
    """Discovered skill metadata."""

    name: str
    description: str
    folder_path: Path
    skill_md_path: Path
    plugin_name: str = "local"


def get_global_agent_skill_dirs() -> list[tuple[str, Path]]:
    """Return all target global skill directories for supported AI agents."""
    home = Path.home()
    return [
        ("Google Antigravity", home / ".gemini" / "config" / "skills"),
        ("Cross-Agent Standard", home / ".agents" / "skills"),
        ("Claude Code", home / ".claude" / "skills"),
        ("OpenCode", home / ".config" / "opencode" / "skills"),
        ("OpenAI Codex", home / ".codex" / "skills"),
    ]


def parse_skill_frontmatter(skill_md: Path) -> tuple[str, str]:
    """Extract name and description from SKILL.md YAML frontmatter."""
    default_name = skill_md.parent.name
    default_desc = "Custom AI agent skill"

    if not skill_md.is_file():
        return default_name, default_desc

    try:
        content = skill_md.read_text(encoding="utf-8", errors="replace")
        if content.startswith("---"):
            parts = content.split("---", 2)
            if len(parts) >= 3:
                frontmatter = parts[1]
                name = default_name
                desc = default_desc
                for line in frontmatter.splitlines():
                    line = line.strip()
                    if line.startswith("name:"):
                        name = line.replace("name:", "").strip().strip("'\"")
                    elif line.startswith("description:"):
                        desc = line.replace("description:", "").strip().strip("'\"")
                return name, desc
    except Exception:
        pass

    return default_name, default_desc


def get_registered_plugins() -> list[SkillPluginSource]:
    """Return list of configured skill plugin sources, including defaults."""
    cfg = load_user_config()
    plugins = list(cfg.skill_plugins)
    # If no plugins configured, include the default curated community plugin
    if not plugins:
        # Check if local external clone exists first
        local_external = Path.home() / "code" / "external" / "skills"
        if local_external.is_dir():
            plugins.append(
                SkillPluginSource(
                    name="community-engineering",
                    location=str(local_external),
                    enabled=True,
                )
            )
        else:
            plugins.append(DEFAULT_COMMUNITY_PLUGIN)
    return plugins


def register_plugin_source(name: str, location: str) -> None:
    """Add or update a skill plugin vendor source in user configuration."""
    cfg = load_user_config()
    existing = next((p for p in cfg.skill_plugins if p.name == name), None)
    if existing:
        existing.location = location
        existing.enabled = True
    else:
        cfg.skill_plugins.append(SkillPluginSource(name=name, location=location, enabled=True))
    save_user_config(cfg)
    console.print(f"[bold green]✓ Registered skill plugin source:[/bold green] {name} ({location})")


def unregister_plugin_source(name: str) -> bool:
    """Remove a skill plugin source from configuration."""
    cfg = load_user_config()
    initial_len = len(cfg.skill_plugins)
    cfg.skill_plugins = [p for p in cfg.skill_plugins if p.name != name]
    if len(cfg.skill_plugins) < initial_len:
        save_user_config(cfg)
        console.print(f"[green]✓ Removed skill plugin source:[/green] {name}")
        return True
    console.print(f"[yellow]Plugin source not found:[/yellow] {name}")
    return False


def sync_plugin_source(plugin: SkillPluginSource, base_vendors_dir: Path = VENDORS_DIR) -> bool:
    """Vendor / sync a skill plugin from its location (Git URL or local directory)."""
    if not plugin.enabled:
        return False

    target_dir = base_vendors_dir / plugin.name
    loc = plugin.location

    # If it's a local filesystem directory, verify presence
    if Path(loc).expanduser().is_dir():
        console.print(f"[green]✓ Linked local plugin directory:[/green] {plugin.name} -> {loc}")
        return True

    # If it's a Git repository URL
    base_vendors_dir.mkdir(parents=True, exist_ok=True)
    if (target_dir / ".git").is_dir():
        console.print(f"[cyan]Syncing {plugin.name} ({loc})...[/cyan]")
        res = subprocess.run(
            ["git", "-C", str(target_dir), "pull", "--ff-only"],
            capture_output=True,
            text=True,
        )
        if res.returncode == 0:
            console.print(f"[green]✓ Updated vendored plugin {plugin.name}[/green]")
            return True
        console.print(f"[yellow]! git pull encountered: {res.stderr.strip()}[/yellow]")
        return False

    console.print(f"[cyan]Vendoring {plugin.name} from {loc}...[/cyan]")
    res = subprocess.run(
        ["git", "clone", "--depth", "1", loc, str(target_dir)],
        capture_output=True,
        text=True,
    )
    if res.returncode == 0:
        console.print(f"[bold green]✓ Successfully vendored plugin {plugin.name}[/bold green]")
        return True
    console.print(f"[red]✗ Failed to vendor {plugin.name}: {res.stderr.strip()}[/red]")
    return False


def sync_all_plugins(base_vendors_dir: Path = VENDORS_DIR) -> dict[str, bool]:
    """Sync all registered skill plugins into the vendor store."""
    plugins = get_registered_plugins()
    results: dict[str, bool] = {}
    for p in plugins:
        if p.enabled:
            results[p.name] = sync_plugin_source(p, base_vendors_dir=base_vendors_dir)
    return results


def discover_skills(search_paths: Sequence[Path] | None = None) -> list[SkillManifest]:
    """Discover all skills across workspace, vendored plugins, and configured search paths."""
    skills: list[SkillManifest] = []
    seen_names: set[str] = set()

    if search_paths is not None:
        candidate_paths = [(p.name, p) for p in search_paths]
    else:
        candidate_paths: list[tuple[str, Path]] = []
        # 1. Local repository skills (Highest Priority)
        cwd_skills = Path.cwd() / "skills"
        if cwd_skills.is_dir():
            candidate_paths.append(("workspace", cwd_skills))

        # 2. Canonical shared-utilities repository skills
        canonical_skills = Path(__file__).resolve().parents[5] / "skills"
        if canonical_skills.is_dir() and (
            not cwd_skills.is_dir() or canonical_skills.resolve() != cwd_skills.resolve()
        ):
            candidate_paths.append(("shared-utilities", canonical_skills))

        # 3. User personal custom overrides (~/.config/devenv/skills)
        user_custom = Path.home() / ".config" / "devenv" / "skills"
        if user_custom.is_dir():
            candidate_paths.append(("user-custom", user_custom))

        # 3. Registered plugins and vendored directories
        for p in get_registered_plugins():
            if not p.enabled:
                continue
            local_path = Path(p.location).expanduser()
            if local_path.is_dir():
                candidate_paths.append((p.name, local_path))
            else:
                vendored_path = VENDORS_DIR / p.name
                if vendored_path.is_dir():
                    candidate_paths.append((p.name, vendored_path))

    for plugin_name, path in candidate_paths:
        if not path.is_dir():
            continue

        for skill_md in sorted(path.rglob("SKILL.md")):
            # Skip build caches, node_modules, temp
            ignored_parts = ("node_modules", "dist", "build", "temp")
            if any(part.startswith(".") or part in ignored_parts for part in skill_md.parts):
                continue

            folder = skill_md.parent
            name, desc = parse_skill_frontmatter(skill_md)
            # Silent priority hierarchy: first seen wins
            if name not in seen_names:
                skills.append(
                    SkillManifest(
                        name=name,
                        description=desc,
                        folder_path=folder.resolve(),
                        skill_md_path=skill_md.resolve(),
                        plugin_name=plugin_name,
                    )
                )
                seen_names.add(name)

    return skills


def install_skill_to_target(skill: SkillManifest, target_dir: Path, dry_run: bool = False) -> bool:
    """Symlink (or copy) a skill into a target global agent directory."""
    if dry_run:
        return True

    try:
        target_dir.mkdir(parents=True, exist_ok=True)
        dest_link = target_dir / skill.name

        # If already linked or exists
        if dest_link.is_symlink() or dest_link.exists():
            if dest_link.is_symlink() and dest_link.resolve() == skill.folder_path:
                return True
            # Remove stale target
            if dest_link.is_dir() and not dest_link.is_symlink():
                shutil.rmtree(dest_link)
            else:
                dest_link.unlink()

        try:
            # Create relative or absolute symlink
            dest_link.symlink_to(skill.folder_path, target_is_directory=True)
            return True
        except OSError:
            # Fallback to copy on systems without symlink privileges
            shutil.copytree(skill.folder_path, dest_link)
            return True
    except Exception as e:
        console.print(f"[yellow]! Failed to install skill '{skill.name}' to {target_dir}: {e}[/yellow]")
        return False


def install_skills_globally(search_paths: Sequence[Path] | None = None, dry_run: bool = False) -> int:
    """Discover all skills across plugins and install/symlink them to all global agent dirs."""
    skills = discover_skills(search_paths)
    target_dirs = get_global_agent_skill_dirs()

    if not skills:
        console.print(
            "[yellow]No skills discovered. Run 'devenv skills vendor sync' to fetch registered plugins.[/yellow]"
        )
        return 0

    console.print(f"\n[bold cyan]Found {len(skills)} skill(s) across plugins to deploy globally:[/bold cyan]")
    table = Table(title="Global Skills Deployment", show_header=True)
    table.add_column("Skill Name", style="cyan")
    table.add_column("Plugin Source", style="magenta")
    table.add_column("Global Targets", style="green")

    active_names = {s.name for s in skills}
    installed_count = 0

    for skill in skills:
        success_targets: list[str] = []
        for agent_name, target_dir in target_dirs:
            ok = install_skill_to_target(skill, target_dir, dry_run=dry_run)
            if ok:
                success_targets.append(agent_name)

        if len(success_targets) == len(target_dirs):
            status_text = f"✓ All {len(target_dirs)} agents"
            installed_count += 1
        else:
            status_text = f"{len(success_targets)}/{len(target_dirs)} agents"

        table.add_row(skill.name, skill.plugin_name, status_text)

    # Total Directory Mirroring: prune stale entries not in active_names
    if not dry_run:
        for _, target_dir in target_dirs:
            if target_dir.is_dir():
                for item in target_dir.iterdir():
                    if item.name not in active_names:
                        if item.is_symlink() or item.is_file():
                            item.unlink()
                        elif item.is_dir():
                            shutil.rmtree(item)

    console.print(table)
    console.print()

    if dry_run:
        console.print("[dim]Dry run: no global symlinks created.[/dim]")
    else:
        console.print(
            f"[bold green]✓ Successfully provisioned {installed_count} skill(s) "
            "globally across all AI coding agents![/bold green]"
        )

    return installed_count
