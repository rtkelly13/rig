"""Load and resolve `config/repo_policies.json`.

Governance rules live in that file, not in Python. A rule expressed as data can
be read, diffed and changed without touching the enforcement code — and the
same file already declares which repos belong to which profile, so keeping the
rules beside it means one place to look.

Resolution is two layers: `defaults` applies to every repo, and a profile may
override any key wholesale. There is no deep merge — a profile that declares
`gitignore_entries` replaces the default list rather than appending to it. Deep
merge reads as convenient until you need to *remove* an inherited entry and
find you cannot.

A repo not listed in any profile still gets `defaults`. That is deliberate:
governance should apply to a new repo before someone remembers to register it.
"""

from __future__ import annotations

import fnmatch
import json
import pathlib
from collections.abc import Sequence
from dataclasses import dataclass, field
from functools import lru_cache
from typing import Any, cast

__all__ = [
    "BranchCleanupRules",
    "EnvironmentPolicy",
    "LanguagePreset",
    "ManageDecision",
    "PagesPolicy",
    "RepoSelectionRules",
    "VercelGatingRules",
    "should_manage_repo",
    "GitignoreEntry",
    "PolicyConfig",
    "config_path",
    "load_policy_config",
]

_CONFIG_RELATIVE = pathlib.Path("config") / "repo_policies.json"


def config_path(explicit: str | pathlib.Path | None = None) -> pathlib.Path:
    """Return the policy config path.

    Prefers *explicit*, then `config/repo_policies.json` relative to the
    working directory, then the copy shipped in this repo — so the CLI works
    from any directory without `--config`.
    """
    if explicit:
        return pathlib.Path(explicit)
    cwd_candidate = pathlib.Path.cwd() / _CONFIG_RELATIVE
    if cwd_candidate.is_file():
        return cwd_candidate
    return pathlib.Path(__file__).parents[3] / _CONFIG_RELATIVE


def _is_gitignore_token_satisfied(token: str, lines: set[str]) -> bool:
    """Checks if a gitignore token is satisfied by existing lines in gitignore."""
    if token in lines:
        return True

    # Slashes and glob permutations (e.g. "bin/" matches "bin", "/bin/", "**/bin", "**/bin/")
    stripped = token.strip("/")
    if stripped:
        candidates = {
            token,
            stripped,
            f"{stripped}/",
            f"/{stripped}",
            f"/{stripped}/",
            f"**/{stripped}",
            f"**/{stripped}/",
            f"*/{stripped}",
            f"*/{stripped}/",
        }
        if any(c in lines for c in candidates):
            return True

    # Synonyms for temp directories:
    if stripped in {"temp", ".temp"}:
        temp_synonyms = {"temp", "temp/", "/temp", "/temp/", ".temp", ".temp/", "/.temp", "/.temp/"}
        if any(t in lines for t in temp_synonyms):
            return True

    # Synonyms for todo tracking:
    if token in {"TODO.md", "todo.md"} and "[Tt][Oo][Dd][Oo].md" in lines:
        return True

    # Synonyms for .NET build outputs:
    if stripped == "bin" and any(t in lines for t in ("[Bb]in", "[Bb]in/", "**/bin", "**/bin/", "/bin/")):
        return True
    if stripped == "obj" and any(t in lines for t in ("[Oo]bj", "[Oo]bj/", "**/obj", "**/obj/", "/obj/")):
        return True

    # Synonyms for OS metadata:
    if token == ".DS_Store" and any(t in lines for t in (".DS_Store", ".DS_Store*", "**/.DS_Store", "*/.DS_Store")):
        return True

    # Synonyms for node_modules:
    if stripped == "node_modules" and any(
        t in lines for t in ("node_modules", "node_modules/", "/node_modules", "/node_modules/", "**/node_modules")
    ):
        return True

    # Synonyms for Python virtual environments:
    return stripped in {"venv", ".venv"} and any(
        t in lines for t in (".venv", ".venv/", "venv", "venv/", "env", "env/", "ENV", "ENV/")
    )


