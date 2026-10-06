from __future__ import annotations

import json
import os
import pathlib
import subprocess
from dataclasses import dataclass
from typing import Any, cast

import yaml

from shared_utilities.repo_governance.policy_config import (
    PolicyConfig,
    load_policy_config,
)


@dataclass(frozen=True)
class AppAuditResult:
    """Audit result for a declared GitHub App installation on an account or organization."""

    app_slug: str
    app_name: str
    account: str
    required: bool
    installed: bool
    installation_id: int | None = None
    install_url: str = ""
    selection: str = "none"  # "all", "selected", "none"
    expected_repos: tuple[str, ...] = ()
    actual_repos: tuple[str, ...] = ()
    missing_repos: tuple[str, ...] = ()
    is_aligned: bool = False
    details: tuple[str, ...] = ()
    instructions: str | None = None


DEFAULT_CODERABBIT_YAML = """# CodeRabbit Configuration (Governed by shared-utilities)
# See https://docs.coderabbit.ai/guides/configure-coderabbit for details

language: "en-US"
tone_instructions: "Be concise, objective, and constructive. Focus on correctness, edge cases, and performance."
early_access: false

reviews:
  profile: "chill"
  request_changes_workflow: false
  high_level_summary: true
  poem: false
  review_status: true
  collapse_walkthrough: false
  auto_review:
    enabled: true
    drafts: false
    base_branches:
      - "main"
      - "master"
  path_filters:
    - "!**/node_modules/**"
    - "!**/dist/**"
    - "!**/build/**"
    - "!**/temp/**"
    - "!**/.temp/**"
    - "!**/*.min.js"
    - "!**/*.min.css"

chat:
  auto_reply: true
"""

DEFAULT_CODERABBIT_SUPPRESSOR_YAML = """# CodeRabbit Suppressor (Governed by shared-utilities)
# Disables automated reviews on non-code knowledge repositories

reviews:
  auto_review:
    enabled: false
"""

DEFAULT_CODECOV_YAML = """# Codecov Configuration (Governed by shared-utilities)
# See https://docs.codecov.com/docs/codecov-yaml for details

coverage:
  precision: 2
  round: down
  range: "70...100"
  status:
    project:
      default:
        target: auto
        threshold: 1%
    patch:
      default:
        target: 80%
        threshold: 5%

comment:
  layout: "header, diff, flags, files"
  behavior: default
  require_changes: false
"""

DEFAULT_QODANA_YAML = """# Qodana Configuration (Governed by shared-utilities)
# See https://www.jetbrains.com/help/qodana/qodana-yaml.html

version: "1.0"
profile:
  name: qodana.recommended
"""

DEFAULT_QODANA_WORKFLOW_DOTNET = """name: Qodana (.NET)

on:
  pull_request:
  push:
    branches: [main]

jobs:
  qodana:
    runs-on: ubuntu-latest
    permissions:
      contents: read
      security-events: write
    steps:
      - uses: actions/checkout@v4
        with:
          fetch-depth: 0

      - name: "Qodana Scan (.NET)"
        uses: JetBrains/qodana-action@v2024.3
        with:
          args: --linter,jetbrains/qodana-cdnet:2024.3

      - name: "Upload SARIF to GitHub Security"
        uses: github/codeql-action/upload-sarif@v3
        if: always()
        with:
          sarif_file: ${{ runner.temp }}/qodana/results/qodana.sarif.json
"""


class GitHubLookupError(RuntimeError):
    """Raised when a GitHub API lookup fails (as opposed to returning no results)."""


def _gh_api_json(args: list[str]) -> Any:
    try:
        res = subprocess.run(["gh", "api", *args], capture_output=True, text=True, check=True)
    except subprocess.CalledProcessError as e:
        raise GitHubLookupError(f"gh api {' '.join(args)} failed: {(e.stderr or '').strip()}") from e
    except OSError as e:
        raise GitHubLookupError(f"gh api {' '.join(args)} could not run: {e}") from e
    try:
        return json.loads(res.stdout)
    except json.JSONDecodeError as e:
        raise GitHubLookupError(f"gh api {' '.join(args)} returned invalid JSON") from e


