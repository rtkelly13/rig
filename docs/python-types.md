# Python types: named shapes only

Every data shape in `src/` gets a named class. Anonymous dicts and positional tuples are being burned down. CI blocks
new fixed tuples, `NamedTuple`, explicit `Any` (including `dict[str, Any]`) and the other gated rules below. Untyped
dict records read by string key are only tracked in the report for now, so review has to catch those. The full plan, with the starting counts and hotspots, is the
[Shared-Utilities Type Soup](https://claude.ai/artifact/V1Cr9kS5J1PwFDkfFCcNde) page.

## Banned

- `dict[str, Any]`, `Mapping[str, Any]`, and bare `dict` or `list` used as a record.
- Fixed-length tuples in any annotation: `tuple[A, B]`, `-> tuple[X, Y]`, `list[tuple[str, int]]`, tuple dict keys.
- `NamedTuple` and `namedtuple`. They still allow positional unpacking and index access.
- Explicit `Any` outside a boundary module.
- Reading records by string key (`row["title"]`, `.get("gid")`) past the boundary that decodes the data.

## Allowed

- `@dataclass(slots=True, frozen=True)` for every record and every multi-value return. This is the default.

- A typed decode at each I/O boundary (`gh` JSON, YAML config, SQL rows, Win32 calls) that turns raw data into those
  classes. Use pydantic's `TypeAdapter`, which validates straight into plain dataclasses:

  ```python
  _POLICY = TypeAdapter(PolicyConfig)
  policy = _POLICY.validate_python(yaml.safe_load(text))
  ```

- `tuple[T, ...]` as an immutable sequence of one type. Frozen dataclass fields need it.

- Dicts with a real key and value type: `dict[TrackId, list[Track]]`. A frozen dataclass is hashable, so it can
  replace a tuple key.

- A recursive `JsonValue` alias for payloads that really are free-form and passed through unchanged.

## How CI enforces it

| Gate | Covers | Baseline |
| --- | --- | --- |
| basedpyright `reportExplicitAny` | every explicit `Any`, including `dict[str, Any]` | `.basedpyright/baseline.json` |
| `uv run ratchet` | fixed tuples, `NamedTuple`, `cast()`, ignore comments, `noqa`, `getattr`/`hasattr`/`setattr`, modules over 800 lines | `ratchet-baseline.json` |
| ruff `BLE001` | `except Exception` | burndown entries in `[tool.ruff.lint.per-file-ignores]` |
| ruff `DTZ`, `S602`, `PGH004` | naive datetimes, `shell=True`, blanket `noqa` | none; already at zero |

The ratchet also reports string-key reads, `isinstance(x, dict)` and `json.loads` with `uv run ratchet --report`.
Those are tracked, not gated. They fall as boundaries get typed.

A file's count may never rise. When a PR lowers a count, lock it in:

```bash
uv run basedpyright --writebaseline
uv run ratchet --update
```

`uv run ratchet` fails on a baseline that is looser than the code, so the improvement has to be committed with the
change that made it. Moving code between files can raise one file's count while lowering another's. Regenerate the
baseline in that PR; the diff shows what moved.

Remove a file's `BLE001` entry from `per-file-ignores` once it no longer catches bare `Exception`.
