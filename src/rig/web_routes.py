"""Bounded frontend inventory for dashboard live reload."""

from pathlib import Path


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
