"""Promote evergreen talks from triage ledger into Obsidian Vault Video Index notes per ADR 0005."""

from __future__ import annotations

import csv
import re
from collections import defaultdict
from dataclasses import dataclass

import typer
from rich.console import Console

from shared_utilities.obsidian.commands.youtube.paths import get_triage_tsv_path
from shared_utilities.obsidian.commands.youtube.taxonomy import DOMAIN_TO_VAULT_FOLDER
from shared_utilities.obsidian.commands.youtube.tsv import decode_row
from shared_utilities.obsidian.config import Config

console = Console()


@dataclass(frozen=True, slots=True)
class IndexConfig:
    """How one vault folder's Video Index hub is titled, tagged and described."""

    title: str
    tags: tuple[str, ...]
    description: str


@dataclass(frozen=True, slots=True)
class IndexedVideo:
    """The triage ledger cells promotion reads."""

    title: str = ""
    channel: str = ""
    url: str = ""
    duration_min: str = ""
    action: str = ""
    domain: str = ""


FOLDER_CONFIG: dict[str, IndexConfig] = {
    "Resources/University": IndexConfig(
        title="University & Foundational Science",
        tags=("university", "science", "math"),
        description="Curated lectures, academic courses, and foundational scientific deep dives.",
    ),
    "Resources/Engineering/Architecture": IndexConfig(
        title="Software Architecture & Distributed Systems",
        tags=("architecture", "distributed-systems"),
        description="Curated architecture talks, distributed systems designs, and scalability masterclasses.",
    ),
    "Resources/Engineering/Engineering-Process": IndexConfig(
        title="Software Craft & Engineering Process",
        tags=("engineering", "software-craft"),
        description=(
            "Curated masterclasses on code quality, testing methodologies, performance "
            "engineering, and systems craftsmanship."
        ),
    ),
    "Resources/Languages": IndexConfig(
        title="Programming Languages & Compilers",
        tags=("languages", "compilers"),
        description="Curated talks on programming languages, type systems, compiler design, and runtime internals.",
    ),
    "Resources/Data/Databases": IndexConfig(
        title="Databases & Data Engineering",
        tags=("data", "databases"),
        description=(
            "Curated deep dives into database engines, analytical storage formats, SQL engines, and data architecture."
        ),
    ),
    "Resources/Engineering/AI": IndexConfig(
        title="Artificial Intelligence & Machine Learning",
        tags=("ai", "machine-learning"),
        description=(
            "Curated lectures and technical explorations in neural networks, LLM architectures, and AI systems."
        ),
    ),
    "Resources/Cloud": IndexConfig(
        title="Cloud Infrastructure & DevOps",
        tags=("cloud", "devops"),
        description=(
            "Curated presentations on cloud architecture, container platforms, "
            "infrastructure-as-code, and observability."
        ),
    ),
    "Resources/Tools": IndexConfig(
        title="Developer Tools & Workflows",
        tags=("tools", "developer-tools"),
        description=(
            "Curated guides and deep dives on terminal environments, CLI tooling, and developer productivity workflows."
        ),
    ),
    "Resources/Leadership": IndexConfig(
        title="Engineering Leadership & Management",
        tags=("leadership", "management"),
        description=(
            "Curated talks on technical leadership, organizational scaling, "
            "engineering strategy, and engineering culture."
        ),
    ),
    "Resources/Design": IndexConfig(
        title="Design, Cinematography & Media Craft",
        tags=("design", "media-craft"),
        description=(
            "Curated video essays, cinematography analyses, storytelling masterclasses, and visual design breakdowns."
        ),
    ),
    "Resources/Personal/General": IndexConfig(
        title="Civil Infrastructure & Transit Networks",
        tags=("infrastructure", "transit"),
        description=(
            "Curated explorations into railway systems, urban planning, and civil engineering infrastructure."
        ),
    ),
    "Resources/Personal/Tech": IndexConfig(
        title="Hardware, Systems & Tech Commentary",
        tags=("hardware", "homelab", "tech"),
        description=(
            "Curated deep dives into computer architecture, silicon hardware, homelabs, and technical commentary."
        ),
    ),
}


