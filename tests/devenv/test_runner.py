"""Tests for step runner and execution pipeline."""

import pytest

from rig.devenv.engine.context import StepContext
from rig.devenv.engine.registry import Step
from rig.devenv.engine.runner import execute_step, should_execute_step


@pytest.mark.ci
def test_should_execute_step():
    ctx_express = StepContext(mode="express")
    s_default_true = Step(name="S1", description="desc", func=lambda _: None, default_confirm=True)
    s_default_false = Step(name="S2", description="desc", func=lambda _: None, default_confirm=False)
    s_no_confirm = Step(name="S3", description="desc", func=lambda _: None, requires_confirm=False)

    assert should_execute_step(s_default_true, ctx_express)
    assert not should_execute_step(s_default_false, ctx_express)
    assert should_execute_step(s_no_confirm, ctx_express)

    ctx_agent = StepContext(mode="agent")
    assert should_execute_step(s_default_false, ctx_agent)


@pytest.mark.ci
def test_execute_step_success():
    called = []
    step = Step(
        name="Test Step",
        description="Test",
        func=lambda ctx: called.append(ctx.mode),
        requires_confirm=False,
    )
    ctx = StepContext(mode="agent")
    result = execute_step(step, ctx, total_steps=1)
    assert result
    assert called == ["agent"]


@pytest.mark.ci
def test_execute_step_skip_handler():
    skip_called = []
    step = Step(
        name="Skip Step",
        description="Test",
        func=lambda _: None,
        default_confirm=False,
        skip_handler=lambda ctx: skip_called.append(ctx.mode),
    )
    ctx = StepContext(mode="express")
    result = execute_step(step, ctx, total_steps=1)
    assert result
    assert skip_called == ["express"]


def _never_prompt(*_args: object, **_kwargs: object) -> bool:
    raise AssertionError("agent mode must not prompt")


@pytest.mark.ci
def test_failing_step_in_agent_mode_continues_without_prompting(monkeypatch: pytest.MonkeyPatch):
    monkeypatch.setattr("rig.devenv.engine.runner.Confirm.ask", _never_prompt)

    def boom(_ctx: StepContext) -> None:
        raise RuntimeError("step broke")

    step = Step(name="Broken", description="Test", func=boom, requires_confirm=False)

    assert execute_step(step, StepContext(mode="agent"), total_steps=1) is False


@pytest.mark.ci
def test_failing_step_in_full_mode_asks_whether_to_continue(monkeypatch: pytest.MonkeyPatch):
    asked: list[str] = []

    def answer(prompt: str, **_kwargs: object) -> bool:
        asked.append(prompt)
        return True

    monkeypatch.setattr("rig.devenv.engine.runner.Confirm.ask", answer)

    def boom(_ctx: StepContext) -> None:
        raise RuntimeError("step broke")

    step = Step(name="Broken", description="Test", func=boom, requires_confirm=False)

    assert execute_step(step, StepContext(mode="full"), total_steps=1) is False
    assert len(asked) == 1
