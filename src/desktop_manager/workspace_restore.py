"""Restoring a whole workspace plan through the restore handler."""

from __future__ import annotations

from desktop_manager.models import RestoreRunLogger, WorkspacePlan


def restore_workspace(plan: WorkspacePlan, dry_run: bool = False, logger: RestoreRunLogger | None = None) -> list[str]:
    return restore_workspace_with_options(
        plan, dry_run=dry_run, close_existing=False, diff_existing=True, logger=logger
    )


def restore_workspace_with_options(
    plan: WorkspacePlan,
    *,
    dry_run: bool = False,
    close_existing: bool = False,
    diff_existing: bool = False,
    logger: RestoreRunLogger | None = None,
    target_desktop: str | None = None,
) -> list[str]:
    from desktop_manager.commands.workspace_commands import RestoreCompatibilityCommands
    from desktop_manager.handlers.restore_handler import restore_workspace_with_options as run_restore_handler

    return run_restore_handler(
        plan,
        dry_run=dry_run,
        close_existing=close_existing,
        diff_existing=diff_existing,
        logger=logger,
        target_desktop=target_desktop,
        commands=RestoreCompatibilityCommands(),
    )
