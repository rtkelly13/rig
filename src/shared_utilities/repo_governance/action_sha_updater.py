import json
from dataclasses import dataclass
from urllib.parse import quote

import httpx
import typer
from pydantic import StrictStr
from rich.console import Console

from shared_utilities.repo_governance.repo_hygiene import ActionPin
from shared_utilities.typed_json import decode_json, try_decode_json

console = Console()
app = typer.Typer(help="Automate GitHub Action SHA map checking, updating, and cross-repo pinning.")

ACTION_MAP_FILE = "src/shared_utilities/repo_governance/action_shas.json"
GITHUB_API = "https://api.github.com"


@dataclass(frozen=True, slots=True)
class _Release:
    tag_name: StrictStr | None = None


@dataclass(frozen=True, slots=True)
class _Tag:
    name: StrictStr | None = None


@dataclass(frozen=True, slots=True)
class _Commit:
    sha: StrictStr | None = None


def _fetch(path: str) -> bytes:
    """GET one GitHub REST path; raises ``httpx.HTTPError`` on transport failure or a non-2xx status."""
    response = httpx.get(
        f"{GITHUB_API}{path}", headers={"User-Agent": "Antigravity-Agent"}, follow_redirects=True, timeout=30
    )
    _ = response.raise_for_status()
    return response.content


def _latest_tag(action_repo: str) -> str | None:
    try:
        release = try_decode_json(_Release, _fetch(f"/repos/{action_repo}/releases/latest"))
    except httpx.HTTPError:
        release = None
    if release is not None and release.tag_name:
        return release.tag_name
    # Fallback to tags endpoint if no releases are published
    tags = try_decode_json(list[_Tag], _fetch(f"/repos/{action_repo}/tags"))
    return tags[0].name if tags else None


def fetch_latest_release(action_repo: str) -> ActionPin | None:
    """Fetches the latest release tag and commit SHA for a given GitHub Action repository via GitHub REST API."""
    try:
        tag_name = _latest_tag(action_repo)
        if not tag_name:
            return None
        commit = try_decode_json(_Commit, _fetch(f"/repos/{action_repo}/commits/{quote(tag_name, safe='')}"))
    except httpx.HTTPError:
        return None
    return ActionPin(sha=commit.sha, tag=tag_name) if commit is not None and commit.sha else None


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

    data = decode_json(dict[str, list[str]], map_path.read_text(encoding="utf-8"))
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
