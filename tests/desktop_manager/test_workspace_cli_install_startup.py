from pathlib import Path
from types import SimpleNamespace

from typer.testing import CliRunner


def test_install_startup_registers_scheduled_task(monkeypatch, tmp_path: Path):
    from desktop_manager.cli import app

    runner = CliRunner()
    startup_dir = tmp_path / "startup"
    startup_dir.mkdir(parents=True)
    repo_root = tmp_path / "repo"
    desktop_manager_dir = repo_root / "desktop-manager"
    desktop_manager_dir.mkdir(parents=True)

    # A stale Startup-folder launcher that install-startup should clean up.
    legacy_launcher = startup_dir / "Workspace Restore.cmd"
    legacy_launcher.write_text("@echo off\n", encoding="utf-8")

    schtasks_calls: list[list[str]] = []

    def fake_run(cmd, *args, **kwargs):
        schtasks_calls.append(cmd)
        return SimpleNamespace(returncode=0, stdout="SUCCESS", stderr="")

    monkeypatch.setattr("desktop_manager.cli.sys.platform", "win32")
    monkeypatch.setattr("desktop_manager.cli.subprocess.run", fake_run)
    monkeypatch.setattr("desktop_manager.cli._current_user_id", lambda: "EXAMPLE\\ryan")
    monkeypatch.setattr("desktop_manager.windows_workspace.startup_folder_path", lambda: startup_dir)
    monkeypatch.setattr(
        "desktop_manager.cli.Path.resolve", lambda self: repo_root / "src" / "desktop_manager" / "cli.py"
    )
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.render_startup_task_xml",
        lambda *_args, **_kwargs: "<Task/>\n",
    )
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.render_startup_runner_script",
        lambda *_args, **_kwargs: "@echo off\nrem runner\n",
    )

    result = runner.invoke(app, ["workspace", "install-startup", "--config", str(tmp_path / "workspace.json")])

    assert result.exit_code == 0, result.stdout
    # Runner script and task XML are written next to the tool.
    assert (desktop_manager_dir / "workspace-startup-runner.cmd").read_text(
        encoding="utf-8"
    ) == "@echo off\nrem runner\n"
    assert (desktop_manager_dir / "workspace-restore-task.xml").read_text(encoding="utf-16") == "<Task/>\n"
    # The scheduled task is registered via schtasks.
    assert len(schtasks_calls) == 1
    assert schtasks_calls[0][:4] == ["schtasks", "/Create", "/TN", "Workspace Restore"]
    assert "/F" in schtasks_calls[0]
    # The stale Startup-folder launcher is removed.
    assert not legacy_launcher.exists()


def test_install_startup_reports_schtasks_failure(monkeypatch, tmp_path: Path):
    from desktop_manager.cli import app

    runner = CliRunner()
    repo_root = tmp_path / "repo"
    (repo_root / "desktop-manager").mkdir(parents=True)

    monkeypatch.setattr("desktop_manager.cli.sys.platform", "win32")
    monkeypatch.setattr("desktop_manager.cli._current_user_id", lambda: "EXAMPLE\\ryan")
    monkeypatch.setattr("desktop_manager.windows_workspace.startup_folder_path", lambda: tmp_path / "startup")
    monkeypatch.setattr(
        "desktop_manager.cli.Path.resolve", lambda self: repo_root / "src" / "desktop_manager" / "cli.py"
    )
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.render_startup_task_xml", lambda *_a, **_k: "<Task/>\n"
    )
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.render_startup_runner_script", lambda *_a, **_k: "@echo off\n"
    )
    monkeypatch.setattr(
        "desktop_manager.cli.subprocess.run",
        lambda *_a, **_k: SimpleNamespace(returncode=1, stdout="", stderr="ERROR: Access is denied."),
    )

    result = runner.invoke(app, ["workspace", "install-startup", "--config", str(tmp_path / "workspace.json")])

    assert result.exit_code == 1
    assert "Failed to register scheduled task" in result.stdout


def test_install_startup_rejects_non_windows(monkeypatch):
    from desktop_manager.cli import app

    runner = CliRunner()
    monkeypatch.setattr("desktop_manager.cli.sys.platform", "linux")

    result = runner.invoke(app, ["workspace", "install-startup"])

    assert result.exit_code == 1
    assert "only available on Windows" in result.stdout
