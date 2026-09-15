"""Tests for estate-wide command policy evaluation."""

from pathlib import Path

import pytest

from shared_utilities.policy.engine import audit_project_commands, check_command, load_policy, summarize_history
from shared_utilities.policy.models import CommandRisk


@pytest.mark.ci
def test_policy_classifies_validation_and_dangerous_commands():
    policy = load_policy()

    assert check_command("uv run pytest tests/test_policy.py", policy) is CommandRisk.SAFE
    assert check_command("pnpm build", policy) is CommandRisk.LOCAL
    assert check_command("pnpm test:watch", policy) is CommandRisk.LOCAL
    assert check_command("git push origin main", policy) is CommandRisk.EXTERNAL
    assert check_command("git reset --hard HEAD", policy) is CommandRisk.DENIED
    assert check_command("unknown-tool do-something", policy) is CommandRisk.DENIED


@pytest.mark.ci
def test_audit_project_commands_reads_python_and_node_manifests(tmp_path: Path):
    (tmp_path / "package.json").write_text('{"scripts":{"test":"vitest","build":"next build"}}', encoding="utf-8")
    (tmp_path / "pyproject.toml").write_text(
        '[project.scripts]\ncheck = "repo_health.cli:main"\n',
        encoding="utf-8",
    )

    commands = audit_project_commands(tmp_path)

    assert {(item.invocation, item.risk) for item in commands} == {
        ("pnpm test", CommandRisk.SAFE),
        ("pnpm build", CommandRisk.LOCAL),
        ("uv run check", CommandRisk.SAFE),
    }


@pytest.mark.ci
def test_history_summary_does_not_expose_raw_commands(tmp_path: Path):
    history = tmp_path / ".zsh_history"
    history.write_text(
        ": 1:0;uv run pytest tests/test_x.py --token=secret\n: 2:0;pnpm typecheck\n",
        encoding="utf-8",
    )

    counts = summarize_history(history)

    assert counts == {"uv validation": 1, "pnpm validation": 1}