def build_video_index_content(
    subfolder: str,
    videos: list[IndexedVideo],
) -> str:
    """Generate Markdown content for a Video Index.md hub file."""
    leaf = subfolder.rsplit("/", maxsplit=1)[-1]
    config = FOLDER_CONFIG.get(subfolder) or IndexConfig(
        title=leaf.replace("-", " "),
        tags=(leaf.lower(),),
        description=(
            "Curated high-value lectures, masterclasses, and technical deep dives indexed from YouTube triage."
        ),
    )
    title = config.title
    tags = list(config.tags)
    desc = config.description

    # Deduplicate videos by URL while preserving channel / title sorting
    seen_urls: set[str] = set()
    vids_sorted = sorted(
        videos,
        key=lambda r: (
            r.channel.strip().lower() or "zzz",
            r.title.strip().lower(),
        ),
    )

    video_lines: list[str] = []
    for v in vids_sorted:
        url = v.url.strip()
        if not url or url in seen_urls:
            continue
        seen_urls.add(url)

        raw_title = v.title or "Video"
        clean_title = re.sub(r"\s+", " ", raw_title).replace("[", "(").replace("]", ")").strip()
        channel = v.channel.strip() or "Independent"
        dur_val = v.duration_min.strip()
        dur = f" ({dur_val}m)" if dur_val else ""
        video_lines.append(f"- [{clean_title}]({url}) — **{channel}**{dur}")

    all_tags = tags + ["video", "index"]
    tags_yaml = "\n".join(f"  - {t}" for t in all_tags)
    videos_body = "\n".join(video_lines)

    return f"""---
type: resource-hub
status: active
tags:
{tags_yaml}
curation_source: youtube_triage
generated:
  by: process:youtube-triage
---

# {title} — Video Index

{desc}

## Videos

{videos_body}
"""


def promote_to_vault(
    dry_run: bool = typer.Option(True, "--dry-run/--apply", help="Dry run or actually create Video Index files"),
) -> None:
    """Promote videos marked 'index_to_vault' in data/youtube_triage.tsv to consolidated Video Index files."""
    tsv_path = get_triage_tsv_path()
    if not tsv_path.exists():
        console.print(f"[red]Ledger missing at {tsv_path}. Run 'vault youtube triage --apply' first.[/red]")
        raise typer.Exit(1)

    cfg = Config()
    vault_root = cfg.vault_path

    with tsv_path.open(encoding="utf-8") as f:
        rows = [decode_row(IndexedVideo, row) for row in csv.DictReader(f, delimiter="\t")]

    to_promote = [r for r in rows if r.action == "index_to_vault"]
    console.print(f"Found [bold]{len(to_promote)}[/bold] videos marked for Vault promotion.")

    by_folder: dict[str, list[IndexedVideo]] = defaultdict(list)
    for r in to_promote:
        domain = r.domain or "engineering"
        subfolder = DOMAIN_TO_VAULT_FOLDER.get(domain, "Resources/Engineering")
        by_folder[subfolder].append(r)

    created = 0
    updated = 0
    for subfolder, vids in sorted(by_folder.items()):
        dest_dir = vault_root / subfolder
        dest_dir.mkdir(parents=True, exist_ok=True)
        index_file = dest_dir / "Video Index.md"

        content = build_video_index_content(subfolder, vids)
        is_update = index_file.exists()

        if dry_run:
            action_desc = "Would update" if is_update else "Would create"
            console.print(f"  [cyan](Dry-run)[/cyan] {action_desc}: {subfolder}/Video Index.md ({len(vids)} videos)")
        else:
            index_file.write_text(content, encoding="utf-8")
            action_desc = "Updated" if is_update else "Created"
            console.print(f"  [green]{action_desc}:[/green] {subfolder}/Video Index.md ({len(vids)} videos)")
            if is_update:
                updated += 1
            else:
                created += 1

    if dry_run:
        console.print("\n[dim]Dry run complete. Run with --apply to write Video Index files.[/dim]")
    else:
        console.print(
            f"\n[green]Promoted {len(to_promote)} videos across {created + updated} Video Index files "
            f"({created} created, {updated} updated).[/green]"
        )