def _account_login(installation: dict[str, Any]) -> str:
    acct = installation.get("account")
    if isinstance(acct, dict):
        return str(cast("dict[str, Any]", acct).get("login", ""))
    return ""


def fetch_org_installations(org: str) -> list[dict[str, Any]]:
    """Fetches GitHub App installations for *org* (organization or personal account).

    Organizations use ``orgs/{org}/installations``; personal accounts use the
    authenticated user's ``user/installations`` filtered by account login.
    Raises GitHubLookupError on API failure so callers never mistake an error
    for "no installations".
    """
    account = cast("dict[str, Any]", _gh_api_json([f"users/{org}"]))
    is_org = account.get("type") == "Organization"
    if is_org:
        data = _gh_api_json([f"orgs/{org}/installations", "--paginate", "--slurp"])
    else:
        data = _gh_api_json(["user/installations", "--paginate", "--slurp"])
    pages = cast("list[Any]", data if isinstance(data, list) else [data])
    installations: list[dict[str, Any]] = []
    for page in pages:
        items: Any = cast("dict[str, Any]", page).get("installations") if isinstance(page, dict) else None
        if isinstance(items, list):
            installations.extend(cast("list[dict[str, Any]]", items))
    if not is_org:
        installations = [i for i in installations if _account_login(i).lower() == org.lower()]
    return installations


def fetch_installation_repos(installation_id: int) -> list[str]:
    """Fetches repositories accessible by an installation. Raises GitHubLookupError on failure."""
    cmd = [
        "gh",
        "api",
        f"user/installations/{installation_id}/repositories",
        "--paginate",
        "--jq",
        ".repositories[].name",
    ]
    try:
        res = subprocess.run(cmd, capture_output=True, text=True, check=True)
    except subprocess.CalledProcessError as e:
        raise GitHubLookupError(
            f"listing repositories for installation {installation_id} failed: {(e.stderr or '').strip()}"
        ) from e
    except OSError as e:
        raise GitHubLookupError(f"listing repositories for installation {installation_id} could not run: {e}") from e
    return [line.strip() for line in res.stdout.splitlines() if line.strip()]


def get_repo_id(owner: str, repo: str) -> int | None:
    """Fetches numerical repository ID from GitHub API."""
    try:
        res = subprocess.run(
            ["gh", "api", f"repos/{owner}/{repo}", "--jq", ".id"],
            capture_output=True,
            text=True,
            check=True,
        )
        val = res.stdout.strip()
        return int(val) if val.isdigit() else None
    except Exception:
        return None


def add_repo_to_installation(installation_id: int, repo_id: int, dry_run: bool = False) -> tuple[bool, str]:
    """Connects a repository to an existing GitHub App installation."""
    if dry_run:
        return True, f"dry-run: would add repo {repo_id} to installation {installation_id}"
    try:
        subprocess.run(
            ["gh", "api", "-X", "PUT", f"user/installations/{installation_id}/repositories/{repo_id}"],
            capture_output=True,
            text=True,
            check=True,
        )
        return True, f"Successfully connected repo {repo_id} to installation {installation_id}"
    except subprocess.CalledProcessError as e:
        return False, f"Failed to connect repo {repo_id}: {e.stderr.strip()}"


def remove_repo_from_installation(installation_id: int, repo_id: int, dry_run: bool = False) -> tuple[bool, str]:
    """Disconnects a repository from an existing GitHub App installation."""
    if dry_run:
        return True, f"dry-run: would remove repo {repo_id} from installation {installation_id}"
    try:
        subprocess.run(
            ["gh", "api", "-X", "DELETE", f"user/installations/{installation_id}/repositories/{repo_id}"],
            capture_output=True,
            text=True,
            check=True,
        )
        return True, f"Successfully removed repo {repo_id} from installation {installation_id}"
    except subprocess.CalledProcessError as e:
        return False, f"Failed to remove repo {repo_id}: {e.stderr.strip()}"


