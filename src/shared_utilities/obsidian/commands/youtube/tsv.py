"""Decode TSV ledger rows from ``csv.DictReader`` into typed records."""

from __future__ import annotations

from collections.abc import Mapping

from shared_utilities.typed_json import decode

type DictRow = Mapping[str | None, str | list[str] | None]


def decode_row[T](kind: type[T], row: DictRow) -> T:
    """Decode one ``DictReader`` row as ``kind``, keeping only named text cells.

    A short row's missing cells (``None``) and a long row's overflow (under the ``None`` key) are dropped, so
    ``kind``'s fields should all default.
    """
    return decode(kind, {key: value for key, value in row.items() if key is not None and isinstance(value, str)})
