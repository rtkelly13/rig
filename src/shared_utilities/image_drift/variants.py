"""Shared variant-resolution contract for brand mark builder modules.

Every builder declares a `VARIANTS` mapping and a `DEFAULT_VARIANT`. Before this
module existed each builder handled an unrecognised variant differently: one fell
back to its default silently, one branched on a single hardcoded key, and one
accepted the argument and discarded it entirely -- so asking for a favicon
returned the full master and the favicon was shipped as a scaled-down logo.

A silent fallback is a wrong answer wearing the shape of a right one. Resolution
therefore raises, and callers that want a default pass `None`.
"""

from __future__ import annotations

from collections.abc import Mapping
from typing import Any


class UnknownVariantError(ValueError):
    """Raised when a builder is asked for a variant it does not declare."""


def resolve_variant(variant: str | None, variants: Mapping[str, Any], default: str) -> str:
    """Resolve a requested variant key against a builder's declared variants.

    Args:
        variant: The requested key, or None to take the builder's default.
        variants: The builder's `VARIANTS` mapping.
        default: The builder's `DEFAULT_VARIANT` key.

    Returns:
        The resolved variant key, guaranteed to be present in `variants`.

    Raises:
        UnknownVariantError: If `variant` is not declared, or if `default` is
            itself not declared (a builder-definition bug worth failing loudly).
    """
    chosen = default if variant is None else variant
    if chosen not in variants:
        known = ", ".join(sorted(variants))
        raise UnknownVariantError(f"Unknown variant {chosen!r}. Declared variants: {known}")
    return chosen