def _available_repos(account: str, cfg: PolicyConfig, acc_policy: Any) -> tuple[str, ...]:
    """Repositories an ``all_repos`` policy applies to: policy-registered plus GitHub-enumerated."""
    registered = cfg.repos_for_org(account)
    if not acc_policy.all_repos:
        return registered
    from shared_utilities.repo_governance.repo_discovery import discover_org_repos

    names = list(registered)
    for full in discover_org_repos(account):
        owner, _, bare = full.rpartition("/")
        if (not owner or owner.lower() == account.lower()) and bare not in names:
            names.append(bare)
    return tuple(names)


def audit_account_apps(account: str, config: PolicyConfig | None = None) -> list[AppAuditResult]:
    """Audits installed GitHub Apps and repository connections for *account*."""
    cfg = config or load_policy_config()
    declared_apps = cfg.apps_for_account(account)
    if not declared_apps:
        return []

    installed_map: dict[str, dict[str, Any]] = {}
    for inst in fetch_org_installations(account):
        slug = inst.get("app_slug")
        if slug:
            installed_map[str(slug).lower()] = inst

    results: list[AppAuditResult] = []

    for app in declared_apps:
        acc_policy = app.accounts.get(account)
        if not acc_policy:
            continue

        available_repos = _available_repos(account, cfg, acc_policy)
        expected_repos = acc_policy.effective_repos(available_repos)

        slug_lower = app.slug.lower()
        inst = installed_map.get(slug_lower)

        if not inst:
            instructions = (
                f"App '{app.name}' ({app.slug}) is not installed on '{account}'. "
                f"Interactive authorization required: {app.install_url}"
            )
            details = [f"Missing installation on account '{account}'."]
            results.append(
                AppAuditResult(
                    app_slug=app.slug,
                    app_name=app.name,
                    account=account,
                    required=acc_policy.required,
                    installed=False,
                    install_url=app.install_url,
                    selection="none",
                    expected_repos=expected_repos,
                    actual_repos=(),
                    missing_repos=expected_repos,
                    is_aligned=not acc_policy.required,
                    details=tuple(details),
                    instructions=instructions,
                )
            )
            continue

        inst_id = int(inst["id"])
        selection = str(inst.get("repository_selection") or "selected")

        if selection == "all":
            results.append(
                AppAuditResult(
                    app_slug=app.slug,
                    app_name=app.name,
                    account=account,
                    required=acc_policy.required,
                    installed=True,
                    installation_id=inst_id,
                    install_url=app.install_url,
                    selection="all",
                    expected_repos=expected_repos,
                    actual_repos=("all",),
                    missing_repos=(),
                    is_aligned=True,
                    details=(f"App is enabled on all repositories across '{account}'.",),
                )
            )
            continue

        actual_repos = tuple(fetch_installation_repos(inst_id))
        missing_repos = tuple(r for r in expected_repos if r not in actual_repos)

        details_list: list[str] = []
        if missing_repos:
            details_list.append(f"Repositories missing connection: {', '.join(missing_repos)}")
        else:
            details_list.append(f"All {len(expected_repos)} expected repositories are connected.")

        is_aligned = len(missing_repos) == 0

        results.append(
            AppAuditResult(
                app_slug=app.slug,
                app_name=app.name,
                account=account,
                required=acc_policy.required,
                installed=True,
                installation_id=inst_id,
                install_url=app.install_url,
                selection=selection,
                expected_repos=expected_repos,
                actual_repos=actual_repos,
                missing_repos=missing_repos,
                is_aligned=is_aligned,
                details=tuple(details_list),
            )
        )

    return results


