import http.client
import json
import urllib.request
from http.client import HTTPResponse

import typer
from rich.console import Console

from shared_utilities.repo_governance.repo_hygiene import ActionPin

console = Console()
app = typer.Typer(help="Automate GitHub Action SHA map checking, updating, and cross-repo pinning.")

ACTION_MAP_FILE = "src/shared_utilities/repo_governance/action_shas.json"


def _open_https(req: urllib.request.Request) -> HTTPResponse:
    """Opens a request, refusing any scheme other than https.

    bandit flags urlopen (B310) because it will happily open file:// and custom schemes. Every URL
    in this module is built from a fixed https://api.github.com prefix, so the finding is not a live
    bug — but asserting the scheme keeps that true if the construction ever changes, and gives the
    suppression below something real to stand on rather than silencing the rule on trust.
    """
    if not req.full_url.startswith("https://"):
        raise ValueError(f"refusing to open non-https URL: {req.full_url}")
    return urllib.request.urlopen(req)  # nosec B310 - scheme checked immediately above


def fetch_latest_release(action_repo: str) -> ActionPin | None:
    """Fetches the latest release tag and commit SHA for a given GitHub Action repository via GitHub REST API."""
    url = f"https://api.github.com/repos/{action_repo}/releases/latest"
    req = urllib.request.Request(url, headers={"User-Agent": "Antigravity-Agent"})
    try:
        with _open_https(req) as resp:
            data = json.loads(resp.read().decode("utf-8"))
            tag_name = data.get("tag_name")
    except (OSError, ValueError, http.client.HTTPException):
        tag_name = None

    if not tag_name:
        # Fallback to tags endpoint if no releases are published
        url_tags = f"https://api.github.com/repos/{action_repo}/tags"
        req_tags = urllib.request.Request(url_tags, headers={"User-Agent": "Antigravity-Agent"})
        try:
            with _open_https(req_tags) as resp:
                tags = json.loads(resp.read().decode("utf-8"))
                if tags:
                    tag_name = tags[0].get("name")
        except (OSError, ValueError, LookupError, http.client.HTTPException):
            return None

    if not tag_name:
        return None

    # Fetch commit SHA for tag_name ref
    url_ref = f"https://api.github.com/repos/{action_repo}/commits/{tag_name}"
    req_ref = urllib.request.Request(url_ref, headers={"User-Agent": "Antigravity-Agent"})
    try:
        with _open_https(req_ref) as resp:
            commit_data = json.loads(resp.read().decode("utf-8"))
            sha = commit_data.get("sha")
            return ActionPin(sha=sha, tag=tag_name) if sha else None
    except (OSError, ValueError, http.client.HTTPException):
        return None


@app.command()
def update_map(
    map_file: str = ACTION_MAP_FILE,
    dry_run: bool = typer.Option(False, "--dry-run", help="Check updates without saving file"),
):
    """Checks latest releases/tags for actions in the JSON map and updates SHAs/version tags."""
    import pathlib

    map_path = pathlib.Path(map_file)
    if not map_path.exists():
        console.print(f"[bold red]Map file {map_file} does not exist.[/bold red]")
        raise typer.Exit(1)

    data: dict[str, list[str]] = json.loads(map_path.read_text(encoding="utf-8"))
    updated_count = 0

    for key, value in list(data.items()):
        action_repo = key.split("@")[0]
        pin = fetch_latest_release(action_repo)
        if pin:
            current_sha, current_tag = value[0], value[1]
            if current_sha != pin.sha or current_tag != pin.tag:
                console.print(f"[yellow]Update found for {key}: {current_tag} -> {pin.tag} ({pin.sha[:8]})[/yellow]")
                data[key] = [pin.sha, pin.tag]
                updated_count += 1

    if updated_count > 0 and not dry_run:
        map_path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
        console.print(f"[bold green]Updated {updated_count} action(s) in {map_file}.[/bold green]")
    elif updated_count == 0:
        console.print("[green]All action SHAs and tags are up to date.[/green]")


if __name__ == "__main__":
    app()
