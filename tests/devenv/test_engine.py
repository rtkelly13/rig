"""Tests for step engine context and registry."""

import pytest

from shared_utilities.devenv.engine.context import Platform, StepContext
from shared_utilities.devenv.engine.registry import Step, StepRegistry


@pytest.mark.ci
def test_step_context_properties():
    ctx_win = StepContext(platform=Platform.WINDOWS)
    assert ctx_win.is_windows
    assert not ctx_win.is_macos

    ctx_mac = StepContext(platform=Platform.MACOS)
    assert ctx_mac.is_macos
    assert not ctx_mac.is_windows


@pytest.mark.ci
def test_step_registry_platform_filtering():
    reg = StepRegistry()

    s1 = Step(name="S1", description="All", func=lambda _: None)
    s2 = Step(name="S2", description="Win Only", func=lambda _: None, platforms=[Platform.WINDOWS])
    s3 = Step(name="S3", description="Mac Only", func=lambda _: None, platforms=[Platform.MACOS])

    reg.register(s1)
    reg.register(s2)
    reg.register(s3)

    win_steps = reg.get_steps_for_platform(Platform.WINDOWS)
    assert len(win_steps) == 2
    assert [s.name for s in win_steps] == ["S1", "S2"]
    assert win_steps[0].step_number == 1
    assert win_steps[1].step_number == 2

    mac_steps = reg.get_steps_for_platform(Platform.MACOS)
    assert len(mac_steps) == 2
    assert [s.name for s in mac_steps] == ["S1", "S3"]
