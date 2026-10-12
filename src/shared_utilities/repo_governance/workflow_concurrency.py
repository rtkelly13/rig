"""Lint and enforce GitHub Actions workflow concurrency across estate repositories."""

from __future__ import annotations

import pathlib
from dataclasses import dataclass

import yaml

from shared_utilities.typed_json import Lenient, try_decode
from shared_utilities.typed_yaml import load_yaml


@dataclass(frozen=True, slots=True)
class ConcurrencyIssue:
    repo_name: str
    workflow_path: pathlib.Path
    message: str


@dataclass(frozen=True, slots=True)
class _WorkflowConcurrency:
    group: Lenient[str] = None
    cancel_in_progress: Lenient[bool] = None


@dataclass(frozen=True, slots=True)
class _WorkflowDef:
    on: object = None
    concurrency: object = None


def inspect_workflow_concurrency(workflow_path: pathlib.Path) -> list[str]:
    """Inspect whether a workflow triggered by pull_request has cancel-in-progress concurrency configured."""
    try:
        content = workflow_path.read_text(encoding="utf-8")
        loaded = load_yaml(content)
    except (yaml.YAMLError, OSError):
        return []

    mapping = try_decode(dict[object, object], loaded)
    if mapping is None:
        return []

    fields: dict[str, object] = {}
    for key, value in mapping.items():
        if isinstance(key, str):
            fields[key] = value
        elif key is True:
            fields["on"] = value

    wf = try_decode(_WorkflowDef, fields)
    if wf is None or wf.on is None:
        return []

    triggers: list[str] = []
    triggers_dict = try_decode(dict[object, object], wf.on)
    triggers_list = try_decode(list[object], wf.on)
    if triggers_dict is not None:
        triggers = [str(k) for k in triggers_dict]
    elif triggers_list is not None:
        triggers = [str(k) for k in triggers_list]
    elif isinstance(wf.on, str):
        triggers = [wf.on]

    if "pull_request" not in triggers:
        return []

    if wf.concurrency is None:
        return ["missing top-level 'concurrency' block (runs continue billing when superseded)"]

    c_map = try_decode(dict[object, object], wf.concurrency)
    if c_map is not None:
        c_fields: dict[str, object] = {}
        for k, v in c_map.items():
            if k in {"cancel-in-progress", "cancel_in_progress"}:
                c_fields["cancel_in_progress"] = v
            elif isinstance(k, str):
                c_fields[k] = v
        parsed_c = try_decode(_WorkflowConcurrency, c_fields)
        if parsed_c is not None and not parsed_c.cancel_in_progress:
            return ["concurrency block is missing 'cancel-in-progress: true' or dynamic PR cancellation"]

    return []


def audit_repo_workflow_concurrency(repo_dir: pathlib.Path) -> list[ConcurrencyIssue]:
    """Audit all GitHub Actions workflows in a repository."""
    workflows_dir = repo_dir / ".github" / "workflows"
    if not workflows_dir.is_dir():
        return []

    issues: list[ConcurrencyIssue] = []
    for wf in sorted(workflows_dir.glob("*.y*ml")):
        reasons = inspect_workflow_concurrency(wf)
        for reason in reasons:
            issues.append(ConcurrencyIssue(repo_name=repo_dir.name, workflow_path=wf, message=reason))

    return issues
