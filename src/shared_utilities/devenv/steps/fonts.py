"""Nerd Font detection, download, and installation step."""

from __future__ import annotations

import http.client
import io
import shutil
import urllib.request
import zipfile
import zlib
from pathlib import Path

from rich.console import Console

from ..engine.context import StepContext
from ..engine.registry import step

console = Console()

NERD_FONTS = [
    {"name": "JetBrainsMono Nerd Font", "zip_name": "JetBrainsMono.zip"},
    {"name": "CascadiaCode Nerd Font", "zip_name": "CascadiaCode.zip"},
    {"name": "FiraCode Nerd Font", "zip_name": "FiraCode.zip"},
]

NERD_FONT_RELEASE_BASE = "https://github.com/ryanoasis/nerd-fonts/releases/latest/download"


def get_font_dir(ctx: StepContext) -> Path:
    """Return user font directory for the current OS."""
    home = Path.home()
    if ctx.is_windows:
        return home / "AppData" / "Local" / "Microsoft" / "Windows" / "Fonts"
    if ctx.is_macos:
        return home / "Library" / "Fonts"
    return home / ".local" / "share" / "fonts"


def is_nerd_font_installed(ctx: StepContext, font_name: str) -> bool:
    """Check whether font files matching the font family name exist."""
    font_dir = get_font_dir(ctx)
    if not font_dir.exists():
        return False
    clean_name = font_name.replace(" ", "").lower()
    for ext in ("*.ttf", "*.otf"):
        for f in font_dir.glob(ext):
            if clean_name in f.name.replace(" ", "").lower():
                return True
    return False


@step(
    name="Font Installation",
    description="Install developer Nerd Fonts (JetBrainsMono, CascadiaCode, FiraCode)",
    confirm_message="Would you like to install Nerd Fonts?",
    default_confirm=True,
)
def run_fonts_setup(ctx: StepContext) -> None:
    """Download and install Nerd Fonts."""
    font_dir = get_font_dir(ctx)
    font_dir.mkdir(parents=True, exist_ok=True)

    for font in NERD_FONTS:
        if is_nerd_font_installed(ctx, font["name"]):
            console.print(f"[green]✓ Font already present:[/green] {font['name']}")
            continue

        if ctx.dry_run:
            console.print(f"[dim]Dry run: would download and install {font['name']}[/dim]")
            continue

        url = f"{NERD_FONT_RELEASE_BASE}/{font['zip_name']}"
        console.print(f"[cyan]Downloading {font['name']} from {url}...[/cyan]")
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "shared-utilities/devenv"})
            with urllib.request.urlopen(req, timeout=30) as resp:  # nosec B310
                data = resp.read()

            with zipfile.ZipFile(io.BytesIO(data)) as zf:
                for member in zf.namelist():
                    if member.endswith((".ttf", ".otf")) and "Windows Compatible" not in member:
                        target = font_dir / Path(member).name
                        with zf.open(member) as src, target.open("wb") as dst:
                            shutil.copyfileobj(src, dst)

            console.print(f"[green]✓ Installed font:[/green] {font['name']}")
        except (OSError, EOFError, zlib.error, http.client.HTTPException, zipfile.BadZipFile) as e:
            console.print(f"[yellow]! Could not download/install {font['name']}: {e}[/yellow]")
