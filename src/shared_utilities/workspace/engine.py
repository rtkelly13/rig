"""Core engine for virtual monorepo estate auditing, inspection, and cleanup.

Enforces the architectural invariant (ADR 0017) that nothing exists in the
personal folder (/Users/ryankelly/code/personal/) without the CLI managing it.
"""

from __future__ import annotations

import json
import pathlib
import shutil
import subprocess
from typing import Any, cast

from shared_utilities.workspace.models import (
    EstateItem,
    EstateItemKind,
    ManagedRepoSpec,
    WorkspaceAuditResult,
)

DEFAULT_ESTATE_ROOT = pathlib.Path("/Users/ryankelly/code/personal")
CONFIG_RELATIVE_PATH = pathlib.Path("config") / "managed-projects.json"

# File or directory names recognized as root workspace orchestration assets
KNOWN_SYSTEM_ENTRIES = frozenset(
    {
        ".claude",
        ".DS_Store",
        "personal.code-workspace",
        "AGENTS.md",
        "CLAUDE.md",
        "TODO.md",
    }
)


def estate_root_path(explicit: str | pathlib.Path | None = None) -> pathlib.Path:
    """Returns the code estate root (defaults to personal folder)."""
    if explicit:
        return pathlib.Path(explicit).resolve()
    # Check parent directory of shared-utilities if running in local clone
    repo_root = pathlib.Path(__file__).resolve().parents[3]
    if repo_root.parent.exists() and (repo_root.parent / "shared-utilities").exists():
        return repo_root.parent.resolve()
    return DEFAULT_ESTATE_ROOT


def config_file_path(explicit: str | pathlib.Path | None = None) -> pathlib.Path:
    """Locates managed-projects.json registry file."""
    if explicit:
        return pathlib.Path(explicit).resolve()
    repo_root = pathlib.Path(__file__).resolve().parents[3]
    candidate = repo_root / CONFIG_RELATIVE_PATH
    if candidate.is_file():
        return candidate
    return pathlib.Path.cwd() / CONFIG_RELATIVE_PATH


def load_managed_specs(path: pathlib.Path | None = None) -> list[ManagedRepoSpec]:
    """Loads all managed repository specifications from JSON configuration."""
    cfg = path or config_file_path()
    if not cfg.is_file():
        return []
    try:
        raw = json.loads(cfg.read_text(encoding="utf-8"))
        if not isinstance(raw, dict):
            return []
        raw_dict = cast("dict[str, object]", raw)
        items = raw_dict.get("projects", [])
        if not isinstance(items, list):
            return []
        specs: list[ManagedRepoSpec] = []
        for item in cast("list[object]", items):
            if not isinstance(item, dict):
                continue
            entry = cast("dict[str, Any]", item)
            specs.append(
                ManagedRepoSpec(
                    name=str(entry.get("name", "")),
                    repo=str(entry.get("repo", "")),
                    description=str(entry.get("description", "")),
                    domain=str(entry.get("domain", "")),
                    branch=str(entry.get("branch")) if entry.get("branch") is not None else None,
                    enabled=bool(entry.get("enabled", True)),
                )
            )
        return specs
    except Exception:
        return []


def get_git_remote_url(repo_path: pathlib.Path) -> str | None:
    """Retrieves origin remote URL for a local git clone."""
    try:
        res = subprocess.run(
            ["git", "config", "--get", "remote.origin.url"],
            cwd=repo_path,
            capture_output=True,
            text=True,
            check=True,
        )
        url = res.stdout.strip()
        return url or None
    except Exception:
        return None


def normalize_git_url(url: str | None) -> str | None:
    """Normalizes git URL for comparison (handling git@, https://, ssh://, trailing .git)."""
    if not url:
        return None
    cleaned = url.strip()
    if cleaned.endswith(".git"):
        cleaned = cleaned[:-4]
    if cleaned.startswith("git@"):
        cleaned = cleaned[4:].replace(":", "/", 1)
    elif cleaned.startswith("https://"):
        cleaned = cleaned[8:]
    elif cleaned.startswith("http://"):
        cleaned = cleaned[7:]
    elif cleaned.startswith("ssh://git@"):
        cleaned = cleaned[10:].replace(":", "/", 1)
    return cleaned.lower().strip("/")


