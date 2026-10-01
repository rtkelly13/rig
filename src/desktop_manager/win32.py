# pyright: reportUnknownArgumentType=false, reportUnknownMemberType=false, reportUnknownVariableType=false, reportUnnecessaryCast=false, reportMissingTypeStubs=false, reportMissingImports=false, reportAttributeAccessIssue=false, reportUnknownLambdaType=false

from __future__ import annotations

import ctypes
import os
import sys
import time
from collections.abc import Callable, Sequence
from pathlib import Path
from typing import Any, cast

from desktop_manager.models import (
    IGNORED_PROCESS_NAMES,
    IGNORED_WINDOW_TITLES,
    DisplayArea,
    LaunchEntry,
    LiveWindow,
    PlacementSpec,
    Rect,
    WindowHandleCollector,
    WindowSnapshot,
)
from desktop_manager.placement import (
    infer_placement_for_window,
    placement_rect_for,
    rect_similarity,
)
from shared_utilities import tracing

_SCOPE = "desktop_manager.win32"

_VIRTUAL_DESKTOP_EVENT_CALLBACK: Callable[[str], None] | None = None


def set_virtual_desktop_event_callback(callback: Callable[[str], None] | None) -> None:
    global _VIRTUAL_DESKTOP_EVENT_CALLBACK  # noqa: PLW0603 — module-level callback registry
    _VIRTUAL_DESKTOP_EVENT_CALLBACK = callback  # pyright: ignore[reportConstantRedefinition]


def clear_virtual_desktop_event_callback() -> None:
    set_virtual_desktop_event_callback(None)


def _emit_virtual_desktop_event(message: str) -> None:
    callback = _VIRTUAL_DESKTOP_EVENT_CALLBACK
    if callback is None:
        return
    callback(message)


def _record_virtual_desktop_change(before: int | None, after: int | None, *, reason: str) -> None:
    if before == after:
        return
    before_label = "?" if before is None else str(before)
    after_label = "?" if after is None else str(after)
    _emit_virtual_desktop_event(f"Virtual desktop changed: {before_label} -> {after_label} ({reason})")


def _send_virtual_desktop_hotkey(direction: str, *, settle_seconds: float, reason: str) -> None:
    before = get_current_desktop_number()
    send_hotkey(direction)
    if settle_seconds > 0:
        time.sleep(settle_seconds)
    after = get_current_desktop_number()
    _record_virtual_desktop_change(before, after, reason=reason)


def ensure_windows() -> None:
    if sys.platform != "win32":
        raise RuntimeError("Windows virtual desktop automation is only available on Windows.")


def window_bounds(hwnd: int) -> Rect | None:
    ensure_windows()
    import win32gui

    try:
        raw_rect = cast(tuple[int, int, int, int], win32gui.GetWindowRect(hwnd))
    except Exception:
        return None
    left, top, right, bottom = raw_rect
    return Rect(left=left, top=top, width=right - left, height=bottom - top)


def window_title(hwnd: int) -> str | None:
    ensure_windows()
    import win32gui

    try:
        return cast(str, win32gui.GetWindowText(hwnd)).strip()
    except Exception:
        return None


def extended_frame_bounds(hwnd: int) -> Rect | None:
    ensure_windows()
    try:
        import ctypes.wintypes

        dwmwa_extended_frame_bounds = 9
        rect = ctypes.wintypes.RECT()
        result = ctypes.windll.dwmapi.DwmGetWindowAttribute(
            hwnd,
            dwmwa_extended_frame_bounds,
            ctypes.byref(rect),
            ctypes.sizeof(rect),
        )
        if result != 0:
            return None
        return Rect(left=rect.left, top=rect.top, width=rect.right - rect.left, height=rect.bottom - rect.top)
    except Exception:
        return None


def adjust_rect_for_window_frame(hwnd: int, target_rect: Rect) -> Rect:
    frame_rect = extended_frame_bounds(hwnd)
    window_rect = window_bounds(hwnd)
    if frame_rect is None or window_rect is None:
        return target_rect

    left_adjust = frame_rect.left - window_rect.left
    top_adjust = frame_rect.top - window_rect.top
    right_adjust = window_rect.right - frame_rect.right
    bottom_adjust = window_rect.bottom - frame_rect.bottom
    return Rect(
        left=target_rect.left - left_adjust,
        top=target_rect.top - top_adjust,
        width=target_rect.width + left_adjust + right_adjust,
        height=target_rect.height + top_adjust + bottom_adjust,
    )


def move_window(hwnd: int, rect: Rect) -> None:
    ensure_windows()
    import win32con
    import win32gui

    adjusted_rect = adjust_rect_for_window_frame(hwnd, rect)
    win32gui.ShowWindow(hwnd, win32con.SW_RESTORE)
    win32gui.MoveWindow(hwnd, adjusted_rect.left, adjusted_rect.top, adjusted_rect.width, adjusted_rect.height, True)
    set_window_pos = cast(Callable[..., Any], win32gui.SetWindowPos)
    set_window_pos(
        hwnd,
        win32con.HWND_TOPMOST,
        0,
        0,
        0,
        0,
        win32con.SWP_NOMOVE | win32con.SWP_NOSIZE | win32con.SWP_NOACTIVATE,
    )
    set_window_pos(
        hwnd,
        win32con.HWND_NOTOPMOST,
        0,
        0,
        0,
        0,
        win32con.SWP_NOMOVE | win32con.SWP_NOSIZE | win32con.SWP_NOACTIVATE,
    )


