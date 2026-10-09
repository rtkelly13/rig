"""Decode parsed JSON into typed shapes at the boundary, instead of casting it."""

from __future__ import annotations

from functools import cache

from pydantic import TypeAdapter, ValidationError

type JsonValue = str | int | float | bool | None | list[JsonValue] | dict[str, JsonValue]
type JsonObject = dict[str, JsonValue]


@cache
def _adapter[T](kind: type[T]) -> TypeAdapter[T]:
    return TypeAdapter(kind)


def decode[T](kind: type[T], value: object) -> T:
    """Validate ``value`` as ``kind``, raising ``pydantic.ValidationError`` (a ``ValueError``) when it does not fit."""
    return _adapter(kind).validate_python(value)


def try_decode[T](kind: type[T], value: object) -> T | None:
    """Validate ``value`` as ``kind``, or ``None`` when it does not fit."""
    try:
        return decode(kind, value)
    except ValidationError:
        return None


def decode_json[T](kind: type[T], text: str | bytes) -> T:
    """Parse and validate JSON ``text`` as ``kind``; malformed JSON raises ``ValidationError`` too."""
    return _adapter(kind).validate_json(text)


def try_decode_json[T](kind: type[T], text: str | bytes) -> T | None:
    """Parse and validate JSON ``text`` as ``kind``, or ``None`` when it is malformed or does not fit."""
    try:
        return decode_json(kind, text)
    except ValidationError:
        return None