def audit_estate(
    root: pathlib.Path | None = None,
    specs: list[ManagedRepoSpec] | None = None,
) -> WorkspaceAuditResult:
    """Audits the estate root directory against declared managed specifications."""
    estate_dir = root or estate_root_path()
    managed_specs = specs if specs is not None else load_managed_specs()
    managed_names = {s.name for s in managed_specs if s.enabled}

    result = WorkspaceAuditResult(estate_root=estate_dir)

    if not estate_dir.exists() or not estate_dir.is_dir():
        return result

    discovered_names: set[str] = set()

    for item in sorted(estate_dir.iterdir(), key=lambda p: p.name.lower()):
        result.total_items += 1
        name = item.name

        # 1. Known workspace orchestration system entries
        if name in KNOWN_SYSTEM_ENTRIES:
            result.known_system_items.append(
                EstateItem(
                    name=name,
                    path=item,
                    kind=EstateItemKind.KNOWN_SYSTEM,
                    is_dir=item.is_dir(),
                    detail="Workspace orchestration file/directory",
                )
            )
            continue

        if item.is_dir():
            git_path = item / ".git"
            if git_path.exists():
                if git_path.is_dir():
                    # It is a standalone git clone
                    remote_url = get_git_remote_url(item)
                    if name in managed_names:
                        spec = next((s for s in managed_specs if s.name == name), None)
                        remote_mismatch = False
                        if spec and spec.repo and remote_url and not spec.repo.startswith("local/"):
                            norm_remote = normalize_git_url(remote_url)
                            norm_spec = normalize_git_url(spec.repo)
                            if norm_remote and norm_spec and norm_remote != norm_spec:
                                remote_mismatch = True

                        if remote_mismatch and spec:
                            result.unmanaged_items.append(
                                EstateItem(
                                    name=name,
                                    path=item,
                                    kind=EstateItemKind.UNMANAGED_REPO,
                                    is_dir=True,
                                    remote_url=remote_url,
                                    detail=f"Remote URL mismatch: local '{remote_url}' != declared '{spec.repo}'",
                                )
                            )
                        else:
                            discovered_names.add(name)
                            result.managed_repos.append(
                                EstateItem(
                                    name=name,
                                    path=item,
                                    kind=EstateItemKind.MANAGED_REPO,
                                    is_dir=True,
                                    remote_url=remote_url,
                                    detail="Registered managed repository",
                                )
                            )
                    else:
                        result.unmanaged_items.append(
                            EstateItem(
                                name=name,
                                path=item,
                                kind=EstateItemKind.UNMANAGED_REPO,
                                is_dir=True,
                                remote_url=remote_url,
                                detail="Git clone not registered in managed-projects.json",
                            )
                        )
                else:
                    # git file -> linked worktree (e.g. Parquet.SourceGenerator-golden)
                    result.linked_worktrees.append(
                        EstateItem(
                            name=name,
                            path=item,
                            kind=EstateItemKind.LINKED_WORKTREE,
                            is_dir=True,
                            detail="Linked git worktree sibling",
                        )
                    )
            else:
                # Directory without .git
                result.unmanaged_items.append(
                    EstateItem(
                        name=name,
                        path=item,
                        kind=EstateItemKind.UNMANAGED_DIR,
                        is_dir=True,
                        detail="Directory not a git repository and unmanaged",
                    )
                )
        else:
            # File that is not in KNOWN_SYSTEM_ENTRIES
            result.unmanaged_items.append(
                EstateItem(
                    name=name,
                    path=item,
                    kind=EstateItemKind.UNMANAGED_FILE,
                    is_dir=False,
                    detail="Orphaned unmanaged file in personal directory root",
                )
            )

    # Check for missing managed repos
    for spec in managed_specs:
        if spec.enabled and spec.name not in discovered_names:
            expected_path = estate_dir / spec.name
            if not expected_path.exists():
                result.missing_managed_repos.append(spec)

    return result


def clean_estate_item(
    item: EstateItem,
    *,
    dry_run: bool = False,
) -> tuple[bool, str]:
    """Purges or removes an unmanaged item from the estate directory."""
    if item.kind in {EstateItemKind.MANAGED_REPO, EstateItemKind.KNOWN_SYSTEM}:
        return False, f"Refused: {item.name} is a managed or system item"

    if dry_run:
        return True, f"[dry-run] Would remove {item.kind.value}: {item.path}"

    try:
        if item.is_dir:
            # For git clones, ensure safety: check if there are unpushed/uncommitted changes
            if item.kind == EstateItemKind.UNMANAGED_REPO:
                res = subprocess.run(
                    ["git", "status", "--porcelain"],
                    cwd=item.path,
                    capture_output=True,
                    text=True,
                )
                if res.stdout.strip():
                    return False, f"Refused to delete dirty unmanaged repo: {item.name}"
            shutil.rmtree(item.path)
        else:
            item.path.unlink()
        return True, f"Removed {item.name}"
    except Exception as exc:
        return False, f"Failed to remove {item.name}: {exc}"