def raise_window_to_front(hwnd: int) -> None:
    """Bring a window to the top of the z-order without stealing keyboard focus.

    Placement happens early in a long restore; orphan windows (login prompts, auth
    popups) can pop up afterwards and cover the tiled layout. Re-raising placed
    windows as the final action on a desktop keeps them visible above those orphans.
    """
    ensure_windows()
    import win32con
    import win32gui

    set_window_pos = cast(Callable[..., Any], win32gui.SetWindowPos)
    try:
        win32gui.ShowWindow(hwnd, win32con.SW_SHOWNA)
        set_window_pos(
            hwnd,
            win32con.HWND_TOP,
            0,
            0,
            0,
            0,
            win32con.SWP_NOMOVE | win32con.SWP_NOSIZE | win32con.SWP_NOACTIVATE,
        )
    except Exception:
        return


def switch_leftmost(steps: int) -> None:
    for _ in range(max(1, steps)):
        _send_virtual_desktop_hotkey("left", settle_seconds=0.08, reason="switch_leftmost")


def move_right(steps: int) -> None:
    for _ in range(max(1, steps)):
        _send_virtual_desktop_hotkey("right", settle_seconds=0.08, reason="move_right")


def send_hotkey(direction: str) -> None:
    ensure_windows()
    import win32api
    import win32con

    combos = {
        "left": [win32con.VK_LCONTROL, win32con.VK_LWIN, win32con.VK_LEFT],
        "right": [win32con.VK_LCONTROL, win32con.VK_LWIN, win32con.VK_RIGHT],
        "create": [win32con.VK_LCONTROL, win32con.VK_LWIN, 0x44],
    }
    keys = combos[direction]
    keybd_event = cast(Callable[[int, int, int, int], None], win32api.keybd_event)
    for key in keys:
        keybd_event(cast(int, key), 0, 0, 0)
    for key in reversed(keys):
        keybd_event(cast(int, key), 0, win32con.KEYEVENTF_KEYUP, 0)


def ensure_desktop_count(target_count: int, switch_delay_seconds: float) -> None:
    with tracing.span("win32.ensure_desktop_count", scope=_SCOPE, **{"desktop.target_count": target_count}) as s:
        current_count = get_virtual_desktop_count()
        s.set(**{"desktop.current_count": current_count, "desktop.created": max(0, target_count - current_count)})
        if current_count >= target_count:
            return

        switch_leftmost(current_count + 2)
        time.sleep(switch_delay_seconds)
        for _ in range(target_count - current_count):
            _send_virtual_desktop_hotkey("create", settle_seconds=switch_delay_seconds, reason="ensure_desktop_count")


