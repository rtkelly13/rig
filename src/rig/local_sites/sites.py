"""Host-routed static sites served by the rig web server, with Vercel's static-file behaviour.

`config/local-sites.json` maps a host such as ``design-system.localhost`` to a built output
directory and, optionally, a rules file. A request whose ``Host`` matches is served from that
directory at ``/``; anything else falls through to the rest of `rig web`.

The rules file is a Vercel config (``vercel.json`` itself, or a copy of the keys below). Only the
subset that changes whether a static URL resolves is understood, and anything outside it is
rejected at load time rather than served differently from Vercel:

- ``cleanUrls``: only ``false``. No extension is stripped or added; an extensionless path can
  only resolve to its directory's ``index.html``.
- ``trailingSlash``: only ``false`` (``/x/`` answers 308 to ``/x``) or unset (both forms served).
- ``headers``: each ``source`` is a literal path, optionally ending in the ``(.*)`` wildcard.
- ``redirects``, ``rewrites`` and ``routes`` are refused.
"""

from __future__ import annotations

import mimetypes
import re
import urllib.parse
from collections.abc import Sequence
from dataclasses import dataclass, field
from pathlib import Path
from typing import Annotated

from pydantic import Field, StrictBool, StrictStr

from rig.typed_json import JsonValue, decode, load_json

CONFIG_RELATIVE_PATH = Path("config") / "local-sites.json"

#: Vercel's default for a static file no header rule matches.
DEFAULT_CACHE_CONTROL = "public, max-age=0, must-revalidate"

_SUPPORTED_SOURCE = re.compile(r"^/[\w./-]*(\(\.\*\))?$")

_CONTENT_TYPES = {
    ".html": "text/html; charset=utf-8",
    ".js": "text/javascript; charset=utf-8",
    ".mjs": "text/javascript; charset=utf-8",
    ".css": "text/css; charset=utf-8",
    ".json": "application/json; charset=utf-8",
    ".map": "application/json; charset=utf-8",
    ".txt": "text/plain; charset=utf-8",
    ".svg": "image/svg+xml",
    ".png": "image/png",
    ".jpg": "image/jpeg",
    ".jpeg": "image/jpeg",
    ".gif": "image/gif",
    ".webp": "image/webp",
    ".ico": "image/x-icon",
    ".woff": "font/woff",
    ".woff2": "font/woff2",
}


class SiteConfigError(ValueError):
    """A site entry or rules file that cannot be served faithfully."""


# --- Config files -------------------------------------------------------------------------------


@dataclass(frozen=True, slots=True)
class _SiteEntry:
    name: StrictStr
    host: StrictStr
    root: StrictStr
    rules: StrictStr | None = None


@dataclass(frozen=True, slots=True)
class _SitesFile:
    sites: list[_SiteEntry] = field(default_factory=list[_SiteEntry])


@dataclass(frozen=True, slots=True)
class _HeaderPair:
    key: StrictStr
    value: StrictStr


@dataclass(frozen=True, slots=True)
class _HeaderRuleEntry:
    source: StrictStr
    headers: list[_HeaderPair]


@dataclass(frozen=True, slots=True)
class _RulesFile:
    clean_urls: Annotated[StrictBool | None, Field(alias="cleanUrls")] = None
    trailing_slash: Annotated[StrictBool | None, Field(alias="trailingSlash")] = None
    headers: list[_HeaderRuleEntry] = field(default_factory=list[_HeaderRuleEntry])
    # Present only so they can be refused: rig does not implement them.
    redirects: JsonValue = None
    rewrites: JsonValue = None
    routes: JsonValue = None


# --- Domain -------------------------------------------------------------------------------------


@dataclass(frozen=True, slots=True)
class HeaderRule:
    """Headers added to every path ``pattern`` matches; keys are lower-cased."""

    source: str
    pattern: re.Pattern[str]
    headers: dict[str, str]


@dataclass(frozen=True, slots=True)
class SiteRules:
    """The Vercel static behaviour a site is served with."""

    trailing_slash: bool | None = None
    headers: tuple[HeaderRule, ...] = ()


@dataclass(frozen=True, slots=True)
class StaticSite:
    """One host-routed site: where its files are and where its rules come from."""

    name: str
    host: str
    root: Path
    rules_path: Path | None = None


@dataclass(frozen=True, slots=True)
class Redirect:
    """A 308 to ``location``."""

    location: str


@dataclass(frozen=True, slots=True)
class ServeFile:
    """A file to answer 200 with, and the headers to send alongside it."""

    path: Path
    headers: dict[str, str]


@dataclass(frozen=True, slots=True)
class NotFound:
    """No file answers this path."""


@dataclass(frozen=True, slots=True)
class NotBuilt:
    """The site's root directory does not exist yet."""

    root: Path


type Resolution = Redirect | ServeFile | NotFound | NotBuilt


def source_pattern(source: str) -> re.Pattern[str]:
    """A regex for one ``headers[].source``, or `SiteConfigError` for syntax outside the subset."""
    if not _SUPPORTED_SOURCE.fullmatch(source):
        raise SiteConfigError(
            f"header source {source!r} uses path-to-regexp syntax rig does not implement; "
            "only a literal path, optionally ending in (.*), is supported"
        )
    wildcard = source.endswith("(.*)")
    literal = source.removesuffix("(.*)") if wildcard else source
    return re.compile("^" + re.escape(literal) + (".*" if wildcard else "") + "$")


