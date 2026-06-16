from __future__ import annotations

from collections.abc import Callable
from typing import TYPE_CHECKING

from desktop_manager.models import LaunchEntry, LiveWindow, RestoreRunLogger, WorkspacePlan

if TYPE_CHECKING:
    from desktop_manager.restore import RestoreFailureFallbacks


class WorkspaceCommands:
    """Side-effecting adapter for restore execution."""

    def ensure_windows(self) -> None:
        from desktop_manager.win32 import ensure_windows

        ensure_windows()

    def ensure_desktop_count(self, count: int, settle_seconds: float) -> None:
        from desktop_manager.win32 import ensure_desktop_count

        ensure_desktop_count(count, settle_seconds)

    def ensure_current_desktop_number(self, desktop_index: int, *, settle_seconds: float) -> bool:
        from desktop_manager.win32 import ensure_current_desktop_number

        return ensure_current_desktop_number(desktop_index, settle_seconds=settle_seconds)

    def move_right(self, steps: int) -> None:
        from desktop_manager.win32 import move_right

        move_right(steps)

    def switch_leftmost(self, steps: int) -> None:
        from desktop_manager.win32 import switch_leftmost

        switch_leftmost(steps)

    def close_current_desktop_windows(self, *, preserved_hwnds: set[int]) -> int:
        from desktop_manager.win32 import close_current_desktop_windows

        return close_current_desktop_windows(preserved_hwnds=preserved_hwnds)

    def move_existing_window_to_entry(
        self, window: LiveWindow, desktop_index: int, entry: LaunchEntry
    ) -> tuple[bool, bool]:
        from desktop_manager.restore import move_existing_window_to_entry

        return move_existing_window_to_entry(window, desktop_index, entry)

    def launch_entry(
        self, entry: LaunchEntry, substitutions: dict[str, str], *, restore_token: str | None = None
    ) -> None:
        from desktop_manager.restore import launch_entry

        launch_entry(entry, substitutions, restore_token=restore_token)

    def apply_window_placement(
        self,
        entry: LaunchEntry,
        *,
        hwnd: int | None = None,
        target_desktop_number: int,
        excluded_hwnds: set[int] | None = None,
        diagnostic_callback: Callable[[str], None] | None = None,
    ) -> tuple[bool, bool]:
        from desktop_manager.win32 import apply_window_placement

        return apply_window_placement(
            entry,
            hwnd=hwnd,
            target_desktop_number=target_desktop_number,
            excluded_hwnds=excluded_hwnds,
            diagnostic_callback=diagnostic_callback,
        )

    def open_missing_path_fallbacks(
        self,
        fallback_state: RestoreFailureFallbacks,
        *,
        logger: RestoreRunLogger | None,
    ) -> list[str]:
        from desktop_manager.restore import open_missing_path_fallbacks

        return open_missing_path_fallbacks(fallback_state, logger=logger)

    def apply_second_pass_placements(
        self,
        plan: WorkspacePlan,
        *,
        logger: RestoreRunLogger | None,
        entries_by_desktop: dict[int, list[LaunchEntry]],
    ) -> list[str]:
        from desktop_manager.restore import apply_second_pass_placements

        return apply_second_pass_placements(plan, logger=logger, entries_by_desktop=entries_by_desktop)


class RestoreCompatibilityCommands(WorkspaceCommands):
    """Command adapter that preserves existing monkeypatch points in tests."""

    def launch_entry(
        self, entry: LaunchEntry, substitutions: dict[str, str], *, restore_token: str | None = None
    ) -> None:
        from desktop_manager.restore import launch_entry

        if restore_token is None:
            launch_entry(entry, substitutions)
            return
        try:
            launch_entry(entry, substitutions, restore_token=restore_token)
        except TypeError as err:
            if "restore_token" not in str(err):
                raise
            launch_entry(entry, substitutions)

    def move_existing_window_to_entry(
        self, window: LiveWindow, desktop_index: int, entry: LaunchEntry
    ) -> tuple[bool, bool]:
        from desktop_manager.restore import move_existing_window_to_entry

        return move_existing_window_to_entry(window, desktop_index, entry)

    def apply_window_placement(
        self,
        entry: LaunchEntry,
        *,
        hwnd: int | None = None,
        target_desktop_number: int,
        excluded_hwnds: set[int] | None = None,
        diagnostic_callback: Callable[[str], None] | None = None,
    ) -> tuple[bool, bool]:
        from desktop_manager.win32 import apply_window_placement

        return apply_window_placement(
            entry,
            hwnd=hwnd,
            target_desktop_number=target_desktop_number,
            excluded_hwnds=excluded_hwnds,
            diagnostic_callback=diagnostic_callback,
        )
