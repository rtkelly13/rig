from pathlib import Path

from typer.testing import CliRunner


def test_validate_plan_command_accepts_valid_plan(tmp_path: Path):
    from desktop_manager.cli import app

    runner = CliRunner()
    config = tmp_path / "workspace.json"
    config.write_text(
        '{"workspace":"C:\\\\code\\\\workspace","desktops":[{"name":"Work","launch":[{"name":"Terminal","type":"terminal","cwd":"{workspace}","command":"opencode","placement":{"screen":1,"layout":{"mode":"full","slot":1}},"window_title":"Terminal","window_process_name":"WindowsTerminal.exe"},{"name":"Chrome","type":"app","path":"C:\\\\Program Files\\\\Google\\\\Chrome\\\\Application\\\\chrome.exe","placement":{"screen":2,"layout":{"mode":"full","slot":1}},"window_process_name":"chrome.exe"},{"name":"Slack","type":"app","path":"C:\\\\Users\\\\ryan.kelly\\\\AppData\\\\Local\\\\slack\\\\app-4.48.102\\\\slack.exe","placement":{"screen":3,"layout":{"mode":"full","slot":1}},"window_process_name":"slack.exe"}]}]}',
        encoding="utf-8",
    )

    result = runner.invoke(app, ["workspace", "validate-plan", "--config", str(config)])

    assert result.exit_code == 0
    assert "Plan is valid" in result.stdout


def test_validate_plan_command_reports_missing_config(tmp_path: Path):
    from desktop_manager.cli import app

    runner = CliRunner()

    result = runner.invoke(app, ["workspace", "validate-plan", "--config", str(tmp_path / "missing.json")])

    assert result.exit_code == 1
    assert "Config not found" in result.stdout


def test_validate_plan_command_reports_missing_installed_app(tmp_path: Path):
    from desktop_manager.cli import app

    runner = CliRunner()
    config = tmp_path / "workspace.json"
    config.write_text(
        '{"desktops":[{"name":"Admin","launch":[{"name":"Missing App","type":"app","path":"C:\\\\does-not-exist\\\\missing.exe","placement":{"screen":1,"layout":{"mode":"full","slot":1}},"window_process_name":"missing.exe"}]}]}',
        encoding="utf-8",
    )

    result = runner.invoke(app, ["workspace", "validate-plan", "--config", str(config)])

    assert result.exit_code == 1
    assert "app path does not exist" in str(result.exception)