def sync_account_app_repos(
    account: str,
    app_slug: str,
    config: PolicyConfig | None = None,
    dry_run: bool = False,
) -> tuple[bool, list[str]]:
    """Synchronizes repository connections for *app_slug* on *account*."""
    cfg = config or load_policy_config()
    app_policy = cfg.github_apps().get(app_slug)
    if not app_policy:
        return False, [f"App '{app_slug}' is not declared in policy configuration."]

    acc_policy = app_policy.accounts.get(account)
    if not acc_policy:
        return False, [f"Account '{account}' has no declared policy for app '{app_slug}'."]

    try:
        installations = fetch_org_installations(account)
    except GitHubLookupError as e:
        return False, [f"Cannot sync repositories: installation lookup failed: {e}"]
    inst = next((i for i in installations if str(i.get("app_slug")).lower() == app_slug.lower()), None)

    if not inst:
        return (
            False,
            [
                f"Cannot sync repositories: App '{app_policy.name}' ({app_slug}) is NOT installed on '{account}'.",
                f"Please install it first: {app_policy.install_url}",
            ],
        )

    inst_id = int(inst["id"])
    if inst.get("repository_selection") == "all":
        return True, [f"App '{app_slug}' has access to all repositories on '{account}' (selection='all')."]

    available_repos = _available_repos(account, cfg, acc_policy)
    expected = acc_policy.effective_repos(available_repos)
    try:
        actual_repos = fetch_installation_repos(inst_id)
    except GitHubLookupError as e:
        return False, [f"Cannot sync repositories: repository lookup failed: {e}"]
    missing = [r for r in expected if r not in actual_repos]
    disallowed_connected = [r for r in actual_repos if r in acc_policy.disallow_repos]

    if not missing and not disallowed_connected:
        return True, [f"All declared repositories are correctly connected to '{app_slug}'."]

    messages: list[str] = []
    success = True

    for repo_name in missing:
        repo_id = get_repo_id(account, repo_name)
        if not repo_id:
            success = False
            messages.append(f"Could not resolve repository ID for {account}/{repo_name}")
            continue

        ok, msg = add_repo_to_installation(inst_id, repo_id, dry_run=dry_run)
        if not ok:
            success = False
        messages.append(f"{repo_name}: {msg}")

    for repo_name in disallowed_connected:
        repo_id = get_repo_id(account, repo_name)
        if not repo_id:
            success = False
            messages.append(f"Could not resolve repository ID for {account}/{repo_name}")
            continue

        ok, msg = remove_repo_from_installation(inst_id, repo_id, dry_run=dry_run)
        if not ok:
            success = False
        messages.append(f"{repo_name} (disallowed): {msg}")

    return success, messages


def inspect_coderabbit_config(repo_path: pathlib.Path) -> dict[str, Any]:
    """Inspects if .coderabbit.yaml is present in the repository root."""
    config_file = repo_path / ".coderabbit.yaml"
    legacy_file = repo_path / ".coderabbit.yml"

    if config_file.exists() or legacy_file.exists():
        found = config_file if config_file.exists() else legacy_file
        return {"status": "CONFIGURED", "is_aligned": True, "file": str(found)}
    return {"status": "MISSING", "is_aligned": False}


def align_coderabbit_config(repo_path: pathlib.Path, dry_run: bool = False) -> tuple[bool, str]:
    """Writes canonical .coderabbit.yaml in repository root if absent."""
    config_file = repo_path / ".coderabbit.yaml"
    legacy_file = repo_path / ".coderabbit.yml"

    if config_file.exists() or legacy_file.exists():
        return False, "already configured"

    if not dry_run:
        config_file.write_text(DEFAULT_CODERABBIT_YAML, encoding="utf-8")
        return True, f"created {config_file.name}"

    return True, f"dry-run: would create {config_file.name}"


