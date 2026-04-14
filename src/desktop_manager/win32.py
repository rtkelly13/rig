# pyright: reportUnknownArgumentType=false, reportUnknownMemberType=false, reportUnknownVariableType=false, reportUnnecessaryCast=false, reportMissingTypeStubs=false, reportMissingImports=false, reportAttributeAccessIssue=false

from __future__ import annotations

import ctypes
import os
import time
from collections.abc import Callable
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


def ensure_windows() -> None:
    if os.name != "nt":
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


def switch_leftmost(steps: int) -> None:
    for _ in range(max(1, steps)):
        send_hotkey("left")
        time.sleep(0.08)


def move_right(steps: int) -> None:
    for _ in range(max(1, steps)):
        send_hotkey("right")
        time.sleep(0.08)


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
    current_count = get_virtual_desktop_count()
    if current_count >= target_count:
        return

    switch_leftmost(current_count + 2)
    time.sleep(switch_delay_seconds)
    for _ in range(target_count - current_count):
        send_hotkey("create")
        time.sleep(switch_delay_seconds)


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

    pyvda.VirtualDesktop(number=desktop_index).go()


def ensure_current_desktop_number(desktop_index: int, *, settle_seconds: float = 0.0, max_attempts: int = 3) -> bool:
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

    if current_desktop is None:
        switch_leftmost(desktop_index + 2)
        if desktop_index > 1:
            move_right(desktop_index - 1)
    elif current_desktop > desktop_index:
        for _ in range(current_desktop - desktop_index):
            send_hotkey("left")
            time.sleep(0.08)
    else:
        for _ in range(desktop_index - current_desktop):
            send_hotkey("right")
            time.sleep(0.08)

    if settle_seconds > 0:
        time.sleep(settle_seconds)
    final_desktop = get_current_desktop_number()
    return final_desktop is None or final_desktop == desktop_index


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
    foreground = cast(int, win32gui.GetForegroundWindow())
    if foreground:
        handles.add(foreground)

    console = cast(int, ctypes.windll.kernel32.GetConsoleWindow())
    if console:
        handles.add(console)
    return handles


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
    title: str, timeout_seconds: float = 10.0, *, exact: bool = False, current_desktop_only: bool = True
) -> int | None:
    ensure_windows()
    deadline = time.monotonic() + timeout_seconds
    target = title.casefold()

    while time.monotonic() < deadline:
        matches = collect_matching_windows(target, exact=exact, current_desktop_only=current_desktop_only)
        if matches:
            return matches[0]
        time.sleep(0.15)

    return None


def wait_for_window_by_process(
    process_name: str,
    timeout_seconds: float = 10.0,
    *,
    target_placement: PlacementSpec | None = None,
    current_desktop_only: bool = True,
    target_desktop_number: int | None = None,
) -> int | None:
    ensure_windows()
    target = process_name.casefold()
    deadline = time.monotonic() + timeout_seconds

    while time.monotonic() < deadline:
        matches = collect_windows_matching_process(target, current_desktop_only=current_desktop_only)
        if matches:
            return choose_best_window_handle(
                matches,
                target_placement,
                target_desktop_number=target_desktop_number,
            )
        time.sleep(0.15)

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


def apply_window_placement(
    entry: LaunchEntry,
    timeout_seconds: float = 10.0,
    *,
    target_desktop_number: int | None = None,
) -> tuple[bool, bool]:
    if not entry.placement:
        return False, False

    hwnd, moved_to_target_desktop = wait_for_window_for_entry(
        entry,
        timeout_seconds=timeout_seconds,
        current_desktop_only=target_desktop_number is None,
        target_desktop_number=target_desktop_number,
        move_to_target_desktop=target_desktop_number is not None,
    )
    if hwnd is None:
        raise RuntimeError(f"Could not find window for placement: {entry.name}")

    rect = placement_rect_for(entry.placement)
    move_window(hwnd, rect)
    return True, moved_to_target_desktop


def wait_for_window_for_entry(
    entry: LaunchEntry,
    timeout_seconds: float = 10.0,
    *,
    current_desktop_only: bool = True,
    target_desktop_number: int | None = None,
    move_to_target_desktop: bool = False,
) -> tuple[int | None, bool]:
    if entry.window_title:
        hwnd = wait_for_window_by_title(
            entry.window_title,
            timeout_seconds=timeout_seconds,
            exact=True,
            current_desktop_only=current_desktop_only,
        )
        if hwnd is not None:
            moved = False
            if move_to_target_desktop:
                moved = _move_window_to_target_desktop(hwnd, target_desktop_number)
            return hwnd, moved
        if entry.type == "terminal":
            return None, False

    if entry.window_process_name:
        hwnd = wait_for_window_by_process(
            entry.window_process_name,
            timeout_seconds=timeout_seconds,
            target_placement=entry.placement,
            current_desktop_only=current_desktop_only,
            target_desktop_number=target_desktop_number,
        )
        if hwnd is not None:
            moved = False
            if move_to_target_desktop:
                moved = _move_window_to_target_desktop(hwnd, target_desktop_number)
            return hwnd, moved

    title = entry.window_title or entry.name
    hwnd = wait_for_window_by_title(
        title,
        timeout_seconds=timeout_seconds,
        current_desktop_only=current_desktop_only,
    )
    moved = False
    if hwnd is not None and move_to_target_desktop:
        moved = _move_window_to_target_desktop(hwnd, target_desktop_number)
    return hwnd, moved
