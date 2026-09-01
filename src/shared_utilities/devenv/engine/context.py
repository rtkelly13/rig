"""Step execution context and platform detection."""

from __future__ import annotations

import platform
from dataclasses import dataclass, field
from enum import StrEnum


class Platform(StrEnum):
    """Supported operating systems."""

    WINDOWS = "Windows"
    MACOS = "macOS"
    LINUX = "Linux"
    UNKNOWN = "Unknown"


def get_current_platform() -> Platform:
    """Detect current operating system."""
    system = platform.system()
    if system == "Windows":
        return Platform.WINDOWS
    if system == "Darwin":
        return Platform.MACOS
    if system == "Linux":
        return Platform.LINUX
    return Platform.UNKNOWN


@dataclass
class StepContext:
    """Runtime context passed to each setup step."""

    platform: Platform = field(default_factory=get_current_platform)
    mode: str = "full"  # "full", "express", "agent"
    dry_run: bool = False
    use_silent_mode: bool = True
    verbose: bool = False
    selected_roles: list[str] = field(default_factory=list[str])

    @property
    def is_windows(self) -> bool:
        return self.platform == Platform.WINDOWS

    @property
    def is_macos(self) -> bool:
        return self.platform == Platform.MACOS

    @property
    def is_linux(self) -> bool:
        return self.platform == Platform.LINUX