@dataclass(frozen=True)
class GitignoreEntry:
    """One required `.gitignore` rule or rule group.

    ``write`` is what gets appended when the entry is missing; ``satisfied_by``
    is what counts as already present.

    When ``match_mode`` is ``"any"`` (default), having any accepted spelling in
    ``satisfied_by`` marks the entire entry as satisfied.
    When ``match_mode`` is ``"all"``, every line in ``write`` is checked individually;
    only the missing lines are reported and appended.
    """

    name: str
    comment: str
    write: tuple[str, ...]
    satisfied_by: tuple[str, ...]
    match_mode: str = "any"

    def missing_lines(self, gitignore_text: str) -> list[str]:
        """Return the lines from write that are not satisfied by gitignore_text."""
        lines = {line.split("#")[0].strip() for line in gitignore_text.splitlines()}
        lines.discard("")

        if self.match_mode == "all":
            missing: list[str] = []
            for item in self.write:
                if not _is_gitignore_token_satisfied(item, lines):
                    missing.append(item)
            return missing

        # For any-mode, matching any acceptable token satisfies the entire entry
        if any(_is_gitignore_token_satisfied(token, lines) for token in self.satisfied_by):
            return []
        return list(self.write)

    def is_present(self, gitignore_text: str) -> bool:
        """Return True if this entry is considered satisfied by *gitignore_text*."""
        return len(self.missing_lines(gitignore_text)) == 0

    def render_missing(self, missing: Sequence[str]) -> str:
        """Return the block to append when one or more entries are missing."""
        if not missing:
            return ""
        body = "\n".join(missing)
        return f"\n# {self.comment}\n{body}\n"

    def render(self) -> str:
        """Return the block to append when this entry is missing."""
        return self.render_missing(self.write)

    @classmethod
    def from_dict(cls, raw: dict[str, Any]) -> GitignoreEntry:
        write = tuple(str(x) for x in raw.get("write", []))
        return cls(
            name=str(raw.get("name") or (write[0] if write else "entry")),
            comment=str(raw.get("comment") or ""),
            write=write,
            satisfied_by=tuple(str(x) for x in raw.get("satisfied_by", write)),
            match_mode=str(raw.get("match_mode", "any")),
        )


@dataclass(frozen=True)
class LanguagePreset:
    """A configured language profile containing file detection and gitignore rules."""

    id: str
    name: str
    aliases: tuple[str, ...] = ()
    detect_files: tuple[str, ...] = ()
    gitignore_entries: tuple[GitignoreEntry, ...] = ()

    def matches_file(self, filename: str) -> bool:
        """Return True if filename matches any pattern in detect_files."""
        return any(pattern == filename or fnmatch.fnmatch(filename, pattern) for pattern in self.detect_files)

    @classmethod
    def from_dict(cls, preset_id: str, raw: dict[str, Any]) -> LanguagePreset:
        entries_raw = cast("list[dict[str, Any]]", raw.get("gitignore_entries", []))
        return cls(
            id=preset_id,
            name=str(raw.get("name") or preset_id),
            aliases=tuple(str(x).lower() for x in raw.get("aliases", [])),
            detect_files=tuple(str(x) for x in raw.get("detect_files", [])),
            gitignore_entries=tuple(GitignoreEntry.from_dict(item) for item in entries_raw),
        )


@dataclass(frozen=True)
class BranchCleanupRules:
    """Which remote branches may be deleted once their work has landed."""

    enabled: bool = True
    #: Never deleted, whatever their merge state.
    protected: tuple[str, ...] = ("main", "master")
    #: Skip branches that still have an open PR.
    protect_open_pr_heads: bool = True
    #: Skip branches under these prefixes — bots recreate and manage their own.
    protect_prefixes: tuple[str, ...] = ()

    def is_protected(self, branch: str) -> bool:
        """Return True if *branch* must never be deleted by cleanup."""
        if branch in self.protected:
            return True
        return any(branch.startswith(prefix) for prefix in self.protect_prefixes)

    @classmethod
    def from_dict(cls, raw: dict[str, Any]) -> BranchCleanupRules:
        return cls(
            enabled=bool(raw.get("enabled", True)),
            protected=tuple(str(x) for x in raw.get("protected", ("main", "master"))),
            protect_open_pr_heads=bool(raw.get("protect_open_pr_heads", True)),
            protect_prefixes=tuple(str(x) for x in raw.get("protect_prefixes", ())),
        )