def generate_root_agents_md(specs: list[ManagedRepoSpec]) -> str:
    """Generates the content for the estate root AGENTS.md router according to ADR 0017."""
    lines: list[str] = [
        "# AGENTS.md",
        "",
        "Personal code estate virtual monorepo (`/Users/ryankelly/code/personal`).",
        "",
        "This repository root is a **progressive-disclosure router**. Individual project context, commands,",
        "and coding standards live in each child repository's localized `AGENTS.md`.",
        "",
        "## Estate Governance & Tooling",
        "",
        "- **Tooling & Orchestration Source**: All cross-repo tooling, CLI automation, and workspace management",
        "  reside in `shared-utilities`. Use `uv run workspace <command>` for estate management.",
        "- **Invariants**: Nothing exists in `/Users/ryankelly/code/personal/` without the `workspace` CLI",
        "  managing it.",
        "- **Python Execution**: Always use `uv run` or `uv`. Never run bare `python` or `python3`.",
        "- **Git Conventions**: Linear history with PR squash-and-merge; never commit directly to primary branches.",
        "",
        "## Domain Map & Managed Repositories",
        "",
        "| Repository | Domain | Description | Scope Guide |",
        "|---|---|---|---|",
    ]

    for spec in specs:
        if not spec.enabled:
            continue
        domain = spec.domain or "General"
        desc = spec.description or "-"
        guide = f"[{spec.name}/AGENTS.md](./{spec.name}/AGENTS.md)"
        lines.append(f"| [`{spec.name}`](./{spec.name}) | {domain} | {desc} | {guide} |")

    lines.extend(
        [
            "",
            "## Working Rules for Agents",
            "",
            "1. **Navigate to the target repo**: When tasked with work on an application or library, inspect that",
            "   repo's local `AGENTS.md` and README for its specific tech stack, test runner, and guidelines.",
            "2. **Maintain Estate Cleanliness**: Do not create arbitrary scratch folders or files in the estate root.",
            "   Use `shared-utilities/temp/` or in-repo scratch areas.",
            "3. **Synchronize Changes**: If adding a new repository to the estate, register it in",
            "   `shared-utilities/config/managed-projects.json` and run `uv run workspace sync`.",
            "4. **Brand Asset & Production Cuts Invariant**: For any managed brand asset project, production cuts",
            "   **MUST ALWAYS** be derived strictly from `production-cuts.csv` situated within that project's",
            "   `production-cuts/` folder. All exported production cuts must reside in `production-cuts/` to prevent",
            "   root directory clutter, and any unlisted files are strictly ignored.",
            "5. **Domain Skills Live in the Vault, Not in Context**: Only ~33 *harness* skills (review, TDD,",
            "   debugging, plans, worktrees, writing) are loaded. Guidance for **.NET/EF Core, Redis,",
            "   Elasticsearch, OpenTelemetry, Postgres/MySQL, React, Tailwind, SEO, Vercel and Obsidian** is",
            "   **not** loaded — it lives in the vault's OpenKnowledge library, uninstalled by design. Before",
            "   answering a question in one of those areas from memory, check the library first:",
            "",
            "   ```",
            '   mcp__open-knowledge__skills({ cwd: "/Users/ryankelly/code/personal/obsidian-vault" })',
            '   mcp__open-knowledge__skills({ cwd: "…", name: "efcore-patterns" })',
            "   ```",
            "",
            "   List, then read the one that matches. Do not re-derive guidance a skill already covers, and do",
            "   not re-add a domain skill to `shared-utilities` to make it reachable — see",
            "   `shared-utilities/docs/adr/0019-skills-split-between-harness-baseline-and-vault-library.md`.",
            "",
        ]
    )

    return "\n".join(lines)


def sync_estate_router(
    estate_dir: pathlib.Path,
    specs: list[ManagedRepoSpec],
) -> pathlib.Path:
    """Writes the root AGENTS.md, and removes any CLAUDE.md compatibility symlink.

    Claude Code reads AGENTS.md natively from v2.1.277, so the symlink is no longer
    needed. It is actively harmful to leave one lying around: when both files are
    present the default `claude-md-or-agents-md` mode prefers CLAUDE.md, so a stale
    or diverged copy silently shadows AGENTS.md instead of supplementing it.
    """
    agents_md_path = estate_dir / "AGENTS.md"
    claude_md_path = estate_dir / "CLAUDE.md"

    content = generate_root_agents_md(specs)
    agents_md_path.write_text(content, encoding="utf-8")

    # Only remove a link we would have created; never delete someone's real file.
    if claude_md_path.is_symlink():
        claude_md_path.unlink()

    return agents_md_path


def sync_estate_code_workspace(
    estate_dir: pathlib.Path,
    specs: list[ManagedRepoSpec],
) -> pathlib.Path:
    """Generates and updates personal.code-workspace with all active managed repositories."""
    workspace_file = estate_dir / "personal.code-workspace"
    folders: list[dict[str, str]] = []

    # Preserve present folders in sorted order
    for spec in sorted(specs, key=lambda s: s.name.lower()):
        if not spec.enabled:
            continue
        target_path = estate_dir / spec.name
        if target_path.exists():
            folders.append({"name": spec.name, "path": spec.name})

    existing_settings: dict[str, Any] = {}
    if workspace_file.is_file():
        try:
            raw = json.loads(workspace_file.read_text(encoding="utf-8"))
            if isinstance(raw, dict) and "settings" in raw and isinstance(raw["settings"], dict):
                existing_settings = cast("dict[str, Any]", raw["settings"])
        except Exception:
            pass

    payload = {
        "folders": folders,
        "settings": existing_settings,
    }
    workspace_file.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    return workspace_file
