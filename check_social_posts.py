import re
import sys
from pathlib import Path


def _vault_root() -> Path:
    """Resolve vault root from TVS config or fall back to env."""
    try:
        from tvs.config import get_vault_path

        return get_vault_path()
    except ImportError:
        return Path("~/code/personal/obsidian-vault/Vault").expanduser()


VAULT_ROOT = _vault_root()
RESOURCES_DIR = VAULT_ROOT / "Resources"
SOCIAL_POSTS_DIR = VAULT_ROOT / "Social Media Posts"


def get_frontmatter(content: str) -> str:
    if content.startswith("---"):
        end = content.find("---", 3)
        if end != -1:
            return content[3:end]
    return ""


def get_source(frontmatter: str) -> str | None:
    match = re.search(r"^source:\s*(.*)$", frontmatter, re.MULTILINE)
    if match:
        return match.group(1).strip()
    return None


def get_related_article(frontmatter: str) -> str | None:
    match = re.search(r'^related_article:\s*"?\[\[(.*?)\]\]"?', frontmatter, re.MULTILINE)
    if match:
        return match.group(1).strip()
    return None


def main() -> int:
    source_to_resource: dict[str, str] = {}
    for file_path in RESOURCES_DIR.rglob("*.md"):
        try:
            content = file_path.read_text(encoding="utf-8")
            frontmatter = get_frontmatter(content)
            source = get_source(frontmatter)
            if source:
                source_to_resource[source] = file_path.name
        except Exception:
            continue

    total_posts = 0
    posts_with_source = 0
    posts_with_resource = 0
    mismatches = 0
    lines: list[str] = []

    for file_path in SOCIAL_POSTS_DIR.glob("*.md"):
        total_posts += 1
        content = file_path.read_text(encoding="utf-8")
        frontmatter = get_frontmatter(content)
        source = get_source(frontmatter)
        current_related = get_related_article(frontmatter)

        if source:
            posts_with_source += 1
            if source in source_to_resource:
                posts_with_resource += 1
                winner = source_to_resource[source]
                if current_related != winner:
                    mismatches += 1
                    lines.extend(
                        [
                            f"Mismatch in {file_path.name}:",
                            f"  Source: {source}",
                            f"  Current: {current_related}",
                            f"  Winner: {winner}",
                        ]
                    )

    lines.extend(
        [
            f"Total posts: {total_posts}",
            f"Posts with source in FM: {posts_with_source}",
            f"Posts with matching resource: {posts_with_resource}",
            f"Mismatches found: {mismatches}",
        ]
    )
    sys.stdout.write("\n".join(lines) + "\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
