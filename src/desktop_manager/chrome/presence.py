# pyright: reportUnknownArgumentType=false, reportUnknownMemberType=false, reportAttributeAccessIssue=false

"""Whether the user is at the keyboard, for runs that must not move the mouse under them.

Windows records the time of the last keyboard or mouse input, from any source.
Synthetic input (the grouping's own clicks) counts too, so `InputWatch` notes
the time after each of its own steps and treats anything later as the user's.
"""

from __future__ import annotations

import ctypes
from ctypes import wintypes

_TICK_WRAP = 2**32


class _LastInputInfo(ctypes.Structure):
    _fields_ = [("cbSize", wintypes.UINT), ("dwTime", wintypes.DWORD)]


def last_input_tick() -> int:
    """`GetTickCount` value at the last input event."""
    info = _LastInputInfo()
    info.cbSize = ctypes.sizeof(_LastInputInfo)
    if not ctypes.windll.user32.GetLastInputInfo(ctypes.byref(info)):
        return _now_tick()
    return int(info.dwTime)


def idle_seconds() -> float:
    return ((_now_tick() - last_input_tick()) % _TICK_WRAP) / 1000


def _now_tick() -> int:
    return int(ctypes.windll.kernel32.GetTickCount()) % _TICK_WRAP


class InputWatch:
    """Notices input that arrives after the caller's own last step."""

    #: Our own events land a moment after the call that sends them returns.
    _GRACE_MS = 300

    def __init__(self) -> None:
        self._mark = _now_tick()

    def mark(self) -> None:
        """Call after each step that sends input of its own."""
        self._mark = _now_tick()

    def user_moved(self) -> bool:
        since_mark = (last_input_tick() - self._mark) % _TICK_WRAP
        return self._GRACE_MS < since_mark < _TICK_WRAP // 2
