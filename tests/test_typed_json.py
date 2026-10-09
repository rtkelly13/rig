"""The decode helpers every JSON boundary goes through."""

from __future__ import annotations

from dataclasses import dataclass

import pytest
from pydantic import ValidationError

from shared_utilities.typed_json import decode, decode_json, try_decode, try_decode_json


@dataclass(frozen=True, slots=True)
class _Point:
    x: int
    y: int


def test_decode_builds_the_record() -> None:
    assert decode(_Point, {"x": 1, "y": 2}) == _Point(1, 2)


def test_decode_raises_on_a_mismatch() -> None:
    with pytest.raises(ValidationError):
        decode(_Point, {"x": 1})


def test_try_decode_is_none_on_a_mismatch() -> None:
    assert try_decode(list[_Point], [{"x": 1}]) is None


def test_decode_json_parses_and_validates() -> None:
    assert decode_json(list[_Point], '[{"x": 1, "y": 2}]') == [_Point(1, 2)]


@pytest.mark.parametrize("text", ["not json", '{"x": 1}', ""])
def test_decode_json_raises_validation_error_for_bad_text_or_shape(text: str) -> None:
    with pytest.raises(ValidationError):
        decode_json(_Point, text)
    assert try_decode_json(_Point, text) is None
