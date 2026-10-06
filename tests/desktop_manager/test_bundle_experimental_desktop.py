"""The real bundle plan keeps the Lab desktop behind the `experimental-desktop` feature."""

from __future__ import annotations

from pathlib import Path

import pytest

from desktop_manager.windows_workspace import load_plan
from shared_utilities.devenv.config.loader import load_all_builtin_tools

pytestmark = pytest.mark.ci

BUNDLE_PLAN_PATH = Path(__file__).resolve().parents[2] / "desktop-manager" / "workspace-plan.bundle.json"


def test_lab_desktop_is_off_by_default():
    plan = load_plan(BUNDLE_PLAN_PATH)
    assert "Lab" not in [desktop.name for desktop in plan.desktops]


def test_enabling_the_feature_appends_the_lab_desktop_last():
    plan = load_plan(BUNDLE_PLAN_PATH, enable_features=["experimental-desktop"])
    assert plan.desktops[-1].name == "Lab"
    lab_entries = [entry.name for entry in plan.desktops[-1].launch if not entry.disabled]
    assert "Lab T3 Code" in lab_entries


def test_lab_desktop_tooling_is_installable_through_devenv():
    tools = {tool.id: tool for tool in load_all_builtin_tools()}
    assert tools["t3code"].install.winget == "T3Tools.T3Code"
    assert tools["fork"].install.winget == "Fork.Fork"
