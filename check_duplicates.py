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


def main() -> int:
    source_map: dict[str, list[str]] = {}
    for file_path in RESOURCES_DIR.glob("*.md"):
        content = file_path.read_text(encoding="utf-8")
        frontmatter = get_frontmatter(content)
        source = get_source(frontmatter)
        if source:
            source_map.setdefault(source, []).append(file_path.name)

    lines: list[str] = []
    for source, files in source_map.items():
        if len(files) > 1:
            lines.append(f"Duplicate source: {source}")
            lines.extend(f"  - {file_name}" for file_name in files)

    if lines:
        sys.stdout.write("\n".join(lines) + "\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
