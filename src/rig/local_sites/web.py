"""The `rig web` route that serves registered static sites by `Host` header.

Unlike the `/api/ops/<feature>/` routes, this one claims requests by host rather than path: a request whose `Host`
names a site in `config/local-sites.json` is answered here whatever its path, and everything else passes. Mount it
first, so a path-claiming route never answers on a site's host.

- `GET`/`HEAD` any path: the site's file, a 308, a 404, or 503 while the site is unbuilt.
- Any other method: 405 with `Allow: GET, HEAD`.
"""

from __future__ import annotations

import logging
import shutil
from dataclasses import dataclass
from http.server import BaseHTTPRequestHandler

from rig.local_sites.sites import (
    NotBuilt,
    NotFound,
    Redirect,
    ServeFile,
    SiteConfigError,
    StaticSite,
    content_type,
    load_rules,
    load_sites,
    resolve,
    site_for_host,
)
from rig.web_routes import Request

logger = logging.getLogger(__name__)


def send_text(
    handler: BaseHTTPRequestHandler, status: int, body: str, extra_headers: dict[str, str] | None = None
) -> None:
    """A plain-text response; the body is left out for HEAD."""
    payload = body.encode("utf-8")
    handler.send_response(status)
    handler.send_header("Content-Type", "text/plain; charset=utf-8")
    handler.send_header("Content-Length", str(len(payload)))
    for key, value in (extra_headers or {}).items():
        handler.send_header(key, value)
    handler.end_headers()
    if handler.command != "HEAD":
        _ = handler.wfile.write(payload)


def serve_site(handler: BaseHTTPRequestHandler, site: StaticSite) -> None:
    """Answer a GET or HEAD on ``site``. Rules are re-read per request, so a rebuild needs no restart."""
    try:
        rules = load_rules(site.rules_path)
    except SiteConfigError as exc:
        logger.error("Site %s has unusable rules: %s", site.name, exc)
        send_text(handler, 500, f"500: site {site.name!r} has unusable rules.\n{exc}\n")
        return
    match resolve(site, rules, handler.path):
        case NotBuilt(root=root):
            send_text(
                handler,
                503,
                f"503: site {site.name!r} is not built.\n{root} does not exist.\n"
                "Build it (for the design system: `pnpm build:deploy`) and reload.\n",
                {"Cache-Control": "no-store", "Retry-After": "30"},
            )
        case Redirect(location=location):
            send_text(handler, 308, "", {"Location": location})
        case NotFound():
            send_text(handler, 404, "404: Not found\n")
        case ServeFile(path=file, headers=headers):
            handler.send_response(200)
            handler.send_header("Content-Type", content_type(file))
            handler.send_header("Content-Length", str(file.stat().st_size))
            for key, value in headers.items():
                handler.send_header(key, value)
            handler.end_headers()
            if handler.command != "HEAD":
                with file.open("rb") as stream:
                    shutil.copyfileobj(stream, handler.wfile)


@dataclass(frozen=True, slots=True)
class LocalSitesRoute:
    """Serve each registered site at the root of its own host."""

    sites: tuple[StaticSite, ...]

    def __call__(self, handler: BaseHTTPRequestHandler, request: Request, /) -> bool:
        host = handler.headers.get("Host")
        site = site_for_host(self.sites, host if isinstance(host, str) else None)
        if site is None:
            return False
        if request.method in ("GET", "HEAD"):
            serve_site(handler, site)
        else:
            send_text(handler, 405, "405: Method not allowed\n", {"Allow": "GET, HEAD"})
        return True


def make_route() -> LocalSitesRoute:
    """The route over `config/local-sites.json`; a broken registry serves no sites rather than stopping `rig web`."""
    try:
        sites = load_sites()
    except SiteConfigError:
        logger.error("Ignoring local static sites", exc_info=True)
        sites = []
    return LocalSitesRoute(sites=tuple(sites))