def inspect_codecov_config(repo_path: pathlib.Path) -> dict[str, Any]:
    """Inspects if codecov.yml or .codecov.yml is present in the repository root."""
    config_file = repo_path / "codecov.yml"
    dot_file = repo_path / ".codecov.yml"
    dot_github_file = repo_path / ".github" / "codecov.yml"

    for candidate in (config_file, dot_file, dot_github_file):
        if candidate.exists():
            return {"status": "CONFIGURED", "is_aligned": True, "file": str(candidate)}
    return {"status": "MISSING", "is_aligned": False}


def align_codecov_config(repo_path: pathlib.Path, dry_run: bool = False) -> tuple[bool, str]:
    """Writes canonical codecov.yml in repository root if absent."""
    res = inspect_codecov_config(repo_path)
    if res["is_aligned"]:
        return False, "already configured"

    config_file = repo_path / "codecov.yml"
    if not dry_run:
        config_file.write_text(DEFAULT_CODECOV_YAML, encoding="utf-8")
        return True, f"created {config_file.name}"

    return True, f"dry-run: would create {config_file.name}"


_DOTNET_MARKER_NAMES = frozenset({"Directory.Build.props", "global.json"})
_DOTNET_MARKER_SUFFIXES = (".sln", ".slnx", ".csproj", ".fsproj")
_DOTNET_PRUNE_DIRS = frozenset({"node_modules", "temp", "dist", "build", "coverage", "vendor", "bin", "obj"})


def is_dotnet_repo(repo_path: pathlib.Path) -> bool:
    """Checks if repository contains .NET solution/SDK/project markers at any depth.

    Hidden directories and build/vendor trees are pruned during traversal.
    """
    for _root, dirs, files in os.walk(repo_path):
        dirs[:] = [d for d in dirs if not d.startswith(".") and d not in _DOTNET_PRUNE_DIRS]
        for name in files:
            if name in _DOTNET_MARKER_NAMES or name.endswith(_DOTNET_MARKER_SUFFIXES):
                return True
    return False


def generate_deepsource_config(repo_path: pathlib.Path) -> str:
    """Generates canonical .deepsource.toml tailored to detected repo languages."""
    has_python = False
    has_js_ts = False
    has_csharp = is_dotnet_repo(repo_path)

    try:
        for p in repo_path.iterdir():
            name = p.name
            if name in ("pyproject.toml", "requirements.txt", "Pipfile", "setup.py") or name.endswith(".py"):
                has_python = True
            elif name in ("package.json", "tsconfig.json") or name.endswith((".ts", ".tsx", ".js", ".jsx")):
                has_js_ts = True
            elif p.is_dir() and not name.startswith((".", "node_modules", "temp", "vendor", "dist", "bin", "obj")):
                try:
                    for sub in p.iterdir():
                        sname = sub.name
                        if sname.endswith(".py") or sname in ("pyproject.toml", "requirements.txt"):
                            has_python = True
                        elif sname.endswith((".ts", ".tsx", ".js", ".jsx")) or sname in (
                            "package.json",
                            "tsconfig.json",
                        ):
                            has_js_ts = True
                except OSError:
                    pass
    except OSError:
        pass

    analyzers: list[str] = []
    if has_python:
        analyzers.append(
            '[[analyzers]]\nname = "python"\nenabled = true\n\n[analyzers.meta]\nruntime_version = "3.x.x"'
        )
    if has_js_ts:
        analyzers.append(
            '[[analyzers]]\nname = "javascript"\nenabled = true\n\n[analyzers.meta]\nenvironment = ["nodejs"]'
        )
    if has_csharp:
        analyzers.append('[[analyzers]]\nname = "csharp"\nenabled = true')

    # Secrets analyzer is universal and supported across all repos
    analyzers.append('[[analyzers]]\nname = "secrets"\nenabled = true')

    analyzers_block = "\n\n".join(analyzers)
    return f"""# DeepSource Configuration (Governed by shared-utilities)
# See https://docs.deepsource.com for configuration syntax

version = 1

exclude_patterns = [
  "**/node_modules/**",
  "**/dist/**",
  "**/build/**",
  "**/temp/**",
  "**/.temp/**",
  "**/.venv/**",
  "**/bin/**",
  "**/obj/**",
]

test_patterns = [
  "**/tests/**",
  "**/test_*.py",
  "**/*.test.ts",
  "**/*.test.tsx",
  "**/*.spec.ts",
  "**/*.spec.tsx",
  "**/*Tests.cs",
]

{analyzers_block}
"""