def get_virtual_desktop_count() -> int:
    ensure_windows()
    import winreg

    registry_paths = [
        r"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops",
    ]
    for registry_path in registry_paths:
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, registry_path) as key:
                value, _ = winreg.QueryValueEx(key, "VirtualDesktopIDs")
        except FileNotFoundError:
            continue

        if isinstance(value, bytes) and value:
            return max(1, len(value) // 16)

    return 1


def get_current_desktop_number() -> int | None:
    ensure_windows()
    try:
        import pyvda  # pyright: ignore[reportMissingImports]

        return cast(int, pyvda.VirtualDesktop.current().number)
    except Exception:
        return None


def go_to_desktop_number(desktop_index: int) -> None:
    ensure_windows()
    import pyvda  # pyright: ignore[reportMissingImports]

    with tracing.span("win32.go_to_desktop", scope=_SCOPE, **{"desktop.target": desktop_index}) as s:
        before = get_current_desktop_number()
        pyvda.VirtualDesktop(number=desktop_index).go()
        after = get_current_desktop_number()
        s.set(**{"desktop.before": before or 0, "desktop.after": after or 0})
    _record_virtual_desktop_change(before, after, reason=f"go_to_desktop_number target={desktop_index}")


def rename_desktop(desktop_index: int, name: str) -> bool:
    """Set the Windows name of the virtual desktop at ``desktop_index`` (1-based).

    Windows periodically drops user-assigned virtual-desktop names (e.g. across
    some updates and desktop add/remove churn), so restore re-applies the plan's
    names on every run. Returns True if the desktop already had the target name
    or was successfully renamed, False if the rename could not be applied — a
    rename failure must never abort a restore.
    """
    with tracing.span(
        "win32.rename_desktop", scope=_SCOPE, **{"desktop.index": desktop_index, "desktop.name": name}
    ) as s:
        try:
            ensure_windows()
            import pyvda  # pyright: ignore[reportMissingImports]

            desktop = pyvda.VirtualDesktop(number=desktop_index)
            previous = str(desktop.name or "")
            s.set(**{"desktop.previous_name": previous})
            if previous == name:
                s.set(**{"desktop.changed": False})
                return True
            desktop.rename(name)
            renamed = pyvda.VirtualDesktop(number=desktop_index).name == name
            s.set(**{"desktop.changed": renamed})
            return renamed
        except Exception as err:
            s.set(**{"desktop.rename_error": f"{type(err).__name__}: {err}"})
            return False


def retire_surplus_desktops(keep_count: int, retired_names: Sequence[str]) -> list[str]:
    """Remove virtual desktops past ``keep_count`` whose name is in ``retired_names``.

    ``ensure_desktop_count`` only ever adds desktops, so a desktop whose feature is
    switched off would otherwise linger after the plan stops managing it. Only
    desktops beyond the planned count *and* named after a switched-off plan desktop
    are removed; any other surplus desktop is the user's own and is left alone.
    Windows moves a removed desktop's windows onto the fallback (the last kept
    desktop), so nothing is closed. Returns the names removed; never raises.
    """
    with tracing.span(
        "win32.retire_surplus_desktops",
        scope=_SCOPE,
        **{"desktop.keep_count": keep_count, "desktop.retire_candidates": list(retired_names)},
    ) as s:
        removed = _retire_surplus_desktops(keep_count, retired_names)
        s.set(**{"desktop.retired": removed})
        return removed


def _retire_surplus_desktops(keep_count: int, retired_names: Sequence[str]) -> list[str]:
    wanted = {name.casefold() for name in retired_names if name}
    if not wanted or keep_count < 1:
        return []
    removed: list[str] = []
    try:
        ensure_windows()
        import pyvda  # pyright: ignore[reportMissingImports]

        desktops = list(pyvda.get_virtual_desktops())
        fallback = pyvda.VirtualDesktop(number=min(keep_count, len(desktops)))
        # Highest number first so removing one does not renumber the rest still to check.
        for desktop in sorted(desktops, key=lambda item: item.number, reverse=True):
            if desktop.number <= keep_count:
                break
            name = str(desktop.name or "")
            if name.casefold() in wanted:
                desktop.remove(fallback=fallback)
                removed.append(name)
    except Exception:
        return removed
    return removed


def _anchor_to_desktop_via_hotkeys(desktop_index: int, *, settle_seconds: float) -> int | None:
    switch_leftmost(desktop_index + 2)
    anchored_desktop = get_current_desktop_number()
    if anchored_desktop != 1 and desktop_index > 1:
        anchored_desktop = 1
    if desktop_index > 1:
        move_right(desktop_index - 1)
    if settle_seconds > 0:
        time.sleep(settle_seconds)
    return get_current_desktop_number()


def ensure_current_desktop_number(desktop_index: int, *, settle_seconds: float = 0.0, max_attempts: int = 3) -> bool:
    with tracing.span("win32.ensure_current_desktop", scope=_SCOPE, **{"desktop.target": desktop_index}) as s:
        confirmed = _ensure_current_desktop_number(
            desktop_index, settle_seconds=settle_seconds, max_attempts=max_attempts
        )
        s.set(**{"desktop.confirmed": confirmed})
        return confirmed


def _ensure_current_desktop_number(desktop_index: int, *, settle_seconds: float, max_attempts: int) -> bool:
    ensure_windows()
    for _ in range(max(1, max_attempts)):
        current_desktop = get_current_desktop_number()
        if current_desktop == desktop_index:
            return True
        try:
            go_to_desktop_number(desktop_index)
        except Exception:
            break
        if settle_seconds > 0:
            time.sleep(settle_seconds)
        current_desktop = get_current_desktop_number()
        if current_desktop == desktop_index:
            return True

    current_desktop = get_current_desktop_number()
    if current_desktop == desktop_index:
        return True

    if current_desktop is None:
        final_desktop = _anchor_to_desktop_via_hotkeys(desktop_index, settle_seconds=settle_seconds)
        return final_desktop == desktop_index
    elif current_desktop > desktop_index:
        for _ in range(current_desktop - desktop_index):
            _send_virtual_desktop_hotkey("left", settle_seconds=0.08, reason="ensure_current_desktop_number")
    else:
        for _ in range(desktop_index - current_desktop):
            _send_virtual_desktop_hotkey("right", settle_seconds=0.08, reason="ensure_current_desktop_number")

    if settle_seconds > 0:
        time.sleep(settle_seconds)
    final_desktop = get_current_desktop_number()
    if final_desktop == desktop_index:
        return True

    final_desktop = _anchor_to_desktop_via_hotkeys(desktop_index, settle_seconds=settle_seconds)
    return final_desktop == desktop_index


def get_window_desktop_number(hwnd: int) -> int | None:
    ensure_windows()
    try:
        import pyvda  # pyright: ignore[reportMissingImports]

        desktop = pyvda.AppView(hwnd=hwnd).desktop
        return cast(int, desktop.number)
    except Exception:
        return None


def move_window_to_desktop_number(hwnd: int, desktop_index: int) -> None:
    ensure_windows()
    import pyvda  # pyright: ignore[reportMissingImports]

    pyvda.AppView(hwnd=hwnd).move(pyvda.VirtualDesktop(number=desktop_index))


def is_window_on_current_desktop(hwnd: int) -> bool:
    ensure_windows()
    try:
        import pyvda  # pyright: ignore[reportMissingImports]

        return cast(bool, pyvda.AppView(hwnd=hwnd).is_on_current_desktop())
    except Exception:
        return True


def current_window_handles_to_preserve() -> set[int]:
    ensure_windows()
    import win32gui

    handles: set[int] = set()
    foreground = _top_level_window_handle(cast(int, win32gui.GetForegroundWindow()))
    if foreground:
        handles.add(foreground)

    console = _top_level_window_handle(cast(int, ctypes.windll.kernel32.GetConsoleWindow()))
    if console:
        handles.add(console)
    return handles


def _top_level_window_handle(hwnd: int) -> int:
    if not hwnd:
        return 0
    ensure_windows()
    import win32gui

    root_owner = cast(int, win32gui.GetAncestor(hwnd, 3))  # GA_ROOTOWNER
    if root_owner:
        return root_owner
    root = cast(int, win32gui.GetAncestor(hwnd, 2))  # GA_ROOT
    if root:
        return root
    return hwnd


def close_current_desktop_windows(*, preserved_hwnds: set[int] | None = None) -> int:
    handles = list_current_desktop_window_handles(preserved_hwnds=preserved_hwnds)
    for hwnd in handles:
        request_close_window(hwnd)
    return len(handles)


def request_close_window(hwnd: int) -> None:
    ensure_windows()
    import win32con
    import win32gui

    win32gui.PostMessage(hwnd, win32con.WM_CLOSE, 0, 0)


def monitor_display_areas() -> list[DisplayArea]:
    ensure_windows()
    import win32api

    monitors = win32api.EnumDisplayMonitors()
    areas: list[DisplayArea] = []
    for monitor in monitors:
        handle = monitor[0]
        get_monitor_info = cast(Callable[[Any], dict[str, Any]], win32api.GetMonitorInfo)
        info = get_monitor_info(handle)
        raw_work = cast(tuple[int, int, int, int], info["Work"])
        left, top, right, bottom = raw_work
        areas.append(
            DisplayArea(
                screen_number=0,
                bounds=Rect(left=left, top=top, width=right - left, height=bottom - top),
            )
        )
    areas.sort(key=lambda area: (area.bounds.left, area.bounds.top))
    for index, area in enumerate(areas, start=1):
        area.screen_number = index
    return areas


def monitor_work_areas() -> list[Rect]:
    return [area.bounds for area in monitor_display_areas()]


def monitor_work_area_by_slot(slot: str) -> Rect:
    areas = monitor_work_areas()
    if not areas:
        raise RuntimeError("No monitor work areas detected")

    if slot == "left":
        return areas[0]
    if slot == "right":
        return areas[-1]
    if slot == "center":
        return areas[len(areas) // 2]
    raise ValueError(f"Unknown monitor slot: {slot}")


def monitor_work_area_by_number(screen_number: int) -> Rect:
    areas = monitor_work_areas()
    if screen_number < 1 or screen_number > len(areas):
        raise ValueError(f"Screen number out of range: {screen_number}")
    return areas[screen_number - 1]


def primary_monitor_work_area() -> Rect:
    ensure_windows()
    import win32api
    import win32con

    monitor = win32api.MonitorFromPoint((0, 0), win32con.MONITOR_DEFAULTTOPRIMARY)
    monitor_info = win32api.GetMonitorInfo(monitor)
    left, top, right, bottom = cast(tuple[int, int, int, int], monitor_info["Work"])
    return Rect(left=left, top=top, width=right - left, height=bottom - top)


def screen_number_for_window(hwnd: int) -> int | None:
    ensure_windows()
    bounds = window_bounds(hwnd)
    if bounds is None:
        return None

    for screen in monitor_display_areas():
        if (
            screen.bounds.left <= bounds.center_x < screen.bounds.right
            and screen.bounds.top <= bounds.center_y < screen.bounds.bottom
        ):
            return screen.screen_number
    return None


def list_current_desktop_windows() -> list[WindowSnapshot]:
    ensure_windows()
    import win32con
    import win32gui
    import win32process

    current_pid = os.getpid()
    snapshots: list[WindowSnapshot] = []

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if not is_window_on_current_desktop(hwnd):
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True

        title = win32gui.GetWindowText(hwnd).strip()
        if not title or title in IGNORED_WINDOW_TITLES:
            return True

        get_window_long = cast(Callable[[int, int], int], win32gui.GetWindowLong)
        ex_style = get_window_long(hwnd, win32con.GWL_EXSTYLE)
        if ex_style & win32con.WS_EX_TOOLWINDOW:
            return True

        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if pid in {0, current_pid}:
            return True

        process_name, exe_path = get_process_details(pid)
        if process_name and process_name.lower() in IGNORED_PROCESS_NAMES:
            return True

        inferred_placement = infer_placement_for_window(hwnd)
        bounds = window_bounds(hwnd)
        snapshots.append(
            WindowSnapshot(
                title=title,
                pid=pid,
                process_name=process_name,
                exe_path=exe_path,
                class_name=win32gui.GetClassName(hwnd),
                screen_number=inferred_placement.screen
                if inferred_placement is not None
                else screen_number_for_window(hwnd),
                inferred_placement=inferred_placement,
                bounds=bounds,
            )
        )
        return True

    win32gui.EnumWindows(callback, 0)
    snapshots.sort(key=lambda snapshot: (snapshot.process_name or "", snapshot.title.lower()))
    return snapshots


def list_current_desktop_window_handles(*, preserved_hwnds: set[int] | None = None) -> list[int]:
    ensure_windows()
    import win32con
    import win32gui
    import win32process

    current_pid = os.getpid()
    handles: list[int] = []
    preserved = preserved_hwnds or set()

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if hwnd in preserved:
            return True
        if not is_window_on_current_desktop(hwnd):
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True

        title = win32gui.GetWindowText(hwnd).strip()
        if not title or title in IGNORED_WINDOW_TITLES:
            return True

        get_window_long = cast(Callable[[int, int], int], win32gui.GetWindowLong)
        ex_style = get_window_long(hwnd, win32con.GWL_EXSTYLE)
        if ex_style & win32con.WS_EX_TOOLWINDOW:
            return True

        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if pid in {0, current_pid}:
            return True

        process_name, _exe_path = get_process_details(pid)
        if process_name and process_name.lower() in IGNORED_PROCESS_NAMES:
            return True

        handles.append(hwnd)
        return True

    win32gui.EnumWindows(callback, 0)
    return handles


def inventory_reusable_windows(*, excluded_hwnds: set[int] | None = None) -> list[LiveWindow]:
    ensure_windows()
    import win32con
    import win32gui
    import win32process

    current_pid = os.getpid()
    excluded = excluded_hwnds or set()
    windows: list[LiveWindow] = []

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if hwnd in excluded:
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True

        title = win32gui.GetWindowText(hwnd).strip()
        if not title or title in IGNORED_WINDOW_TITLES:
            return True

        get_window_long = cast(Callable[[int, int], int], win32gui.GetWindowLong)
        ex_style = get_window_long(hwnd, win32con.GWL_EXSTYLE)
        if ex_style & win32con.WS_EX_TOOLWINDOW:
            return True

        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if pid in {0, current_pid}:
            return True

        process_name, exe_path = get_process_details(pid)
        if process_name and process_name.lower() in IGNORED_PROCESS_NAMES:
            return True

        inferred_placement = infer_placement_for_window(hwnd)
        bounds = window_bounds(hwnd)

        windows.append(
            LiveWindow(
                hwnd=hwnd,
                title=title,
                pid=pid,
                process_name=process_name,
                exe_path=exe_path,
                class_name=win32gui.GetClassName(hwnd),
                desktop_number=get_window_desktop_number(hwnd),
                screen_number=inferred_placement.screen
                if inferred_placement is not None
                else screen_number_for_window(hwnd),
                inferred_placement=inferred_placement,
                bounds=bounds,
            )
        )
        return True

    win32gui.EnumWindows(callback, 0)
    windows.sort(key=lambda window: ((window.process_name or "").lower(), window.title.lower(), window.hwnd))
    return windows


def get_process_details(pid: int) -> tuple[str | None, str | None]:
    ensure_windows()
    import win32api
    import win32con
    import win32process

    access = win32con.PROCESS_QUERY_INFORMATION | win32con.PROCESS_VM_READ
    try:
        handle = win32api.OpenProcess(access, False, pid)
    except Exception:
        try:
            handle = win32api.OpenProcess(win32con.PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
        except Exception:
            return None, None

    try:
        get_module_filename = cast(Callable[[int, int], str], win32process.GetModuleFileNameEx)
        exe_path = get_module_filename(handle, 0)
        process_name = Path(exe_path).name if exe_path else None
        return process_name, exe_path or None
    except Exception:
        return None, None
    finally:
        win32api.CloseHandle(handle)


def collect_matching_windows(target: str, *, exact: bool = False, current_desktop_only: bool = True) -> list[int]:
    ensure_windows()
    import win32gui

    collector = WindowHandleCollector()

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if current_desktop_only and not is_window_on_current_desktop(hwnd):
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True
        window_title = win32gui.GetWindowText(hwnd).strip()
        normalized = window_title.casefold()
        if window_title and ((exact and normalized == target) or (not exact and target in normalized)):
            collector.add(hwnd)
        return True

    win32gui.EnumWindows(callback, 0)
    return collector.handles


def process_ids_for_process_name(target_process_name: str, *, current_desktop_only: bool = False) -> set[int]:
    """Return the PIDs of every visible window whose owning process matches the name."""
    ensure_windows()
    import win32gui
    import win32process

    pids: set[int] = set()

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if current_desktop_only and not is_window_on_current_desktop(hwnd):
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True
        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if pid == 0:
            return True
        process_name, _ = get_process_details(pid)
        if process_name and process_name.casefold() == target_process_name:
            pids.add(pid)
        return True

    win32gui.EnumWindows(callback, 0)
    return pids


def running_process_names() -> set[str]:
    """Casefolded image names of every queryable process, windowed or not.

    ``process_ids_for_process_name`` only sees processes that already own a
    visible window, so it cannot answer "is this app starting up?". Cold-boot
    launches routinely have a live process for tens of seconds before the first
    window paints, and that distinction decides whether waiting longer is
    worthwhile or whether the launch genuinely failed.
    """
    ensure_windows()
    import win32process

    names: set[str] = set()
    try:
        pids = cast(Callable[[], list[int]], win32process.EnumProcesses)()
    except Exception:
        return names
    for pid in pids:
        if pid == 0:
            continue
        process_name, _ = get_process_details(pid)
        if process_name:
            names.add(process_name.casefold())
    return names


def is_process_running(process_name: str) -> bool:
    """True when a process with this image name exists, with or without a window."""
    return process_name.casefold() in running_process_names()


def terminate_process_id(pid: int, *, exit_code: int = 1) -> bool:
    """Forcefully terminate a process by PID. Returns True if the kill was issued."""
    ensure_windows()
    import win32api
    import win32con

    try:
        handle = win32api.OpenProcess(win32con.PROCESS_TERMINATE, False, pid)
    except Exception:
        return False
    try:
        win32api.TerminateProcess(handle, exit_code)
        return True
    except Exception:
        return False
    finally:
        win32api.CloseHandle(handle)


def wait_for_process_exit(pid: int, timeout_seconds: float = 5.0) -> bool:
    """Wait for a process to exit. Returns True once it has (or if it cannot be opened)."""
    ensure_windows()
    import win32api
    import win32con
    import win32event

    try:
        handle = win32api.OpenProcess(win32con.SYNCHRONIZE, False, pid)
    except Exception:
        return True
    try:
        result = win32event.WaitForSingleObject(handle, int(max(timeout_seconds, 0.0) * 1000))
        return result == win32event.WAIT_OBJECT_0
    except Exception:
        return False
    finally:
        win32api.CloseHandle(handle)


def collect_windows_matching_process(target_process_name: str, *, current_desktop_only: bool = True) -> list[int]:
    ensure_windows()
    import win32gui
    import win32process

    collector = WindowHandleCollector()

    def callback(hwnd: int, lparam: int) -> bool:
        del lparam
        if current_desktop_only and not is_window_on_current_desktop(hwnd):
            return True
        if not win32gui.IsWindowVisible(hwnd):
            return True
        _, pid = win32process.GetWindowThreadProcessId(hwnd)
        if pid == 0:
            return True
        process_name, _ = get_process_details(pid)
        if process_name and process_name.casefold() == target_process_name:
            collector.add(hwnd)
        return True

    win32gui.EnumWindows(callback, 0)
    return collector.handles


def window_titles_for_process(target_process_name: str, *, current_desktop_only: bool = False) -> dict[int, str]:
    """hwnd -> window title for every visible window owned by this process.

    ``collect_windows_matching_process`` compares against an already-casefolded
    name, so callers must normalize; doing it here keeps that trap out of the
    caller and returning ``{}`` for "Code.exe" instead of "code.exe".
    """
    ensure_windows()
    import win32gui

    titles: dict[int, str] = {}
    for hwnd in collect_windows_matching_process(
        target_process_name.casefold(), current_desktop_only=current_desktop_only
    ):
        try:
            titles[hwnd] = win32gui.GetWindowText(hwnd)
        except Exception:
            continue
    return titles


def choose_best_window_handle(
    handles: list[int], placement: PlacementSpec | None, *, target_desktop_number: int | None = None
) -> int:
    if not handles:
        raise ValueError("Expected at least one window handle")
    if placement is None and target_desktop_number is None:
        return handles[0]

    best_hwnd = handles[0]
    best_score = -1.0
    target_bounds = placement_rect_for(placement) if placement is not None else None
    for hwnd in handles:
        score = 0.0
        if target_desktop_number is not None and get_window_desktop_number(hwnd) == target_desktop_number:
            score += 2.0
        if target_bounds is not None:
            bounds = window_bounds(hwnd)
            if bounds is None:
                continue
            score += rect_similarity(bounds, target_bounds)
        if score > best_score:
            best_score = score
            best_hwnd = hwnd
    return best_hwnd


def wait_for_window_by_title(
    title: str,
    timeout_seconds: float = 10.0,
    *,
    exact: bool = False,
    current_desktop_only: bool = True,
    excluded_hwnds: set[int] | None = None,
    diagnostic_callback: Callable[[str], None] | None = None,
) -> int | None:
    ensure_windows()
    deadline = time.monotonic() + timeout_seconds
    target = title.casefold()
    excluded = excluded_hwnds or set()
    if diagnostic_callback is not None:
        diagnostic_callback(
            f"Polling title target={title!r} exact={exact} "
            f"current_desktop_only={current_desktop_only} excluded={sorted(excluded)} "
            f"timeout={timeout_seconds:.2f}s"
        )

    while time.monotonic() < deadline:
        matches = collect_matching_windows(target, exact=exact, current_desktop_only=current_desktop_only)
        filtered = [hwnd for hwnd in matches if hwnd not in excluded]
        if filtered:
            if diagnostic_callback is not None:
                diagnostic_callback(f"Matched title target={title!r} hwnds={matches} filtered={filtered}")
            return filtered[0]
        if matches and diagnostic_callback is not None:
            diagnostic_callback(
                f"Title target={title!r} only matched excluded hwnds={matches}; waiting for fresh window"
            )
        time.sleep(0.15)

    if diagnostic_callback is not None:
        diagnostic_callback(f"Timed out waiting for title target={title!r}")
    return None


def wait_for_window_by_process(
    process_name: str,
    timeout_seconds: float = 10.0,
    *,
    target_placement: PlacementSpec | None = None,
    current_desktop_only: bool = True,
    target_desktop_number: int | None = None,
    excluded_hwnds: set[int] | None = None,
    single_instance: bool = False,
    alive_process_grace_seconds: float = 0.0,
    diagnostic_callback: Callable[[str], None] | None = None,
) -> int | None:
    ensure_windows()
    target = process_name.casefold()
    deadline = time.monotonic() + timeout_seconds
    if diagnostic_callback is not None:
        diagnostic_callback(
            "Polling process "
            f"target={process_name!r} current_desktop_only={current_desktop_only} "
            f"target_desktop={target_desktop_number} excluded={sorted(excluded_hwnds or set())} "
            f"timeout={timeout_seconds:.2f}s grace={alive_process_grace_seconds:.2f}s"
        )

    extended = False
    while True:
        while time.monotonic() < deadline:
            matches = collect_windows_matching_process(target, current_desktop_only=current_desktop_only)
            if matches:
                original_matches = list(matches)
                if excluded_hwnds:
                    fresh_matches = [hwnd for hwnd in matches if hwnd not in excluded_hwnds]
                    if not fresh_matches:
                        if single_instance:
                            # A single-instance app (e.g. Slack, 1Password) re-focuses
                            # its existing window instead of spawning a new one, so a
                            # fresh hwnd never appears. Reuse the running window right
                            # away rather than polling until the timeout expires.
                            chosen = choose_best_window_handle(
                                original_matches,
                                target_placement,
                                target_desktop_number=target_desktop_number,
                            )
                            if diagnostic_callback is not None:
                                diagnostic_callback(
                                    f"Process target={process_name!r} is single-instance; reusing existing "
                                    f"window {chosen} from hwnds={original_matches}"
                                )
                            return chosen
                        if diagnostic_callback is not None:
                            diagnostic_callback(
                                f"Process target={process_name!r} only matched excluded "
                                f"hwnds={original_matches}; waiting for fresh window"
                            )
                        time.sleep(0.15)
                        continue
                    matches = fresh_matches
                chosen = choose_best_window_handle(
                    matches,
                    target_placement,
                    target_desktop_number=target_desktop_number,
                )
                if diagnostic_callback is not None:
                    diagnostic_callback(
                        f"Matched process target={process_name!r} hwnds={original_matches} "
                        f"filtered={matches} chosen={chosen}"
                    )
                return chosen
            time.sleep(0.15)

        # The base timeout is tuned for a warm machine. At logon the process
        # often starts within a second but takes far longer to paint its first
        # window while the disk is saturated, and giving up here makes the caller
        # relaunch -- spawning a duplicate instance that later appears wherever
        # it likes. Extend the wait once while the process is demonstrably alive.
        if extended or alive_process_grace_seconds <= 0 or not is_process_running(target):
            break
        extended = True
        deadline = time.monotonic() + alive_process_grace_seconds
        if diagnostic_callback is not None:
            diagnostic_callback(
                f"Process target={process_name!r} is running but has no window yet; "
                f"extending wait by {alive_process_grace_seconds:.2f}s"
            )

    if diagnostic_callback is not None:
        diagnostic_callback(f"Timed out waiting for process target={process_name!r}")
    return None


def wait_for_window_title_change(
    hwnd: int,
    original_title: str,
    timeout_seconds: float = 10.0,
    *,
    diagnostic_callback: Callable[[str], None] | None = None,
) -> str | None:
    ensure_windows()
    deadline = time.monotonic() + timeout_seconds
    target = original_title.casefold()
    if diagnostic_callback is not None:
        diagnostic_callback(
            f"Waiting for hwnd={hwnd} title to change from {original_title!r} within {timeout_seconds:.2f}s"
        )

    while time.monotonic() < deadline:
        current_title = window_title(hwnd)
        if current_title and current_title.casefold() != target:
            if diagnostic_callback is not None:
                diagnostic_callback(f"Window hwnd={hwnd} changed title to {current_title!r}")
            return current_title
        time.sleep(0.15)

    if diagnostic_callback is not None:
        diagnostic_callback(f"Timed out waiting for hwnd={hwnd} title to change from {original_title!r}")
    return None


def _move_window_to_target_desktop(hwnd: int, target_desktop_number: int | None) -> bool:
    if target_desktop_number is None:
        return False

    current_desktop = get_window_desktop_number(hwnd)
    if current_desktop == target_desktop_number:
        return False

    move_window_to_desktop_number(hwnd, target_desktop_number)
    time.sleep(0.15)
    return True


@tracing.traced("win32.apply_window_placement", scope=_SCOPE)
def apply_window_placement(
    entry: LaunchEntry,
    timeout_seconds: float = 10.0,
    *,
    hwnd: int | None = None,
    target_desktop_number: int | None = None,
    excluded_hwnds: set[int] | None = None,
    diagnostic_callback: Callable[[str], None] | None = None,
) -> tuple[bool, bool]:
    if not entry.placement:
        return False, False

    if diagnostic_callback is not None:
        diagnostic_callback(
            f"Applying placement for {entry.name} target_desktop={target_desktop_number} "
            f"placement={entry.placement.to_dict()}"
        )

    moved_to_target_desktop = False
    if hwnd is None:
        hwnd, moved_to_target_desktop = wait_for_window_for_entry(
            entry,
            timeout_seconds=timeout_seconds,
            current_desktop_only=target_desktop_number is None,
            target_desktop_number=target_desktop_number,
            move_to_target_desktop=target_desktop_number is not None,
            excluded_hwnds=excluded_hwnds,
            diagnostic_callback=diagnostic_callback,
        )
    elif target_desktop_number is not None:
        moved_to_target_desktop = _move_window_to_target_desktop(hwnd, target_desktop_number)
        if diagnostic_callback is not None and moved_to_target_desktop:
            diagnostic_callback(f"Moved hwnd={hwnd} for {entry.name} to desktop {target_desktop_number}")
    if hwnd is None:
        raise RuntimeError(f"Could not find window for placement: {entry.name}")

    rect = placement_rect_for(entry.placement)
    if diagnostic_callback is not None:
        diagnostic_callback(f"Moving hwnd={hwnd} for {entry.name} to rect={rect.to_dict()}")
    move_window(hwnd, rect)
    return True, moved_to_target_desktop


@tracing.traced("win32.wait_for_window_for_entry", scope=_SCOPE)
def wait_for_window_for_entry(
    entry: LaunchEntry,
    timeout_seconds: float = 10.0,
    *,
    current_desktop_only: bool = True,
    target_desktop_number: int | None = None,
    move_to_target_desktop: bool = False,
    excluded_hwnds: set[int] | None = None,
    allow_process_fallback_for_terminals: bool = False,
    diagnostic_callback: Callable[[str], None] | None = None,
) -> tuple[int | None, bool]:
    from desktop_manager.restore import entry_window_wait_grace_seconds

    if diagnostic_callback is not None:
        diagnostic_callback(
            f"Waiting for entry {entry.name} title={entry.window_title!r} process={entry.window_process_name!r} "
            f"current_desktop_only={current_desktop_only} target_desktop={target_desktop_number} "
            f"move_to_target_desktop={move_to_target_desktop} "
            f"allow_terminal_process_fallback={allow_process_fallback_for_terminals}"
        )

    if entry.window_title:
        hwnd = wait_for_window_by_title(
            entry.window_title,
            timeout_seconds=timeout_seconds,
            exact=False,
            current_desktop_only=current_desktop_only,
            excluded_hwnds=excluded_hwnds,
            diagnostic_callback=diagnostic_callback,
        )
        if hwnd is not None:
            moved = False
            if move_to_target_desktop:
                moved = _move_window_to_target_desktop(hwnd, target_desktop_number)
                if diagnostic_callback is not None and moved:
                    diagnostic_callback(f"Moved hwnd={hwnd} for {entry.name} to desktop {target_desktop_number}")
            return hwnd, moved
        if entry.type == "terminal" and not allow_process_fallback_for_terminals:
            if diagnostic_callback is not None:
                diagnostic_callback(f"Terminal {entry.name} stopped after title polling without process fallback")
            return None, False
        if entry.type == "terminal" and diagnostic_callback is not None:
            diagnostic_callback(
                f"Terminal {entry.name} title changed or was unavailable; falling back to process polling"
            )

    if entry.window_process_name:
        hwnd = wait_for_window_by_process(
            entry.window_process_name,
            timeout_seconds=timeout_seconds,
            target_placement=entry.placement,
            current_desktop_only=current_desktop_only,
            target_desktop_number=target_desktop_number,
            excluded_hwnds=excluded_hwnds,
            single_instance=entry.single_instance,
            alive_process_grace_seconds=entry_window_wait_grace_seconds(entry),
            diagnostic_callback=diagnostic_callback,
        )
        if hwnd is not None:
            moved = False
            if move_to_target_desktop:
                moved = _move_window_to_target_desktop(hwnd, target_desktop_number)
                if diagnostic_callback is not None and moved:
                    diagnostic_callback(f"Moved hwnd={hwnd} for {entry.name} to desktop {target_desktop_number}")
            return hwnd, moved

    title = entry.window_title or entry.name
    hwnd = wait_for_window_by_title(
        title,
        timeout_seconds=timeout_seconds,
        current_desktop_only=current_desktop_only,
        diagnostic_callback=diagnostic_callback,
    )
    moved = False
    if hwnd is not None and move_to_target_desktop:
        moved = _move_window_to_target_desktop(hwnd, target_desktop_number)
        if diagnostic_callback is not None and moved:
            diagnostic_callback(f"Moved hwnd={hwnd} for {entry.name} to desktop {target_desktop_number}")
    if hwnd is None and diagnostic_callback is not None:
        diagnostic_callback(f"No window found for entry {entry.name}")
    return hwnd, moved
