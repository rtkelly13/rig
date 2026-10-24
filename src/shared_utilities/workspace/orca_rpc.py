"""Orca live RPC communication and repository updates.

Orca exposes a local Unix domain socket IPC RPC (`repo.update`) when running,
allowing atomic, live updates to repo colors, icons, hook scripts, base refs, and external
worktree visibility without restart. Fallbacks use the `orca` CLI.
"""

from __future__ import annotations

import os
import socket
import subprocess
import sys
import uuid
from collections.abc import Callable
from dataclasses import dataclass, field
from pathlib import Path
from typing import Annotated, Literal

from pydantic import Field, TypeAdapter

from shared_utilities.typed_json import decode_json, try_decode_json

type Visibility = Literal["show", "hide", "inherit"]
type CommandRunner = Callable[[list[str]], str | None]


def orca_runtime_metadata_path() -> Path:
    """Orca's runtime metadata file path (`orca-runtime.json`); ``ORCA_RUNTIME_JSON`` overrides it."""
    configured = os.environ.get("ORCA_RUNTIME_JSON")
    if configured:
        return Path(configured).expanduser()
    if sys.platform == "darwin":
        base = Path.home() / "Library" / "Application Support"
    elif sys.platform == "win32":
        base = Path(os.environ.get("APPDATA") or Path.home() / "AppData" / "Roaming")
    else:
        base = Path(os.environ.get("XDG_CONFIG_HOME") or Path.home() / ".config")
    return base / "orca" / "orca-runtime.json"


@dataclass(slots=True, frozen=True)
class _Transport:
    kind: str = ""
    endpoint: str = ""


@dataclass(slots=True, frozen=True)
class OrcaRuntimeMetadata:
    runtime_id: Annotated[str, Field(alias="runtimeId")] = ""
    pid: int = 0
    auth_token: Annotated[str, Field(alias="authToken")] = ""
    transports: tuple[_Transport, ...] = ()


