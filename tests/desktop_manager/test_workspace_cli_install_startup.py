from pathlib import Path

from typer.testing import CliRunner


def test_install_startup_writes_script(monkeypatch, tmp_path: Path):
    from desktop_manager.cli import app

    runner = CliRunner()
    startup_dir = tmp_path / "startup"

    monkeypatch.setattr("desktop_manager.cli.sys.platform", "win32")
    monkeypatch.setattr("desktop_manager.windows_workspace.startup_folder_path", lambda: startup_dir)
    monkeypatch.setattr(
        "desktop_manager.windows_workspace.render_startup_script",
        lambda *_args, **_kwargs: "@echo off\n",
    )

    result = runner.invoke(app, ["workspace", "install-startup", "--config", str(tmp_path / "workspace.json")])

    assert result.exit_code == 0
    assert (startup_dir / "Workspace Restore.cmd").read_text(encoding="utf-8") == "@echo off\n"


def test_install_startup_rejects_non_windows(monkeypatch):
    from desktop_manager.cli import app

    runner = CliRunner()
    monkeypatch.setattr("desktop_manager.cli.sys.platform", "linux")

    result = runner.invoke(app, ["workspace", "install-startup"])

    assert result.exit_code == 1
    assert "only available on Windows" in result.stdout
