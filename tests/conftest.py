from __future__ import annotations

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


@pytest.fixture(autouse=True)
def isolate_trace_output(monkeypatch: pytest.MonkeyPatch, tmp_path_factory: pytest.TempPathFactory) -> Iterator[Path]:
    """Send spans to a temp directory, never the repo's ``temp/traces``.

    Flushes before the env var is restored, so nothing buffered during the test
    reaches the real trace files at interpreter exit.
    """
    from shared_utilities import tracing

    trace_dir = tmp_path_factory.mktemp("traces")
    monkeypatch.setenv("SHARED_UTILITIES_TRACE_DIR", str(trace_dir))
    yield trace_dir
    tracing.shutdown_tracing()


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
    from shared_utilities.platforms import Platform

    monkeypatch.setattr("shared_utilities.platforms.get_current_platform", lambda: Platform.WINDOWS)
