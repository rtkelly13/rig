from __future__ import annotations

import re
from unittest.mock import MagicMock

from desktop_manager.handlers.restore_handler import (
    _diagnostic_callback,
    _is_missing_path_error,
    _new_terminal_restore_token,
    _should_force_terminal_relaunch,
)
from desktop_manager.models import LaunchEntry

# ---------------------------------------------------------------------------
# _should_force_terminal_relaunch
# ---------------------------------------------------------------------------


def test_should_force_terminal_relaunch_returns_true_for_terminal_wt_pwsh() -> None:
    entry = LaunchEntry(name="Terminal", type="terminal", shell="wt-pwsh")
    assert _should_force_terminal_relaunch(entry) is True


def test_should_force_terminal_relaunch_returns_false_for_terminal_other_shell() -> None:
    entry = LaunchEntry(name="Terminal", type="terminal", shell="bash")
    assert _should_force_terminal_relaunch(entry) is False


def test_should_force_terminal_relaunch_returns_false_for_terminal_no_shell() -> None:
    entry = LaunchEntry(name="Terminal", type="terminal", shell=None)
    assert _should_force_terminal_relaunch(entry) is False


def test_should_force_terminal_relaunch_returns_false_for_app_with_wt_pwsh_shell() -> None:
    # type must be "terminal" — having the shell alone is not sufficient
    entry = LaunchEntry(name="App", type="app", shell="wt-pwsh")
    assert _should_force_terminal_relaunch(entry) is False


def test_should_force_terminal_relaunch_returns_false_for_plain_app() -> None:
    entry = LaunchEntry(name="VSCode", type="app")
    assert _should_force_terminal_relaunch(entry) is False


# ---------------------------------------------------------------------------
# _new_terminal_restore_token
# ---------------------------------------------------------------------------


def test_new_terminal_restore_token_matches_expected_format() -> None:
    entry = LaunchEntry(name="My Terminal", type="terminal", shell="wt-pwsh")
    token = _new_terminal_restore_token(entry)
    # Token matches slug followed by 8 lowercase hex characters
    assert re.match(r"^[a-z0-9]+(?:-[a-z0-9]+)*-[0-9a-f]{8}$", token), f"Unexpected token: {token!r}"


def test_new_terminal_restore_token_normalizes_spaces_to_hyphens() -> None:
    entry = LaunchEntry(name="My Dev Terminal", type="terminal", shell="wt-pwsh")
    token = _new_terminal_restore_token(entry)
    assert token.startswith("my-dev-terminal-")


def test_new_terminal_restore_token_strips_special_characters() -> None:
    entry = LaunchEntry(name="Terminal #1 (Dev)", type="terminal", shell="wt-pwsh")
    token = _new_terminal_restore_token(entry)
    slug = token.rsplit("-", 1)[0]
    # All non-alphanumeric sequences become single hyphens; no leading/trailing hyphens
    assert re.match(r"^[a-z0-9]+(?:-[a-z0-9]+)*$", slug), f"Unexpected slug: {slug!r}"


def test_new_terminal_restore_token_is_unique_per_call() -> None:
    entry = LaunchEntry(name="Terminal", type="terminal", shell="wt-pwsh")
    tokens = {_new_terminal_restore_token(entry) for _ in range(5)}
    assert len(tokens) == 5, "Tokens should be unique across calls"


def test_new_terminal_restore_token_falls_back_for_all_special_chars_name() -> None:
    # Name normalizes to empty string → falls back to "terminal"
    entry = LaunchEntry(name="!!!###", type="terminal", shell="wt-pwsh")
    token = _new_terminal_restore_token(entry)
    assert token.startswith("terminal-")


def test_new_terminal_restore_token_hex_suffix_is_exactly_8_chars() -> None:
    entry = LaunchEntry(name="T", type="terminal", shell="wt-pwsh")
    token = _new_terminal_restore_token(entry)
    suffix = token.rsplit("-", 1)[-1]
    assert len(suffix) == 8
    assert re.match(r"^[0-9a-f]+$", suffix)


# ---------------------------------------------------------------------------
# _is_missing_path_error
# ---------------------------------------------------------------------------


def test_is_missing_path_error_returns_true_for_matching_message() -> None:
    err = ValueError("Launch entry `my-app` resolved path does not exist: C:\\missing.exe")
    assert _is_missing_path_error(err) is True


def test_is_missing_path_error_returns_false_when_resolved_path_phrase_absent() -> None:
    err = ValueError("Launch entry `my-app` some other problem")
    assert _is_missing_path_error(err) is False


def test_is_missing_path_error_returns_false_when_launch_entry_phrase_absent() -> None:
    err = ValueError("resolved path does not exist: C:\\missing.exe")
    assert _is_missing_path_error(err) is False


def test_is_missing_path_error_returns_false_for_empty_message() -> None:
    assert _is_missing_path_error(Exception("")) is False


def test_is_missing_path_error_returns_false_for_unrelated_error() -> None:
    assert _is_missing_path_error(RuntimeError("Connection refused")) is False


def test_is_missing_path_error_works_with_runtime_error_subclass() -> None:
    err = RuntimeError("Launch entry `tool` resolved path does not exist: /usr/bin/tool")
    assert _is_missing_path_error(err) is True


# ---------------------------------------------------------------------------
# _diagnostic_callback
# ---------------------------------------------------------------------------


def test_diagnostic_callback_returns_none_when_logger_is_none() -> None:
    assert _diagnostic_callback(None) is None


def test_diagnostic_callback_returns_callable_when_logger_provided() -> None:
    logger = MagicMock()
    result = _diagnostic_callback(logger)
    assert callable(result)


def test_diagnostic_callback_forwards_message_to_logger_log() -> None:
    logger = MagicMock()
    callback = _diagnostic_callback(logger)
    assert callback is not None
    callback("detected window 12345")
    logger.log.assert_called_once_with("detected window 12345")


def test_diagnostic_callback_forwards_any_string_message() -> None:
    logger = MagicMock()
    callback = _diagnostic_callback(logger)
    assert callback is not None
    callback("timeout waiting for hwnd")
    logger.log.assert_called_once_with("timeout waiting for hwnd")


def test_diagnostic_callback_can_be_called_multiple_times() -> None:
    logger = MagicMock()
    callback = _diagnostic_callback(logger)
    assert callback is not None
    callback("first")
    callback("second")
    assert logger.log.call_count == 2
