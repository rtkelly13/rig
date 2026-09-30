import typer

graph_app = typer.Typer(help="[bold red]Graph[/bold red]: Manage link health, orphans, and vault structure.")
graph_links_app = typer.Typer(help="Broken-link discovery and repair commands.")
graph_metrics_app = typer.Typer(help="Vault density and folder health reporting.")
graph_orphans_app = typer.Typer(help="Orphan discovery and linking commands.")
graph_repair_app = typer.Typer(help="Metadata, filename and structure repair commands.")

from shared_utilities.obsidian.commands import graph as graph  # noqa: E402
from shared_utilities.obsidian.commands.youtube import app as youtube_app  # noqa: E402

__all__ = [
    "graph_app",
    "graph_links_app",
    "graph_metrics_app",
    "graph_orphans_app",
    "graph_repair_app",
    "youtube_app",
]
