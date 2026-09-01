"""Catalog and configuration loader helpers."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any, cast

from .models import DevenvConfig, ToolDefinition

TOOLS_DIR = Path(__file__).parent / "tools"
USER_TOOLS_DIR = Path.home() / ".config" / "devenv" / "tools"
CONFIG_PATH = Path.home() / ".config" / "devenv" / "config.json"


def load_tools_from_file(path: Path) -> list[ToolDefinition]:
    """Parse tool definitions from a JSON file."""
    if not path.is_file():
        return []
    with path.open(encoding="utf-8") as f:
        data: object = json.load(f)
    items: list[dict[str, Any]] = []
    if isinstance(data, list):
        data_list = cast(list[object], data)
        items = [cast(dict[str, Any], x) for x in data_list if isinstance(x, dict)]
    elif isinstance(data, dict):
        data_dict = cast(dict[str, object], data)
        raw_tools = data_dict.get("tools")
        if isinstance(raw_tools, list):
            tools_list = cast(list[object], raw_tools)
            items = [cast(dict[str, Any], x) for x in tools_list if isinstance(x, dict)]
    return [ToolDefinition.model_validate(item) for item in items]


def load_all_builtin_tools() -> list[ToolDefinition]:
    """Load all tool definitions from builtin catalogs, user drop directories, and custom paths."""
    tools: list[ToolDefinition] = []
    seen_ids: set[str] = set()

    candidate_files: list[Path] = []

    # 1. Built-in bundled catalogs
    if TOOLS_DIR.is_dir():
        candidate_files.extend(sorted(TOOLS_DIR.glob("*.json")))

    # 2. User drop directory (~/.config/devenv/tools/*.json)
    if USER_TOOLS_DIR.is_dir():
        candidate_files.extend(sorted(USER_TOOLS_DIR.glob("*.json")))

    # 3. Local workspace drop directory (./.devenv/tools/*.json)
    workspace_tools = Path.cwd() / ".devenv" / "tools"
    if workspace_tools.is_dir():
        candidate_files.extend(sorted(workspace_tools.glob("*.json")))

    # 4. Explicit custom catalogs from config.json
    cfg = load_user_config()
    for custom_path_str in cfg.custom_catalogs:
        custom_path = Path(custom_path_str).expanduser()
        if custom_path.is_file():
            candidate_files.append(custom_path)

    for file in candidate_files:
        for tool in load_tools_from_file(file):
            if tool.id not in seen_ids:
                tools.append(tool)
                seen_ids.add(tool.id)

    return tools


def load_user_config() -> DevenvConfig:
    """Load user configuration from ~/.config/devenv/config.json."""
    if not CONFIG_PATH.is_file():
        return DevenvConfig()
    try:
        with CONFIG_PATH.open(encoding="utf-8") as f:
            data: object = json.load(f)
            if isinstance(data, dict):
                return DevenvConfig.model_validate(data)
            return DevenvConfig()
    except Exception:
        return DevenvConfig()


def save_user_config(config: DevenvConfig) -> None:
    """Save user configuration to ~/.config/devenv/config.json."""
    CONFIG_PATH.parent.mkdir(parents=True, exist_ok=True)
    with CONFIG_PATH.open("w", encoding="utf-8") as f:
        json.dump(config.model_dump(mode="json"), f, indent=2)
        f.write("\n")
