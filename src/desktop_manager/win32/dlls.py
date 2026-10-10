"""Typed handles to Windows system DLLs.

``ctypes.windll`` only exists in typeshed on Windows, so code reaching it directly is
unanalysable when the checker runs on Linux. ``system_dll`` returns the same handle as
a ``ctypes.CDLL`` (``WinDLL``'s base, declared on every platform) and raises
``OSError`` elsewhere, so callers type-check everywhere and fail the same way off
Windows that a missing DLL would.
"""

from __future__ import annotations

import ctypes
import functools
import sys


@functools.cache
def system_dll(name: str) -> ctypes.CDLL:
    """The stdcall handle for ``name`` (e.g. ``"user32"``), loaded once per process."""
    if sys.platform == "win32":
        return ctypes.WinDLL(name)
    raise OSError(f"{name}.dll is only available on Windows")
