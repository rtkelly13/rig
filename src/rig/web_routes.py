"""SPA document routes and the bounded frontend live-reload inventory."""

from __future__ import annotations

from http.server import BaseHTTPRequestHandler
from pathlib import Path


def serve_app(handler: BaseHTTPRequestHandler, path: str, templates: Path) -> bool:
    """Serve the same document for app deep links; leave API/static misses as 404s."""
    if path == "/static/triage.html":
        handler.send_response(302)
        handler.send_header("Location", "/triage/inbox")
        handler.send_header("Content-Length", "0")
        handler.end_headers()
        return True
    if path not in ("", "/", "/index.html", "/estate", "/studio", "/optical", "/triage") and not path.startswith(
        ("/triage/", "/repos/", "/estate/")
    ):
        return False
    document = templates / "index.html"
    if not document.is_file():
        handler.send_error(404, "Application document not found")
        return True
    content = document.read_bytes()
    handler.send_response(200)
    handler.send_header("Content-Type", "text/html; charset=utf-8")
    handler.send_header("Content-Length", str(len(content)))
    handler.send_header("Cache-Control", "no-store")
    handler.end_headers()
    handler.wfile.write(content)
    return True


def frontend_files(templates: Path) -> tuple[Path, ...]:
    """Both the compiled SPA and existing studio files participate in live reload."""
    return tuple(
        templates / name
        for name in (
            "index.html",
            "studio.js",
            "studio.css",
            "design_system/theme.css",
            "design_system/styles.css",
            "gallery.css",
            "app_assets/app.js",
            "app_assets/app.css",
        )
    )
