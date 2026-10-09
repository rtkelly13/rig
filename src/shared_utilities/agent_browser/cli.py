"""Typer CLI for agent-browser — setup, pass-through launcher, and config.

Entry point: ``agent-browser`` (registered in ``pyproject.toml``).

Subcommands
-----------
- ``agent-browser setup``           Provision user-scoped env vars (never-clobber).
- ``agent-browser config show``     Print the resolved binary path and default args.
- ``agent-browser config profile``  Set the stored default profile (name or path).
- ``agent-browser config profiles`` List named profiles with active marker.
- ``agent-browser config headed``   Set the stored headed preference.
- ``agent-browser run <args>``      Explicit pass-through with defaults prepended.

Design notes
------------
- ``setup`` mirrors workspace's ``devenv setup`` → agent-browser config step:
  user-scoped env vars, never-clobber, daemon restart probe.
- ``run`` / implicit pass-through mirrors the workspace ``agent`` launcher:
  reads prefs, prepends ``--profile`` / ``--headed``, forwards args.
- No ``common`` dependency — uses only Rich and Typer, which are already in the
  shared-utilities dependency set.
"""

from __future__ import annotations

import typer
from rich.console import Console

_console = Console()

app = typer.Typer(
    name="agent-browser",
    help="agent-browser launcher and setup for personal shared-utilities.",
    no_args_is_help=True,
    add_completion=False,
)

config_app = typer.Typer(
    name="config",
    help="View or update stored agent-browser defaults.",
    no_args_is_help=True,
    add_completion=False,
)
app.add_typer(config_app)


# ---------------------------------------------------------------------------
# setup
# ---------------------------------------------------------------------------


@app.command()
def setup(
    dry_run: bool = typer.Option(False, "--dry-run", help="Show planned changes without writing."),
    force: bool = typer.Option(
        False,
        "--force",
        help="Overwrite already-set variables (ignores never-clobber).",
    ),
) -> None:
    """Provision user-scoped agent-browser environment variables.

    Writes AGENT_BROWSER_PROFILE, AGENT_BROWSER_AUTO_CONNECT, and
    AGENT_BROWSER_HEADED at User scope using a never-clobber strategy.
    Also warns if a live daemon is running (it will ignore the new vars
    until restarted — close it with ``agent-browser close --all``).
    """
    # Lazy import: keeps startup fast when using other subcommands.
    from shared_utilities.agent_browser.config import apply_env_config

    outcome = apply_env_config(dry_run=dry_run, force=force)

    if outcome.skipped and not outcome.applied:
        pass  # apply_env_config already printed the "already configured" message.
    elif outcome.skipped:
        _console.print(f"[dim]{outcome.skipped} var(s) already set — left untouched.[/dim]")


# ---------------------------------------------------------------------------
# config show
# ---------------------------------------------------------------------------


@config_app.command("show")
def config_show() -> None:
    """Print the resolved binary path and effective default launch args."""
    from shared_utilities.agent_browser.launcher import print_config

    print_config()


# ---------------------------------------------------------------------------
# config profile
# ---------------------------------------------------------------------------


@config_app.command("profile")
def config_profile(
    name_or_path: str = typer.Argument(
        ...,
        help="Named profile ('dev' or 'personal') or an explicit directory path.",
    ),
) -> None:
    """Set the stored default profile for agent-browser.

    Accepts a named profile or an explicit path::

        agent-browser config profile dev       # ~/.agent-browser-profiles/dev
        agent-browser config profile personal  # ~/.agent-browser-profiles/personal
        agent-browser config profile ~/.agent-browser-profiles/work
    """
    from pathlib import Path

    from shared_utilities.agent_browser.prefs import NAMED_PROFILES, set_named_profile, set_profile_dir

    if name_or_path in NAMED_PROFILES:
        resolved = set_named_profile(name_or_path)
        _console.print(f"[green]✓[/] Profile set to [bold]{name_or_path}[/bold]: {resolved}")
    else:
        resolved = Path(name_or_path).expanduser().resolve()
        set_profile_dir(resolved)
        _console.print(f"[green]✓[/] Profile directory set to: {resolved}")
    _console.print("[dim]Stored in ~/.agent-browser-prefs.json[/dim]")


# ---------------------------------------------------------------------------
# config headed
# ---------------------------------------------------------------------------


@config_app.command("headed")
def config_headed(
    value: bool = typer.Argument(..., help="true or false — whether to run headed by default."),
) -> None:
    """Set the stored headed/headless default for agent-browser."""
    from shared_utilities.agent_browser.prefs import set_headed

    set_headed(value)
    label = "headed" if value else "headless"
    _console.print(f"[green]✓[/] Default mode set to: {label}")
    _console.print("[dim]Stored in ~/.agent-browser-prefs.json[/dim]")


# ---------------------------------------------------------------------------
# config profiles
# ---------------------------------------------------------------------------


@config_app.command("profiles")
def config_profiles() -> None:
    """List the well-known named profiles and their directory paths."""
    from rich.table import Table

    from shared_utilities.agent_browser.prefs import NAMED_PROFILES, effective_profile_dir

    active = effective_profile_dir()
    table = Table(show_header=True, header_style="bold", box=None, padding=(0, 2))
    table.add_column("Name")
    table.add_column("Directory")
    table.add_column("Active")

    for name, path in NAMED_PROFILES.items():
        is_active = path == active
        table.add_row(
            f"[bold]{name}[/bold]" if is_active else name,
            str(path),
            "[green]●[/green]" if is_active else "",
        )
    _console.print(table)


# ---------------------------------------------------------------------------
# run (explicit pass-through)
# ---------------------------------------------------------------------------


@app.command(
    context_settings={"allow_extra_args": True, "ignore_unknown_options": True},
)
def run(ctx: typer.Context) -> None:
    """Pass arbitrary arguments to agent-browser with defaults prepended.

    All arguments after ``run`` are forwarded verbatim to the underlying
    ``agent-browser`` binary, with the stored default flags (``--profile``,
    ``--headed``) prepended automatically.

    Example::

        agent-browser run open https://example.com
        agent-browser run snapshot
        agent-browser run --print-config
    """
    from shared_utilities.agent_browser.launcher import launch

    raise SystemExit(launch(ctx.args))


# ---------------------------------------------------------------------------
# Entry point
# ---------------------------------------------------------------------------


def main() -> None:
    app()


if __name__ == "__main__":  # pragma: no cover
    main()
