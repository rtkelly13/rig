from __future__ import annotations

import sys
from pathlib import Path

import pytest


def pytest_configure(config) -> None:
    config.option.bdd_features_base_dir = str(Path(__file__).parent)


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
