"""Pick this platform's Chrome driver and virtual-desktop calls.

On macOS the driver is `drivers.macos.ChromeMac`, and Spaces are not
addressable, so the desktop calls report none and the run loops skip their
desktop handling. Every other platform takes the Windows path. Each backend is
imported lazily, so it is only loaded where it is used.
"""

from __future__ import annotations

import sys

from desktop_manager.chrome.driver import ChromeDriver


def get_driver() -> ChromeDriver:
    """A new driver for this platform; construct one per command."""
    if sys.platform == "darwin":
        from desktop_manager.chrome.drivers.macos import ChromeMac

        return ChromeMac()
    from desktop_manager.chrome.uia import ChromeUia

    return ChromeUia()


def current_desktop() -> int | None:
    if sys.platform == "darwin":
        return None
    from desktop_manager.win32.desktops import get_current_desktop_number

    return get_current_desktop_number()


def window_desktop(hwnd: int) -> int | None:
    if sys.platform == "darwin":
        return None
    from desktop_manager.win32.desktops import get_window_desktop_number

    return get_window_desktop_number(hwnd)


def go_to_desktop(number: int) -> None:
    if sys.platform == "darwin":
        return
    from desktop_manager.win32.desktops import go_to_desktop_number

    go_to_desktop_number(number)


def move_window_to_desktop(hwnd: int, number: int) -> None:
    if sys.platform == "darwin":
        return
    from desktop_manager.win32.desktops import move_window_to_desktop_number

    move_window_to_desktop_number(hwnd, number)


def window_exists(hwnd: int) -> bool:
    if sys.platform == "darwin":
        return False
    import win32gui

    return bool(win32gui.IsWindow(hwnd))