@dataclass(frozen=True)
class EnvironmentPolicy:
    """A declared GitHub deployment environment and its approval gate.

    ``reviewers`` are logins that must approve a workflow job referencing the
    environment. GitHub returns 404 for protection-rule endpoints when the
    account plan does not serve them; the sync surfaces that as
    ``unavailable`` rather than pretending the gate exists.
    """

    name: str
    wait_timer: int = 0
    reviewers: tuple[str, ...] = ()

    @classmethod
    def from_dict(cls, name: str, raw: dict[str, Any]) -> EnvironmentPolicy:
        return cls(
            name=name,
            wait_timer=int(raw.get("wait_timer") or 0),
            reviewers=tuple(str(x) for x in raw.get("reviewers", [])),
        )


@dataclass(frozen=True)
class RepoSelectionRules:
    """Whether governance should touch a repo at all.

    A checkout of code you did not write is indistinguishable from your own on
    disk, so an ``--all`` sweep will happily audit, and offer to mutate, a repo
    you merely cloned. Selection is the gate that stops that: opt out of forks
    and of anything you cannot push to, and require an explicit entry in a
    profile to opt one back in.
    """

    manage_forks: bool = False
    require_push_access: bool = True

    @classmethod
    def from_dict(cls, raw: dict[str, Any]) -> RepoSelectionRules:
        return cls(
            manage_forks=bool(raw.get("manage_forks", False)),
            require_push_access=bool(raw.get("require_push_access", True)),
        )


def _str_tuple(raw: Any, fallback: tuple[str, ...]) -> tuple[str, ...]:
    """Coerce a config list of strings, falling back when absent or misshapen."""
    if not isinstance(raw, list):
        return fallback
    return tuple(str(x) for x in cast("list[Any]", raw))


@dataclass(frozen=True)
class AgentsMdRules:
    """Budgets and shape requirements for `AGENTS.md` and the docs tree.

    Only the machine-decidable half of `docs/agent-consistency.md`. The rules
    that need judgement — whether an instruction belongs in the root file,
    whether it is vague, whether two contradict — are reported to an agent
    instead; `docs/agents-md-governance.md` records why.
    """

    max_lines: int = 120
    #: ``symlink`` | ``absent`` | ``any``. A copy drifts from its source, so the
    #: estate default is a symlink or nothing at all.
    claude_md: str = "any"
    require: tuple[str, ...] = ("description", "package_manager", "commands")
    check_paths: bool = True
    report_only: tuple[str, ...] = ("instruction-count", "forcing-language", "section-outlier")

    @classmethod
    def from_dict(cls, raw: dict[str, Any]) -> AgentsMdRules:
        defaults = cls()
        claude_md = str(raw.get("claude_md", defaults.claude_md))
        if claude_md not in ("symlink", "absent", "any"):
            claude_md = defaults.claude_md
        return cls(
            max_lines=int(raw.get("max_lines", defaults.max_lines)),
            claude_md=claude_md,
            require=_str_tuple(raw.get("require"), defaults.require),
            check_paths=bool(raw.get("check_paths", defaults.check_paths)),
            report_only=_str_tuple(raw.get("report_only"), defaults.report_only),
        )


@dataclass(frozen=True)
class VercelGatingRules:
    """Account facts for the Vercel deployment-creation audit.

    The audit itself is driven by the Vercel API, not the config — but the team id
    is an account fact that should be written down in one place rather than
    exported into the environment of whoever remembers it.
    """

    team_id: str = ""
    window_days: int = 3

    @classmethod
    def from_dict(cls, raw: dict[str, Any]) -> VercelGatingRules:
        return cls(
            team_id=str(raw.get("team_id") or ""),
            window_days=int(raw.get("window_days") or 3),
        )


@dataclass(frozen=True)
class PagesPolicy:
    """GitHub Pages configuration policy for a repository."""

    enabled: bool = False
    build_type: str = "workflow"  # "workflow" (GitHub Actions) or "legacy"
    cname: str | None = None
    https_enforced: bool = True

    @classmethod
    def from_dict(cls, raw: dict[str, Any]) -> PagesPolicy:
        return cls(
            enabled=bool(raw.get("enabled", False)),
            build_type=str(raw.get("build_type") or "workflow"),
            cname=str(raw.get("cname")) if raw.get("cname") else None,
            https_enforced=bool(raw.get("https_enforced", True)),
        )


