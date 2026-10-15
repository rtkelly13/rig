"""The real bundle plan keeps the Lab desktop behind the `experimental-desktop` feature."""

from __future__ import annotations

from pathlib import Path

import pytest

from desktop_manager.windows_workspace import load_plan
from shared_utilities.devenv.config.loader import load_all_builtin_tools

pytestmark = pytest.mark.ci

BUNDLE_PLAN_PATH = Path(__file__).resolve().parents[2] / "desktop-manager" / "workspace-plan.bundle.json"


def test_lab_desktop_is_on_by_default_with_t3_code_and_orca_side_by_side():
    plan = load_plan(BUNDLE_PLAN_PATH)
    assert plan.desktops[-1].name == "Lab"
    halves = {
        entry.name: (entry.placement.screen, entry.placement.layout.slot)
        for entry in plan.desktops[-1].launch
        if not entry.disabled and entry.placement and entry.placement.layout.mode == "halves"
    }
    assert halves == {"Lab T3 Code": (1, 1), "Lab Orca": (1, 2)}


def test_disabling_the_feature_drops_the_lab_desktop():
    plan = load_plan(BUNDLE_PLAN_PATH, disable_features=["experimental-desktop"])
    assert "Lab" not in [desktop.name for desktop in plan.desktops]


def test_lab_desktop_tooling_is_installable_through_devenv():
    tools = {tool.id: tool for tool in load_all_builtin_tools()}
    assert tools["t3code"].install.winget == "T3Tools.T3Code"
    assert tools["fork"].install.winget == "Fork.Fork"