def read_orca_runtime_metadata(path: Path | None = None) -> OrcaRuntimeMetadata | None:
    meta_path = path or orca_runtime_metadata_path()
    if not meta_path.is_file():
        return None
    try:
        return decode_json(OrcaRuntimeMetadata, meta_path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


@dataclass(slots=True, frozen=True)
class _RepoIconPayload:
    type: str = ""
    name: str | None = None
    emoji: str | None = None
    src: str | None = None
    source: str | None = None
    label: str | None = None


def build_repo_icon_payload(icon: str) -> _RepoIconPayload:
    trimmed = icon.strip()
    if trimmed.startswith("emoji:"):
        return _RepoIconPayload(type="emoji", emoji=trimmed.removeprefix("emoji:").strip())
    if trimmed.startswith("http://") or trimmed.startswith("https://"):
        source = "github" if "github.com" in trimmed else "upload"
        return _RepoIconPayload(type="image", src=trimmed, source=source)
    name = trimmed.removeprefix("lucide:").strip()
    return _RepoIconPayload(type="lucide", name=name)


@dataclass(slots=True, frozen=True)
class _ScriptsPayload:
    setup: str = ""
    archive: str = ""


@dataclass(slots=True, frozen=True)
class _HookSettingsPayload:
    mode: str = "auto"
    setup_run_policy: Annotated[str, Field(alias="setupRunPolicy")] = "run-by-default"
    setup_agent_startup_policy: Annotated[str, Field(alias="setupAgentStartupPolicy")] = "start-immediately"
    scripts: _ScriptsPayload = field(default_factory=_ScriptsPayload)
    command_source_policy: Annotated[str, Field(alias="commandSourcePolicy")] = "local-only"


@dataclass(slots=True, frozen=True)
class RepoRpcUpdates:
    badge_color: Annotated[str | None, Field(alias="badgeColor")] = None
    worktree_base_ref: Annotated[str | None, Field(alias="worktreeBaseRef")] = None
    external_worktree_visibility: Annotated[str | None, Field(alias="externalWorktreeVisibility")] = None
    hook_settings: Annotated[_HookSettingsPayload | None, Field(alias="hookSettings")] = None
    repo_icon: Annotated[_RepoIconPayload | None, Field(alias="repoIcon")] = None


@dataclass(slots=True, frozen=True)
class RepoUpdateParams:
    repo: str
    updates: RepoRpcUpdates


@dataclass(slots=True, frozen=True)
class RpcRequest:
    id: str
    auth_token: Annotated[str, Field(alias="authToken")]
    method: str
    params: RepoUpdateParams


@dataclass(slots=True, frozen=True)
class _RpcResponse:
    id: str = ""
    ok: bool = False


_RPC_REQUEST_ADAPTER: TypeAdapter[RpcRequest] = TypeAdapter(RpcRequest)

type RpcCaller = Callable[[RpcRequest], bool]


def send_orca_rpc(
    req: RpcRequest,
    *,
    metadata: OrcaRuntimeMetadata | None = None,
    timeout_s: float = 3.0,
) -> bool:
    """Send an RPC request to the running Orca app over its local Unix domain socket."""
    meta = metadata or read_orca_runtime_metadata()
    if meta is None:
        return False
    unix_endpoint: str | None = None
    for transport in meta.transports:
        if transport.kind == "unix":
            unix_endpoint = transport.endpoint
            break
    if not unix_endpoint or not Path(unix_endpoint).exists():
        return False
    try:
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as sock:
            sock.settimeout(timeout_s)
            sock.connect(unix_endpoint)
            payload = _RPC_REQUEST_ADAPTER.dump_json(req, by_alias=True, exclude_none=True).decode("utf-8")
            sock.sendall((payload + "\n").encode("utf-8"))
            data = b""
            while b"\n" not in data:
                chunk = sock.recv(4096)
                if not chunk:
                    break
                data += chunk
            if not data:
                return False
            first_line = data.decode("utf-8").split("\n", 1)[0]
            resp = try_decode_json(_RpcResponse, first_line)
            return resp.ok if resp is not None else False
    except (OSError, ValueError):
        return False


def run_orca(args: list[str]) -> str | None:
    """Stdout of ``orca <args>``, or None when the CLI is missing or fails."""
    flags = subprocess.CREATE_NO_WINDOW if sys.platform == "win32" else 0
    try:
        res = subprocess.run(
            ["orca", *args], capture_output=True, text=True, encoding="utf-8", check=False, creationflags=flags
        )
    except OSError:
        return None
    return res.stdout if res.returncode == 0 else None


def update_repo(
    repo_path: str,
    *,
    setup: str | None = None,
    archive: str | None = None,
    visibility: Visibility | None = None,
    base_ref: str | None = None,
    color: str | None = None,
    icon: str | None = None,
    auth_token: str = "",
    rpc: RpcCaller | None = None,
    run: CommandRunner = run_orca,
) -> bool:
    """Apply repo settings to Orca via local socket RPC or CLI fallback."""
    hook_settings = (
        _HookSettingsPayload(scripts=_ScriptsPayload(setup=setup or "", archive=archive or ""))
        if setup is not None or archive is not None
        else None
    )
    repo_icon = build_repo_icon_payload(icon) if icon is not None else None
    ext_vis: str | None = None
    if visibility is not None:
        ext_vis = None if visibility == "inherit" else visibility

    updates = RepoRpcUpdates(
        badge_color=color,
        worktree_base_ref=base_ref,
        external_worktree_visibility=ext_vis,
        hook_settings=hook_settings,
        repo_icon=repo_icon,
    )
    req = RpcRequest(
        id=str(uuid.uuid4()),
        auth_token=auth_token,
        method="repo.update",
        params=RepoUpdateParams(repo=f"path:{repo_path}", updates=updates),
    )

    caller = rpc or send_orca_rpc
    if caller(req):
        return True

    # CLI fallback for options supported by `orca repo set` and `orca repo set-base-ref`
    cli_ok = True
    if visibility is not None:
        out = run(["repo", "set", "--repo", f"path:{repo_path}", "--external-worktree-visibility", visibility])
        if out is None:
            cli_ok = False
    if base_ref is not None:
        out = run(["repo", "set-base-ref", "--repo", f"path:{repo_path}", "--ref", base_ref])
        if out is None:
            cli_ok = False
    return cli_ok