@dataclass(frozen=True)
class GitHubAppAccountPolicy:
    """Policy declaring which repos an installed app should be connected to for a specific account."""

    account: str
    required: bool = False
    repos: tuple[str, ...] = ()
    all_repos: bool = False
    disallow_repos: tuple[str, ...] = ()

    @property
    def exclude_repos(self) -> tuple[str, ...]:
        return self.disallow_repos

    def effective_repos(self, available_repos: Sequence[str] = ()) -> tuple[str, ...]:
        """Calculates expected repositories after subtracting disallow_repos."""
        candidates = list(available_repos) if self.all_repos else list(self.repos)
        excluded = set(self.disallow_repos)
        return tuple(r for r in candidates if r not in excluded)

    @classmethod
    def from_dict(cls, account: str, raw: dict[str, Any]) -> GitHubAppAccountPolicy:
        disallowed: list[Any] = raw.get("disallow_repos") or raw.get("exclude_repos") or []
        return cls(
            account=account,
            required=bool(raw.get("required", False)),
            repos=tuple(str(r) for r in cast("list[Any]", raw.get("repos") or [])),
            all_repos=bool(raw.get("all_repos", False)),
            disallow_repos=tuple(str(r) for r in disallowed),
        )


def _empty_account_policies() -> dict[str, GitHubAppAccountPolicy]:
    return {}


@dataclass(frozen=True)
class GitHubAppPolicy:
    """A declared GitHub App integration and its account enrollments."""

    slug: str
    name: str
    install_url: str = ""
    config_template: str | None = None
    accounts: dict[str, GitHubAppAccountPolicy] = field(default_factory=_empty_account_policies)

    @classmethod
    def from_dict(cls, slug: str, raw: dict[str, Any]) -> GitHubAppPolicy:
        accounts_raw = cast("dict[str, Any]", raw.get("accounts") or {})
        accounts = {
            acc: GitHubAppAccountPolicy.from_dict(acc, cast("dict[str, Any]", acc_data))
            for acc, acc_data in accounts_raw.items()
            if isinstance(acc_data, dict)
        }
        return cls(
            slug=slug,
            name=str(raw.get("name") or slug),
            install_url=str(raw.get("install_url") or f"https://github.com/apps/{slug}/installations/new"),
            config_template=str(raw.get("config_template")) if raw.get("config_template") else None,
            accounts=accounts,
        )


@dataclass(frozen=True)
class ManageDecision:
    """Whether a repo is in scope, and why not when it is not."""

    managed: bool
    reason: str = ""


def should_manage_repo(
    *,
    rules: RepoSelectionRules,
    registered: bool,
    is_fork: bool,
    permission: str,
    push_permissions: frozenset[str] = frozenset({"ADMIN", "MAINTAIN", "WRITE"}),
) -> ManageDecision:
    """Decide whether governance applies. Pure — all facts are supplied.

    An explicit profile entry wins over every other rule: listing a repo is a
    deliberate act, and second-guessing it would make the config a suggestion.
    """
    if registered:
        return ManageDecision(True)
    if is_fork and not rules.manage_forks:
        return ManageDecision(False, "fork (add it to a profile to manage it)")
    if rules.require_push_access and permission.upper() not in push_permissions:
        shown = permission or "unknown"
        return ManageDecision(False, f"no push access ({shown.lower()})")
    return ManageDecision(True)


def _empty_raw() -> dict[str, Any]:
    """Typed factory — bare ``dict`` resolves as ``dict[Unknown, Unknown]``."""
    return {}


