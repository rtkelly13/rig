from __future__ import annotations

import textwrap

import pytest

from repo_health.ratchet import Rule, count_source, violations

pytestmark = pytest.mark.ci


def _count(source: str) -> dict[Rule, int]:
    return dict(count_source(textwrap.dedent(source)))


def test_fixed_tuples_in_annotations_are_counted() -> None:
    counts = _count(
        """
        from typing import Tuple

        def f(a: tuple[int, str], b: list[tuple[str, str]]) -> Tuple[int]: ...
        x: dict[tuple[int, int], str] = {}
        type Pair = tuple[str, str]
        """
    )
    assert counts[Rule.FIXED_TUPLE] == 5


def test_homogeneous_tuples_and_runtime_tuples_are_allowed() -> None:
    counts = _count(
        """
        def f(items: tuple[str, ...]) -> tuple[int, ...]:
            pair = (1, 2)
            return pair
        """
    )
    assert counts.get(Rule.FIXED_TUPLE, 0) == 0


def test_named_tuples_are_counted() -> None:
    counts = _count(
        """
        from collections import namedtuple
        from typing import NamedTuple

        class Point(NamedTuple):
            x: int

        Pair = namedtuple("Pair", "a b")
        """
    )
    assert counts[Rule.FIXED_TUPLE] == 2


def test_casts_comments_and_reflection_are_counted() -> None:
    counts = _count(
        """
        import typing
        from typing import cast

        a = cast(int, 1)  # type: ignore[misc]
        b = typing.cast(str, "")  # pyright: ignore[reportUnknownMemberType]
        c = getattr(a, "x", None)  # noqa: B009
        hasattr(a, "y")
        """
    )
    assert counts[Rule.CAST] == 2
    assert counts[Rule.IGNORE_COMMENT] == 2
    assert counts[Rule.NOQA] == 1
    assert counts[Rule.GETATTR_FAMILY] == 2


def test_string_key_access_is_tracked_but_literal_is_not() -> None:
    counts = _count(
        """
        import json
        from typing import Literal

        row = json.loads("{}")
        mode: Literal["fast"] = "fast"
        title = row["title"]
        gid = row.get("gid")
        if isinstance(row, (list, dict)):
            pass
        """
    )
    assert counts[Rule.STR_KEY_SUBSCRIPT] == 1
    assert counts[Rule.STR_KEY_GET] == 1
    assert counts[Rule.ISINSTANCE_DICT] == 1
    assert counts[Rule.JSON_LOADS] == 1


def test_aliased_imports_and_quoted_annotations_are_counted() -> None:
    counts = _count(
        """
        import typing as t
        from collections import namedtuple as nt
        from typing import Tuple as T, cast as type_cast

        a = type_cast(int, 1)
        b = t.cast(str, "")
        Pair = nt("Pair", "a b")
        def f(x: "tuple[int, str]", y: "list[T[int]]") -> t.Tuple[int, int]: ...
        """
    )
    assert counts[Rule.CAST] == 2
    assert counts[Rule.FIXED_TUPLE] == 4


def test_long_module_counts_once() -> None:
    assert _count("x = 1\n" * 801)[Rule.LONG_MODULE] == 1
    assert _count("x = 1\n" * 800 + "x = 1")[Rule.LONG_MODULE] == 1
    assert _count("x = 1\n" * 800).get(Rule.LONG_MODULE, 0) == 0


def test_any_gated_occurrence_is_a_violation() -> None:
    found = violations({Rule.CAST: {"b.py": 1, "a.py": 2, "c.py": 0}})
    assert [(v.rule, v.path, v.count) for v in found] == [(Rule.CAST, "a.py", 2), (Rule.CAST, "b.py", 1)]


def test_tracked_rules_never_gate() -> None:
    assert violations({Rule.STR_KEY_GET: {"a.py": 50}}) == ()