def inspect_deepsource_config(repo_path: pathlib.Path) -> dict[str, Any]:
    """Inspects if .deepsource.toml is present in the repository root."""
    config_file = repo_path / ".deepsource.toml"
    if config_file.exists():
        return {"status": "CONFIGURED", "is_aligned": True, "file": str(config_file)}
    return {"status": "MISSING", "is_aligned": False}


def align_deepsource_config(repo_path: pathlib.Path, dry_run: bool = False) -> tuple[bool, str]:
    """Writes canonical .deepsource.toml in repository root if absent."""
    res = inspect_deepsource_config(repo_path)
    if res["is_aligned"]:
        return False, "already configured"

    config_file = repo_path / ".deepsource.toml"
    content = generate_deepsource_config(repo_path)
    if not dry_run:
        config_file.write_text(content, encoding="utf-8")
        return True, f"created {config_file.name}"

    return True, f"dry-run: would create {config_file.name}"


def inspect_qodana_config(repo_path: pathlib.Path) -> dict[str, Any]:
    """Inspects if qodana.yaml is present in the repository root."""
    config_file = repo_path / "qodana.yaml"
    yml_file = repo_path / "qodana.yml"
    workflow_file = repo_path / ".github" / "workflows" / "qodana.yml"

    is_dotnet = is_dotnet_repo(repo_path)
    if config_file.exists() or yml_file.exists():
        found = config_file if config_file.exists() else yml_file
        return {
            "status": "CONFIGURED",
            "is_aligned": workflow_file.exists() or not is_dotnet,
            "file": str(found),
            "workflow_present": workflow_file.exists(),
            "applicable": is_dotnet,
        }
    return {
        "status": "APPLICABLE" if is_dotnet else "OPTIONAL",
        "is_aligned": not is_dotnet,  # Considered missing only if .NET repo
        "applicable": is_dotnet,
    }


def align_qodana_config(repo_path: pathlib.Path, dry_run: bool = False) -> tuple[bool, str]:
    """Writes canonical qodana.yaml and .github/workflows/qodana.yml if .NET repo."""
    if not is_dotnet_repo(repo_path):
        return False, "not a .NET repository (skipped)"

    config_file = repo_path / "qodana.yaml"
    workflow_file = repo_path / ".github" / "workflows" / "qodana.yml"

    created: list[str] = []
    if not config_file.exists() and not (repo_path / "qodana.yml").exists():
        if not dry_run:
            config_file.write_text(DEFAULT_QODANA_YAML, encoding="utf-8")
        created.append("qodana.yaml")

    if not workflow_file.exists():
        if not dry_run:
            workflow_file.parent.mkdir(parents=True, exist_ok=True)
            workflow_file.write_text(DEFAULT_QODANA_WORKFLOW_DOTNET, encoding="utf-8")
        created.append(".github/workflows/qodana.yml")

    if not created:
        return False, "already configured"

    action = "would create" if dry_run else "created"
    return True, f"{action} {', '.join(created)}"


def inspect_review_configs(repo_path: pathlib.Path) -> dict[str, dict[str, Any]]:
    """Inspects all standard code review tool configurations in repository root."""
    return {
        "coderabbit": inspect_coderabbit_config(repo_path),
        "codecov": inspect_codecov_config(repo_path),
        "deepsource": inspect_deepsource_config(repo_path),
        "qodana": inspect_qodana_config(repo_path),
    }