@dataclass(frozen=True)
class PolicyConfig:
    """The parsed policy file, with per-repo resolution."""

    raw: dict[str, Any] = field(default_factory=_empty_raw)

    # -- profile lookup ---------------------------------------------------

    def profile_for(self, repo: str) -> str | None:
        """Return the profile name declaring *repo*, or None.

        *repo* may be a bare name or an ``owner/name`` slug; only the last
        segment is matched, since the config lists bare names.
        """
        bare = repo.rsplit("/", 1)[-1]
        for name, profile in self._profiles().items():
            if bare in (profile.get("repos") or []):
                return str(name)
        return None

    def _profiles(self) -> dict[str, dict[str, Any]]:
        """Return the profiles block, typed. The only place it is read raw."""
        raw = self.raw.get("profiles")
        return cast("dict[str, dict[str, Any]]", raw) if isinstance(raw, dict) else {}

    def _repo_overrides(self) -> dict[str, dict[str, Any]]:
        """Return the repo_overrides block, typed."""
        raw = self.raw.get("repo_overrides")
        return cast("dict[str, dict[str, Any]]", raw) if isinstance(raw, dict) else {}

    def _defaults(self) -> dict[str, Any]:
        """Return the defaults block, typed."""
        raw = self.raw.get("defaults")
        return cast("dict[str, Any]", raw) if isinstance(raw, dict) else {}

    def _resolve(self, repo: str, key: str) -> Any:
        """Return *key* for *repo*: repo override if present, else profile value if present, else default."""
        bare = repo.rsplit("/", 1)[-1]
        repo_cfg = self._repo_overrides().get(bare)
        if repo_cfg and key in repo_cfg:
            return repo_cfg[key]
        profile_name = self.profile_for(repo)
        if profile_name:
            profile = self._profiles().get(profile_name) or {}
            if key in profile:
                return profile[key]
        return self._defaults().get(key)

    # -- typed accessors --------------------------------------------------

    def allowed_owners(self, repo: str) -> tuple[str, ...]:
        """Return allowed GitHub owners/orgs for this repo/profile."""
        owners = cast("list[Any] | tuple[Any, ...] | None", self._resolve(repo, "allowed_owners"))
        if isinstance(owners, (list, tuple)):
            return tuple(str(o) for o in owners)
        return ("rtkelly13", "rtkelly-labs")

    def expected_owner(self, repo: str) -> str | None:
        """Return specific expected owner/org if explicitly configured."""
        owner = self._resolve(repo, "expected_owner")
        return str(owner) if owner else None

    def copyright_holder(self, repo: str) -> str:
        """Return expected copyright holder for *repo*, falling back to 'Ryan Kelly'."""
        holder = self._resolve(repo, "copyright_holder")
        return str(holder) if holder else "Ryan Kelly"

    def contact_email(self, repo: str) -> str:
        """Return contact email for *repo*, falling back to 'ryan@ryankelly.dev'."""
        email = self._resolve(repo, "contact_email")
        return str(email) if email else "ryan@ryankelly.dev"

    def license_type(self, repo: str) -> str:
        """Return expected license type for *repo*, falling back to 'MIT'."""
        lic = self._resolve(repo, "license")
        if isinstance(lic, dict):
            lic_dict = cast("dict[str, Any]", lic)
            val = lic_dict.get("type")
            return str(val) if val else "MIT"
        if isinstance(lic, str):
            return lic
        return "MIT"

    def repos_for_org(self, org: str) -> tuple[str, ...]:
        """Return repository names explicitly registered under *org*."""
        org_lower = org.lower()
        repos: list[str] = []
        for _, profile in self._profiles().items():
            expected = profile.get("expected_owner")
            if expected and str(expected).lower() == org_lower:
                profile_repos = cast("list[Any] | None", profile.get("repos"))
                if profile_repos:
                    repos.extend(str(r) for r in profile_repos)
        for repo_name, override in self._repo_overrides().items():
            expected = override.get("expected_owner")
            if expected and str(expected).lower() == org_lower and repo_name not in repos:
                repos.append(repo_name)
        return tuple(repos)

    def is_repo_in_org(self, repo_name: str, org: str) -> bool:
        """Return True if *repo_name* belongs to *org*."""
        org_lower = org.lower()
        bare = repo_name.rsplit("/", 1)[-1]
        if "/" in repo_name:
            owner = repo_name.split("/", 1)[0]
            if owner.lower() == org_lower:
                return True
        expected = self.expected_owner(bare)
        if expected and expected.lower() == org_lower:
            return True
        return bare in self.repos_for_org(org)

    def language_presets(self) -> dict[str, LanguagePreset]:
        """Return available language presets keyed by preset ID."""
        raw = self.raw.get("language_presets")
        if not isinstance(raw, dict):
            return {}
        raw_dict = cast("dict[str, dict[str, Any]]", raw)
        return {str(k): LanguagePreset.from_dict(str(k), v) for k, v in raw_dict.items()}

    def detect_languages(self, repo_path: pathlib.Path) -> tuple[str, ...]:
        """Detect language presets based on files present in the repo root or depth-1 dirs."""
        if not repo_path.is_dir():
            return ()
        presets = self.language_presets()
        if not presets:
            return ()

        try:
            candidates: list[str] = [child.name for child in repo_path.iterdir() if not child.name.startswith(".git")]
            # Also check immediate subdirectories (depth 1) for split full-stack repos (e.g. backend/, frontend/, src/)
            ignore_dirs = (".", "node_modules", "temp", "vendor", "dist", "bin", "obj")
            for child in repo_path.iterdir():
                if child.is_dir() and not child.name.startswith(ignore_dirs):
                    try:
                        for grandchild in child.iterdir():
                            candidates.append(grandchild.name)
                    except OSError:
                        pass
        except OSError:
            return ()

        detected: list[str] = []
        for preset_id, preset in presets.items():
            if any(preset.matches_file(fname) for fname in candidates):
                detected.append(preset_id)
        return tuple(detected)

    def normalize_language(self, lang: str) -> str:
        """Resolve a language alias or name to its canonical preset ID."""
        cleaned = lang.strip().lower()
        presets = self.language_presets()
        if cleaned in presets:
            return cleaned
        for preset_id, preset in presets.items():
            if cleaned == preset.name.lower() or cleaned in preset.aliases:
                return preset_id
        return cleaned

    def resolve_languages(
        self,
        repo: str,
        repo_path: pathlib.Path | None = None,
        explicit_languages: Sequence[str] | None = None,
    ) -> tuple[str, ...]:
        """Resolve languages for a repo: explicit arg > repo policy > auto-detect."""
        if explicit_languages:
            resolved: list[str] = []
            for lang in explicit_languages:
                for part in lang.split(","):
                    norm = self.normalize_language(part)
                    if norm and norm not in resolved:
                        resolved.append(norm)
            return tuple(resolved)

        configured = self._resolve(repo, "languages")
        if isinstance(configured, list) and configured:
            raw_list = cast("list[Any]", configured)
            return tuple(self.normalize_language(str(x)) for x in raw_list)

        if repo_path and repo_path.is_dir():
            return self.detect_languages(repo_path)

        return ()

    def gitignore_entries(
        self,
        repo: str,
        repo_path: pathlib.Path | None = None,
        languages: Sequence[str] | None = None,
    ) -> tuple[GitignoreEntry, ...]:
        """Return the `.gitignore` entries required of *repo*.

        Combines default/profile base entries with language-specific entries
        for resolved languages.
        """
        raw = cast("list[dict[str, Any]]", self._resolve(repo, "gitignore_entries") or [])
        entries = list(GitignoreEntry.from_dict(item) for item in raw)
        seen_names = {e.name for e in entries}

        resolved_langs = self.resolve_languages(repo, repo_path=repo_path, explicit_languages=languages)
        presets = self.language_presets()

        for lang in resolved_langs:
            preset = presets.get(lang)
            if not preset:
                continue
            for entry in preset.gitignore_entries:
                if entry.name not in seen_names:
                    entries.append(entry)
                    seen_names.add(entry.name)

        return tuple(entries)

    def repo_settings(self, repo: str) -> dict[str, bool]:
        """Return the expected GitHub repo settings for *repo*."""
        raw = cast("dict[str, Any]", self._resolve(repo, "repo_settings") or {})
        return {str(k): bool(v) for k, v in raw.items()}

    def branch_cleanup(self, repo: str) -> BranchCleanupRules:
        """Return the branch-cleanup rules for *repo*."""
        raw = cast("dict[str, Any]", self._resolve(repo, "branch_cleanup") or {})
        return BranchCleanupRules.from_dict(raw)

    def repo_selection(self, repo: str) -> RepoSelectionRules:
        """Return the selection rules for *repo*."""
        raw = cast("dict[str, Any]", self._resolve(repo, "repo_selection") or {})
        return RepoSelectionRules.from_dict(raw)

    def environments(self, repo: str) -> dict[str, EnvironmentPolicy]:
        """Return the declared deployment environments for *repo*, keyed by name.

        An empty dict means "declare nothing" — no environment is created and
        none is reported as drift. Environments are opt-in per profile because
        most repos in the estate do not publish.
        """
        raw = cast("dict[str, Any]", self._resolve(repo, "environments") or {})
        return {str(name): EnvironmentPolicy.from_dict(str(name), body or {}) for name, body in raw.items()}

    def is_registered(self, repo: str) -> bool:
        """Return True if *repo* is named in a profile — an explicit opt-in."""
        return self.profile_for(repo) is not None

    def required_checks(self, repo: str) -> tuple[str, ...]:
        """Return the profile's required check names for *repo*."""
        raw = cast("list[Any]", self._resolve(repo, "required_checks") or [])
        return tuple(str(x) for x in raw)

    def agents_md(self, repo: str) -> AgentsMdRules:
        """Return the `AGENTS.md` hygiene rules for *repo*."""
        raw = cast("dict[str, Any]", self._resolve(repo, "agents_md_hygiene") or {})
        return AgentsMdRules.from_dict(raw)

    def vercel_gating(self, repo: str) -> VercelGatingRules:
        """Return the Vercel account facts used by the creation-gate audit."""
        raw = cast("dict[str, Any]", self._resolve(repo, "vercel") or {})
        return VercelGatingRules.from_dict(raw)

    def pages(self, repo: str) -> PagesPolicy:
        """Return the GitHub Pages policy for *repo*."""
        raw = cast("dict[str, Any]", self._resolve(repo, "pages") or {})
        return PagesPolicy.from_dict(raw)

    def has_policy(self, repo: str, policy: str) -> bool:
        """Return True if *repo*'s profile declares *policy* in its policies list."""
        profile_name = self.profile_for(repo)
        if not profile_name:
            return False
        profile = self._profiles().get(profile_name) or {}
        return policy in cast("list[Any]", profile.get("policies") or [])

    def github_apps(self) -> dict[str, GitHubAppPolicy]:
        """Return declared GitHub Apps indexed by slug."""
        raw = self.raw.get("github_apps")
        if not isinstance(raw, dict):
            return {}
        raw_dict = cast("dict[str, Any]", raw)
        return {
            slug: GitHubAppPolicy.from_dict(slug, cast("dict[str, Any]", data))
            for slug, data in raw_dict.items()
            if isinstance(data, dict)
        }

    def apps_for_account(self, account: str) -> tuple[GitHubAppPolicy, ...]:
        """Return GitHub Apps declared for *account* (organization or user)."""
        acc_lower = account.lower()
        result: list[GitHubAppPolicy] = []
        for app in self.github_apps().values():
            for acc in app.accounts:
                if acc.lower() == acc_lower:
                    result.append(app)
                    break
        return tuple(result)

    def apps_for_repo(self, repo: str, account: str) -> tuple[GitHubAppPolicy, ...]:
        """Return GitHub Apps expected to be enabled on *repo* under *account*."""
        bare = repo.rsplit("/", 1)[-1]
        acc_lower = account.lower()
        result: list[GitHubAppPolicy] = []
        for app in self.apps_for_account(account):
            for acc_name, acc_policy in app.accounts.items():
                if acc_name.lower() == acc_lower:
                    if bare in acc_policy.disallow_repos:
                        break
                    if acc_policy.all_repos or bare in acc_policy.repos:
                        result.append(app)
                    break
        return tuple(result)


@lru_cache(maxsize=8)
def _load_cached(path_str: str) -> PolicyConfig:
    path = pathlib.Path(path_str)
    if not path.is_file():
        return PolicyConfig(raw={})
    try:
        parsed = json.loads(path.read_text(encoding="utf-8"))
        return PolicyConfig(raw=cast("dict[str, Any]", parsed) if isinstance(parsed, dict) else {})
    except (OSError, json.JSONDecodeError):
        # A malformed policy file must not take the CLI down; callers fall back
        # to built-in behaviour and the audit surfaces the drift.
        return PolicyConfig(raw={})


def load_policy_config(explicit: str | pathlib.Path | None = None) -> PolicyConfig:
    """Load the policy config, cached per resolved path."""
    return _load_cached(str(config_path(explicit).resolve()))