def parse_rules(raw: object) -> SiteRules:
    """Decode a Vercel config into `SiteRules`, refusing anything it would serve differently."""
    try:
        parsed = decode(_RulesFile, raw)
    except ValueError as exc:
        raise SiteConfigError(f"rules file does not fit the supported Vercel subset: {exc}") from exc
    unsupported = {"redirects": parsed.redirects, "rewrites": parsed.rewrites, "routes": parsed.routes}
    present = [key for key, value in unsupported.items() if value is not None]
    if present:
        raise SiteConfigError(f"rules use {', '.join(present)}, which rig does not implement")
    if parsed.clean_urls:
        raise SiteConfigError("cleanUrls: true is not implemented; only false is supported")
    if parsed.trailing_slash:
        raise SiteConfigError("trailingSlash: true is not implemented; only false or unset is supported")
    rules = tuple(
        HeaderRule(
            source=entry.source,
            pattern=source_pattern(entry.source),
            headers={pair.key.lower(): pair.value for pair in entry.headers},
        )
        for entry in parsed.headers
    )
    return SiteRules(trailing_slash=parsed.trailing_slash, headers=rules)


def load_rules(path: Path | None) -> SiteRules:
    """Read a rules file; no file configured means Vercel's defaults with no extra headers."""
    if path is None:
        return SiteRules()
    try:
        text = path.read_text(encoding="utf-8")
    except OSError as exc:
        raise SiteConfigError(f"cannot read rules file {path}: {exc}") from exc
    try:
        raw = load_json(text)
    except ValueError as exc:
        raise SiteConfigError(f"rules file {path} is not JSON: {exc}") from exc
    return parse_rules(raw)


def default_config_path() -> Path:
    """`config/local-sites.json` in this checkout."""
    return Path(__file__).resolve().parents[3] / CONFIG_RELATIVE_PATH


def load_sites(path: Path | None = None) -> list[StaticSite]:
    """Read the site registry; a missing file means no sites. A malformed one raises `SiteConfigError`."""
    cfg = path or default_config_path()
    if not cfg.is_file():
        return []
    try:
        parsed = decode(_SitesFile, load_json(cfg.read_text(encoding="utf-8")))
    except (OSError, ValueError) as exc:
        raise SiteConfigError(f"{cfg}: {exc}") from exc
    sites: list[StaticSite] = []
    seen: set[str] = set()
    for entry in parsed.sites:
        host = entry.host.lower()
        if host in seen:
            raise SiteConfigError(f"{cfg}: host {host!r} is declared twice")
        seen.add(host)
        sites.append(
            StaticSite(
                name=entry.name,
                host=host,
                root=Path(entry.root).expanduser(),
                rules_path=Path(entry.rules).expanduser() if entry.rules else None,
            )
        )
    return sites


# --- Routing ------------------------------------------------------------------------------------


def host_name(header: str | None) -> str | None:
    """The host part of a ``Host`` header, lower-cased and without its port."""
    if not header:
        return None
    host = header.strip().lower()
    if host.startswith("["):  # IPv6 literal, e.g. [::1]:8080
        return host.split("]", 1)[0] + "]"
    return host.rsplit(":", 1)[0] if ":" in host else host


def site_for_host(sites: Sequence[StaticSite], header: str | None) -> StaticSite | None:
    """The site a request's ``Host`` header names, if any."""
    host = host_name(header)
    if host is None:
        return None
    return next((site for site in sites if site.host == host), None)


def headers_for(rules: SiteRules, pathname: str) -> dict[str, str]:
    """Headers for a 200 at ``pathname``: Vercel's default cache policy, then each matching rule in order."""
    out = {"cache-control": DEFAULT_CACHE_CONTROL}
    for rule in rules.headers:
        if rule.pattern.match(pathname):
            out.update(rule.headers)
    return out


def content_type(path: Path) -> str:
    """The ``Content-Type`` for a served file."""
    known = _CONTENT_TYPES.get(path.suffix.lower())
    return known or mimetypes.guess_type(path.name)[0] or "application/octet-stream"


def _resolve_file(root: Path, pathname: str) -> Path | None:
    target = (root / pathname.lstrip("/")).resolve()
    if not target.is_relative_to(root):
        return None
    if target.is_file():
        return target
    if not target.is_dir():
        return None
    # Resolve the index too: a symlinked index.html must not reach outside the root.
    index = (target / "index.html").resolve()
    return index if index.is_relative_to(root) and index.is_file() else None


def resolve(site: StaticSite, rules: SiteRules, raw_path: str) -> Resolution:
    """What to answer for ``raw_path`` (the request target, query included) on ``site``."""
    root = site.root.resolve()
    if not root.is_dir():
        return NotBuilt(root=site.root)

    parsed = urllib.parse.urlsplit(raw_path)
    pathname = urllib.parse.unquote(parsed.path) or "/"
    if "\x00" in pathname:
        return NotFound()
    query = f"?{parsed.query}" if parsed.query else ""

    if rules.trailing_slash is False and len(pathname) > 1 and pathname.endswith("/"):
        # Built from the decoded path: stripping the raw one would leave an encoded slash (`%2F`) and loop.
        return Redirect(location=urllib.parse.quote(pathname.rstrip("/") or "/") + query)

    file = _resolve_file(root, pathname)
    if file is None:
        return NotFound()
    return ServeFile(path=file, headers=headers_for(rules, pathname))
