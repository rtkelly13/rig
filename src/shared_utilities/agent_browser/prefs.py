"""Stored agent-browser preferences — persisted to ``~/.agent-browser-prefs.json``.

Analogous to ``common.agent_prefs`` in the workspace/playbook repo. Keeps the
launcher dependency-light (no Rich/Typer) so it imports and starts quickly.

Two named profiles are defined for agent-browser-only sessions — both are
dedicated Chrome user-data directories, completely separate from the developer's
daily Chrome:

- **dev** (``~/.agent-browser-profiles/dev``) — for development automation:
  localhost servers, personal projects, GitHub, self-hosted tooling. The default
  profile used by ``agent-browser setup`` and the bare ``agent-browser run``.

- **personal** (``~/.agent-browser-profiles/personal``) — for personal services
  and accounts that are unrelated to development work (banking, shopping, etc.).
  Opt in per-invocation with ``AGENT_BROWSER_PROFILE=<personal-dir>`` or by
  switching the stored default with ``agent-browser config profile personal``.

Both dirs are owned exclusively by agent-browser — never locked, safe to drive
while your regular browser is open. Sign into the relevant services in each once;
the session persists.
"""

from __future__ import annotations

import json
from dataclasses import dataclass
from pathlib import Path

from pydantic import StrictBool, StrictStr

from shared_utilities.typed_json import JsonObject, JsonValue, Lenient, decode, load_json, try_decode

_PREFS_FILE: Path = Path.home() / ".agent-browser-prefs.json"

# ---------------------------------------------------------------------------
# Named profile directories — agent-browser-owned, separate from daily Chrome
# ---------------------------------------------------------------------------

#: For development automation: localhost, personal projects, GitHub, tooling.
DEV_PROFILE_DIR: Path = Path.home() / ".agent-browser-profiles" / "dev"

#: For personal services unrelated to development (banking, shopping, etc.).
PERSONAL_PROFILE_DIR: Path = Path.home() / ".agent-browser-profiles" / "personal"

# Canonical name → directory mapping (drives ``agent-browser config profile <name>``).
NAMED_PROFILES: dict[str, Path] = {
    "dev": DEV_PROFILE_DIR,
    "personal": PERSONAL_PROFILE_DIR,
}

# Default profile used when no override is stored.
DEFAULT_PROFILE_DIR: Path = DEV_PROFILE_DIR


# ---------------------------------------------------------------------------
# Persistence helpers
# ---------------------------------------------------------------------------


def _load() -> JsonObject:
    """Load prefs from disk; return an empty dict if missing or corrupt."""
    try:
        return try_decode(dict[str, JsonValue], load_json(_PREFS_FILE.read_text(encoding="utf-8"))) or {}
    except (FileNotFoundError, json.JSONDecodeError):
        return {}


@dataclass(slots=True, frozen=True)
class _Prefs:
    """The preferences this module reads; a wrong-typed value reads as unset."""

    profile: Lenient[StrictStr] = None
    headed: Lenient[StrictBool] = None


def _load_prefs() -> _Prefs:
    return decode(_Prefs, _load())


def _save(data: JsonObject) -> None:
    _PREFS_FILE.write_text(json.dumps(data, indent=2), encoding="utf-8")


# ---------------------------------------------------------------------------
# Profile
# ---------------------------------------------------------------------------


def get_profile_dir() -> Path | None:
    """Return the stored profile directory override, or ``None`` if unset."""
    raw = _load_prefs().profile
    return Path(raw) if raw is not None else None


def set_profile_dir(path: Path) -> None:
    """Persist the preferred profile directory (absolute path)."""
    data = _load()
    data["profile"] = str(path)
    _save(data)


def set_named_profile(name: str) -> Path:
    """Persist a named profile (``'dev'`` or ``'personal'``) and return its path.

    Raises ``ValueError`` for unknown names.
    """
    if name not in NAMED_PROFILES:
        known = ", ".join(f"'{k}'" for k in NAMED_PROFILES)
        raise ValueError(f"Unknown profile name {name!r}. Known: {known}")
    path = NAMED_PROFILES[name]
    set_profile_dir(path)
    return path


def effective_profile_dir() -> Path:
    """Return the stored profile dir, falling back to :data:`DEFAULT_PROFILE_DIR`."""
    return get_profile_dir() or DEFAULT_PROFILE_DIR


# ---------------------------------------------------------------------------
# Headed flag
# ---------------------------------------------------------------------------


def get_headed() -> bool | None:
    """Return the stored ``headed`` preference, or ``None`` if unset."""
    return _load_prefs().headed


def set_headed(headed: bool) -> None:
    """Persist the ``headed`` preference."""
    data = _load()
    data["headed"] = headed
    _save(data)


def effective_headed() -> bool:
    """Return the stored headed preference, defaulting to ``True``."""
    val = get_headed()
    return val if val is not None else True


# ---------------------------------------------------------------------------
# Default args
# ---------------------------------------------------------------------------


def build_default_args() -> list[str]:
    """Build the default CLI flags from stored preferences.

    These are prepended to every ``agent-browser`` invocation so the bare
    ``agent-browser run open <url>`` uses the stored profile automatically,
    matching the workspace env-var provisioning approach.
    """
    args: list[str] = ["--profile", str(effective_profile_dir())]
    if effective_headed():
        args.append("--headed")
    return args
