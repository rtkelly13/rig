"""Terminal & prompt customization step (Oh My Posh)."""

from __future__ import annotations

import shutil
from pathlib import Path

from rich.console import Console

from ..engine.context import StepContext
from ..engine.registry import step

console = Console()


def get_shell_profile(ctx: StepContext) -> Path | None:
    """Detect default shell profile file."""
    home = Path.home()
    if ctx.is_windows:
        # PowerShell profile path
        docs = home / "Documents" / "WindowsPowerShell" / "Microsoft.PowerShell_profile.ps1"
        pwsh7 = home / "Documents" / "PowerShell" / "Microsoft.PowerShell_profile.ps1"
        return pwsh7 if pwsh7.parent.exists() else docs
    if ctx.is_macos or ctx.is_linux:
        zshrc = home / ".zshrc"
        bashrc = home / ".bashrc"
        return zshrc if zshrc.exists() else bashrc
    return None


@step(
    name="Terminal Customization",
    description="Configure prompt themes and shell profile integration (Oh My Posh)",
    confirm_message="Would you like to configure terminal customization?",
    default_confirm=False,
)
def run_terminal_setup(ctx: StepContext) -> None:
    """Set up Oh My Posh shell prompt integration."""
    omp_installed = shutil.which("oh-my-posh") is not None
    if not omp_installed:
        console.print("[yellow]! oh-my-posh command is not installed. Install via tools step first.[/yellow]")
        return

    profile_path = get_shell_profile(ctx)
    if not profile_path:
        console.print("[yellow]! Could not determine shell profile path.[/yellow]")
        return

    console.print(f"[cyan]Target shell profile:[/cyan] {profile_path}")

    # Check if hook already present
    hook_str = (
        'eval "$(oh-my-posh init zsh)"' if "zsh" in str(profile_path) else "oh-my-posh init pwsh | Invoke-Expression"
    )

    content = ""
    if profile_path.exists():
        content = profile_path.read_text(encoding="utf-8", errors="replace")

    if "oh-my-posh" in content:
        console.print("[green]✓ Oh My Posh is already configured in your shell profile.[/green]")
        return

    if ctx.dry_run:
        console.print(f"[dim]Dry run: would add prompt hook to {profile_path}[/dim]")
        return

    profile_path.parent.mkdir(parents=True, exist_ok=True)
    with profile_path.open("a", encoding="utf-8") as f:
        f.write(f"\n# Oh My Posh Prompt\n{hook_str}\n")

    console.print(f"[bold green]✓ Added Oh My Posh initialization to {profile_path}[/bold green]")
