from __future__ import annotations

from pathlib import Path


def pytest_configure(config) -> None:
    config.option.bdd_features_base_dir = str(Path(__file__).parent)