def is_repo_disallowed(repo_name: str, org: str, app_slug: str, config: PolicyConfig | None = None) -> bool:
    """Checks if repo_name is in disallow_repos for the given provider/app on org."""
    cfg = config or load_policy_config()
    app = cfg.github_apps().get(app_slug)
    if not app:
        return False
    acc_policy = app.accounts.get(org)
    if not acc_policy:
        return False
    bare = repo_name.rsplit("/", 1)[-1]
    return bare in acc_policy.disallow_repos


def _coderabbit_auto_review_disabled(config_file: pathlib.Path) -> bool:
    """True only if the YAML sets reviews.auto_review.enabled to exactly false."""
    try:
        data = yaml.safe_load(config_file.read_text(encoding="utf-8"))
    except (OSError, yaml.YAMLError):
        return False
    root = cast("dict[str, Any]", data) if isinstance(data, dict) else {}
    reviews = cast("dict[str, Any]", root.get("reviews")) if isinstance(root.get("reviews"), dict) else {}
    auto = cast("dict[str, Any]", reviews.get("auto_review")) if isinstance(reviews.get("auto_review"), dict) else {}
    return auto.get("enabled") is False


def align_review_configs(
    repo_path: pathlib.Path,
    org: str = "rtkelly-labs",
    dry_run: bool = False,
    config: PolicyConfig | None = None,
) -> list[tuple[str, bool, str]]:
    """Aligns all standard code review tool configurations in repository root."""
    cfg = config or load_policy_config()
    repo_name = repo_path.name
    results: list[tuple[str, bool, str]] = []

    # CodeRabbit: deploy suppressor if disallowed to prevent unwanted reviews if granted all-repos
    if is_repo_disallowed(repo_name, org, "coderabbitai", cfg):
        label = "CodeRabbit (.coderabbit.yaml)"
        existing = [f for f in (repo_path / ".coderabbit.yaml", repo_path / ".coderabbit.yml") if f.exists()]
        if not existing:
            if not dry_run:
                (repo_path / ".coderabbit.yaml").write_text(DEFAULT_CODERABBIT_SUPPRESSOR_YAML, encoding="utf-8")
            results.append((label, True, "disallowed by policy: configured suppressor (auto_review: false)"))
        elif _coderabbit_auto_review_disabled(existing[0]):
            results.append((label, False, "disallowed by policy: suppressor already present"))
        else:
            # Never overwrite an existing config silently; surface the conflict for a human.
            results.append(
                (
                    label,
                    False,
                    f"CONFLICT: disallowed by policy but {existing[0].name} does not set "
                    "reviews.auto_review.enabled: false; left unchanged",
                )
            )
    else:
        changed, msg = align_coderabbit_config(repo_path, dry_run=dry_run)
        results.append(("CodeRabbit (.coderabbit.yaml)", changed, msg))

    # Codecov
    if is_repo_disallowed(repo_name, org, "codecov", cfg):
        results.append(("Codecov (codecov.yml)", False, "disallowed by policy: skipped"))
    else:
        changed, msg = align_codecov_config(repo_path, dry_run=dry_run)
        results.append(("Codecov (codecov.yml)", changed, msg))

    # DeepSource
    if is_repo_disallowed(repo_name, org, "deepsource-io", cfg):
        results.append(("DeepSource (.deepsource.toml)", False, "disallowed by policy: skipped"))
    else:
        changed, msg = align_deepsource_config(repo_path, dry_run=dry_run)
        results.append(("DeepSource (.deepsource.toml)", changed, msg))

    # Qodana (.NET specific, or disallowed)
    if is_repo_disallowed(repo_name, org, "qodana", cfg):
        results.append(("Qodana (qodana.yaml & workflow)", False, "disallowed by policy: skipped"))
    else:
        changed, msg = align_qodana_config(repo_path, dry_run=dry_run)
        results.append(("Qodana (qodana.yaml & workflow)", changed, msg))

    return results
