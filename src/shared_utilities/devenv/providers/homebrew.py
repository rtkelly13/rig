"""Homebrew package manager provider for macOS and Linux."""

from __future__ import annotations

import shutil

from rich.console import Console

from .base import PackageManager, run_command

console = Console()


class HomebrewManager(PackageManager):
    """Manages packages via Homebrew (brew)."""

    def name(self) -> str:
        return "brew"

    def is_available(self) -> bool:
        return shutil.which("brew") is not None

    def is_installed(self, package_id: str) -> bool:
        if not self.is_available():
            return False
        res = run_command(["brew", "list", package_id])
        return res.returncode == 0

    def install(self, package_id: str, silent: bool = True) -> bool:
        if not self.is_available():
            return False
        cmd = ["brew", "install", package_id]
        if not silent:
            console.print(f"[cyan]Running: {' '.join(cmd)}[/cyan]")
        res = run_command(cmd, capture_output=silent)
        return res.returncode == 0

    def update(self, package_id: str, silent: bool = True) -> bool:
        if not self.is_available():
            return False
        cmd = ["brew", "upgrade", package_id]
        if not silent:
            console.print(f"[cyan]Running: {' '.join(cmd)}[/cyan]")
        res = run_command(cmd, capture_output=silent)
        return res.returncode == 0

    def update_all(self, silent: bool = True) -> bool:
        if not self.is_available():
            return False
        cmd = ["brew", "upgrade"]
        if not silent:
            console.print(f"[cyan]Running: {' '.join(cmd)}[/cyan]")
        res = run_command(cmd, capture_output=silent)
        return res.returncode == 0
