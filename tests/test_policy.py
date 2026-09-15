"""Tests for estate-wide command policy evaluation."""

from pathlib import Path

import pytest

from shared_utilities.policy.engine import audit_project_commands, check_command, load_policy, summarize_history
from shared_utilities.policy.models import CommandRisk, ProjectionStatus
from shared_utilities.policy.projections import project_native_permissions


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


@pytest.mark.ci
def test_native_projections_preserve_user_configuration_and_are_idempotent(tmp_path: Path):
    home = tmp_path / "home"
    claude = home / ".claude" / "settings.json"
    claude.parent.mkdir(parents=True)
    claude.write_text('{"model":"custom","permissions":{"allow":["Bash(custom *)"]}}\n', encoding="utf-8")
    opencode = home / ".config" / "opencode" / "opencode.json"
    opencode.parent.mkdir(parents=True)
    opencode.write_text('{"provider":{"custom":{"api":"keep"}}}\n', encoding="utf-8")
    codex = home / ".codex" / "rules" / "default.rules"
    codex.parent.mkdir(parents=True)
    codex.write_text('prefix_rule(pattern=["custom"], decision="allow")\n', encoding="utf-8")

    first = project_native_permissions(load_policy(), home=home)

    assert [item.status for item in first] == [
        ProjectionStatus.APPLIED,
        ProjectionStatus.APPLIED,
        ProjectionStatus.APPLIED,
        ProjectionStatus.UNSUPPORTED,
    ]
    assert '"model": "custom"' in claude.read_text(encoding="utf-8")
    assert "Bash(uv run pytest:*)" in claude.read_text(encoding="utf-8")
    assert '"api": "keep"' in opencode.read_text(encoding="utf-8")
    assert '"uv run pytest *": "allow"' in opencode.read_text(encoding="utf-8")
    assert 'pattern=["custom"]' in codex.read_text(encoding="utf-8")
    assert "BEGIN shared-utilities policy" in codex.read_text(encoding="utf-8")

    second = project_native_permissions(load_policy(), home=home)

    assert [item.status for item in second] == [
        ProjectionStatus.UNCHANGED,
        ProjectionStatus.UNCHANGED,
        ProjectionStatus.UNCHANGED,
        ProjectionStatus.UNSUPPORTED,
    ]


@pytest.mark.ci
def test_composed_shell_commands_are_denied_before_policy_matching():
    policy = load_policy()

    assert check_command("uv run pytest tests && git push", policy) is CommandRisk.DENIED
    assert check_command("uv run pytest $(printf hidden)", policy) is CommandRisk.DENIED
