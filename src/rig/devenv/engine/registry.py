"""Step registration, sequencing, and metadata definitions."""

from __future__ import annotations

from collections.abc import Callable, Sequence
from dataclasses import dataclass, field

from .context import Platform, StepContext

StepFunc = Callable[[StepContext], None]
SkipFunc = Callable[[StepContext], None]


@dataclass
class Step:
    """Represents a single setup step in the pipeline."""

    name: str
    description: str
    func: StepFunc
    platforms: Sequence[Platform] = field(default_factory=lambda: [Platform.WINDOWS, Platform.MACOS, Platform.LINUX])
    requires_confirm: bool = True
    default_confirm: bool = True
    confirm_message: str | None = None
    skip_handler: SkipFunc | None = None
    step_number: int = 0

    def applies_to(self, platform: Platform) -> bool:
        """Check if this step applies to the target platform."""
        return platform in self.platforms


class StepRegistry:
    """Registry maintaining ordered setup steps."""

    def __init__(self) -> None:
        self._steps: list[Step] = []

    def register(self, step: Step) -> Step:
        """Register a new step in order."""
        step.step_number = len(self._steps) + 1
        self._steps.append(step)
        return step

    def get_all_steps(self) -> list[Step]:
        """Return all registered steps."""
        return list(self._steps)

    def get_steps_for_platform(self, platform: Platform) -> list[Step]:
        """Return steps applicable to the given platform with reindexed numbers."""
        filtered = [s for s in self._steps if s.applies_to(platform)]
        # Assign platform-local numbers
        for idx, s in enumerate(filtered, start=1):
            s.step_number = idx
        return filtered

    def get_by_name(self, name: str) -> Step | None:
        """Look up step by exact name."""
        for s in self._steps:
            if s.name == name:
                return s
        return None

    def clear(self) -> None:
        """Reset registry (mainly for testing)."""
        self._steps.clear()


registry = StepRegistry()


def step(
    name: str,
    description: str,
    platforms: Sequence[Platform] | None = None,
    requires_confirm: bool = True,
    default_confirm: bool = True,
    confirm_message: str | None = None,
) -> Callable[[StepFunc], StepFunc]:
    """Decorator to register a setup step handler."""

    def decorator(func: StepFunc) -> StepFunc:
        target_platforms = platforms if platforms is not None else [Platform.WINDOWS, Platform.MACOS, Platform.LINUX]
        s = Step(
            name=name,
            description=description,
            func=func,
            platforms=target_platforms,
            requires_confirm=requires_confirm,
            default_confirm=default_confirm,
            confirm_message=confirm_message,
        )
        registry.register(s)
        return func

    return decorator
