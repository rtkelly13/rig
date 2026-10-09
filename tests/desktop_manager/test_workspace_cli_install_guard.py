from pathlib import Path
from types import SimpleNamespace

import pytest
from typer.testing import CliRunner

pytestmark = pytest.mark.ci


def _patch_schtasks(monkeypatch, calls: list[list[str]]) -> None:
    def fake_run(cmd, *args, **kwargs):
        calls.append(cmd)
        return SimpleNamespace(returncode=0, stdout="SUCCESS", stderr="")

    monkeypatch.setattr("desktop_manager.cli.sys.platform", "win32")
    monkeypatch.setattr("subprocess.run", fake_run)
    monkeypatch.setattr("desktop_manager.cli_machine.current_user_id", lambda: "EXAMPLE\\ryan")


def test_install_guard_from_a_runtime_copy_follows_current(monkeypatch, tmp_path: Path):
    from desktop_manager.cli import app

    runtime_root = tmp_path / "runtime"
    runtime_root.mkdir()
    calls: list[list[str]] = []
    _patch_schtasks(monkeypatch, calls)
    monkeypatch.setattr("desktop_manager.runtime.runtime_root", lambda: runtime_root)
    monkeypatch.setattr("desktop_manager.runtime.running_copy", lambda *_a, **_k: True)

    result = CliRunner().invoke(app, ["workspace", "install-guard", "--no-start"])

    assert result.exit_code == 0, result.stdout
    task_xml = (runtime_root / "workspace-display-guard-task.xml").read_text(encoding="utf-16")
    current = runtime_root / "current"
    assert str(current / ".venv" / "Scripts" / "pythonw.exe") in task_xml
    assert str(current / "desktop-manager" / "workspace-plan.bundle.json") in task_xml
    assert calls == [
        [
            "schtasks",
            "/Create",
            "/TN",
            "Workspace Display Guard",
            "/XML",
            str(runtime_root / "workspace-display-guard-task.xml"),
            "/F",
        ]
    ]


def test_install_guard_from_the_main_checkout_registers_and_starts(monkeypatch, tmp_path: Path):
    from desktop_manager.cli import app

    repo_root = tmp_path / "repo"
    (repo_root / "desktop-manager").mkdir(parents=True)
    calls: list[list[str]] = []
    _patch_schtasks(monkeypatch, calls)
    monkeypatch.setattr("desktop_manager.runtime.running_copy", lambda *_a, **_k: False)
    monkeypatch.setattr(
        "desktop_manager.cli_machine.Path.resolve", lambda self: repo_root / "src" / "desktop_manager" / "cli.py"
    )
    monkeypatch.setattr("desktop_manager.cli_machine._main_checkout_root", lambda _root: repo_root)

    result = CliRunner().invoke(app, ["workspace", "install-guard", "--config", str(tmp_path / "plan.json")])

    assert result.exit_code == 0, result.stdout
    assert (repo_root / "desktop-manager" / "workspace-display-guard-task.xml").exists()
    assert [call[:4] for call in calls] == [
        ["schtasks", "/Create", "/TN", "Workspace Display Guard"],
        ["schtasks", "/Run", "/TN", "Workspace Display Guard"],
    ]
