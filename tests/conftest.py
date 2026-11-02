from __future__ import annotations

import os
import sys
from collections.abc import Iterator
from pathlib import Path

import pytest


def pytest_configure(config) -> None:
    config.option.bdd_features_base_dir = str(Path(__file__).parent)


@pytest.fixture(autouse=True)
def forbid_real_virtual_desktop_changes(monkeypatch: pytest.MonkeyPatch) -> None:
    """Fail any test that renames or removes a real Windows virtual desktop.

    The suite runs on the developer's own desktop, where a stray rename silently
    relabels their live workspace (it did: integration restores of the sample plan
    renamed desktops 1 and 2 to ``Work``/``Admin`` on every run). Tests that need
    pyvda swap a fake into ``sys.modules``, which this leaves untouched.
    """
    if sys.platform != "win32":
        return
    try:
        import pyvda  # noqa: TID251  # pyright: ignore[reportMissingImports]
    except Exception:
        return

    def _forbidden(action: str):
        def _fail(*_args, **_kwargs):
            pytest.fail(f"test tried to {action} a real virtual desktop; patch desktop_manager.win32 instead")

        return _fail

    monkeypatch.setattr(pyvda.VirtualDesktop, "rename", _forbidden("rename"))
    monkeypatch.setattr(pyvda.VirtualDesktop, "remove", _forbidden("remove"))
    monkeypatch.setattr(pyvda.VirtualDesktop, "create", _forbidden("create"))


@pytest.fixture(autouse=True)
def forbid_real_chrome(monkeypatch: pytest.MonkeyPatch) -> None:
    """Fail any test that reaches the developer's own Chrome.

    On macOS the real driver closes and groups tabs in the live browser: an
    organise test that faked only the Windows driver closed three real tabs. A
    test that needs a driver patches ``backend.get_driver`` (or ``run_jxa``) itself.
    """
    from desktop_manager.chrome import backend
    from desktop_manager.chrome.drivers import macos_jxa

    def _fail(*_args, **_kwargs):
        pytest.fail("test reached the real Chrome driver; patch backend.get_driver or macos_jxa.run_jxa")

    monkeypatch.setattr(backend, "get_driver", _fail)
    monkeypatch.setattr(macos_jxa, "run_jxa", _fail)


@pytest.fixture(autouse=True)
def isolate_trace_output(monkeypatch: pytest.MonkeyPatch, tmp_path_factory: pytest.TempPathFactory) -> Iterator[Path]:
    """Send spans to a temp directory, never the repo's ``temp/traces``.

    Flushes before the env var is restored, so nothing buffered during the test
    reaches the real trace files at interpreter exit.
    """
    from rig import tracing

    trace_dir = tmp_path_factory.mktemp("traces")
    monkeypatch.setenv("SHARED_UTILITIES_TRACE_DIR", str(trace_dir))
    yield trace_dir
    tracing.shutdown_tracing()


@pytest.fixture(autouse=True)
def isolate_app_state_dirs(monkeypatch: pytest.MonkeyPatch, tmp_path_factory: pytest.TempPathFactory) -> None:
    """Point per-user app state at temp directories, never the developer's own.

    Runtime copies, restore logs, Chrome tab state and the default workspace plan all
    live under ``%LOCALAPPDATA%`` or ``%APPDATA%``. A test that forgets to redirect
    them writes into the live install — restore logs from test runs turned up in the
    real ``workspace-restore/logs``. ``DESKTOP_MANAGER_LOG_DIR`` is cleared too:
    ``current_environment()`` sets it process-wide with ``setdefault``, so one test's
    value would otherwise leak into every later one.

    Playwright finds its browsers under ``%LOCALAPPDATA%``, so its path is pinned to
    the real install first. ``WORKSPACE_HOME`` is pointed at an empty folder so the
    developer's Orca marks in ``~/.workspace/config.json`` never change what discovery offers.
    """
    real_local = os.environ.get("LOCALAPPDATA")
    if real_local and "PLAYWRIGHT_BROWSERS_PATH" not in os.environ:
        monkeypatch.setenv("PLAYWRIGHT_BROWSERS_PATH", str(Path(real_local) / "ms-playwright"))
    monkeypatch.delenv("DESKTOP_MANAGER_LOG_DIR", raising=False)
    monkeypatch.setenv("LOCALAPPDATA", str(tmp_path_factory.mktemp("localappdata")))
    monkeypatch.setenv("APPDATA", str(tmp_path_factory.mktemp("appdata")))
    monkeypatch.setenv("WORKSPACE_HOME", str(tmp_path_factory.mktemp("workspace-home")))


def pytest_collection_modifyitems(config, items) -> None:
    """Skip tests marked ``windows`` when not running on Windows.

    These exercise win32 APIs and Windows path semantics that only behave
    correctly on the target OS; on Linux CI they would fail spuriously.
    """
    if not sys.platform.startswith("win"):
        skip_windows = pytest.mark.skip(reason="requires Windows OS with win32 APIs")
        for item in items:
            if "windows" in item.keywords:
                item.add_marker(skip_windows)


@pytest.fixture
def as_windows(monkeypatch: pytest.MonkeyPatch) -> None:
    """Pass ``@requires(Platform.WINDOWS)`` gates for CLI tests whose Windows calls are faked."""
    from rig.platforms import Platform

    monkeypatch.setattr("rig.platforms.get_current_platform", lambda: Platform.WINDOWS)
