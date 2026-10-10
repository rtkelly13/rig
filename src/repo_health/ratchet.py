"""Type-soup gate: code smells that must not appear under src/.

Gated rules fail on any occurrence outside the exemptions in `[tool.repo-health.ratchet]`. Tracked rules are
reported but never fail. See docs/python-types.md.
"""

from __future__ import annotations

import ast
import io
import re
import subprocess
import sys
import tokenize
import tomllib
from collections import Counter
from collections.abc import Iterator
from dataclasses import dataclass, field
from enum import StrEnum
from pathlib import Path
from typing import Annotated, override

import typer
from pydantic import Field, StrictStr
from rich.console import Console
from rich.table import Table

from shared_utilities.typed_json import decode

SOURCE_ROOT = "src"
LONG_MODULE_LINES = 800

_TYPE_IGNORE = re.compile(r"#\s*(type|pyright):\s*ignore")
_NOQA = re.compile(r"#\s*noqa\b", re.IGNORECASE)
_PYRIGHT_DIRECTIVE = re.compile(r"#\s*pyright:\s*(?P<body>.*)")
_RELAXED_MODES = frozenset({"basic", "standard", "off"})
_RELAXED_LEVELS = frozenset({"false", "none", "hint", "information", "warning"})

_app = typer.Typer(add_completion=False)
_console = Console()


class Rule(StrEnum):
    FIXED_TUPLE = "fixed-tuple"
    CAST = "cast"
    IGNORE_COMMENT = "ignore-comment"
    NOQA = "noqa"
    GETATTR_FAMILY = "getattr-family"
    LONG_MODULE = "long-module"
    STR_KEY_GET = "str-key-get"
    STR_KEY_SUBSCRIPT = "str-key-subscript"
    ISINSTANCE_DICT = "isinstance-dict"
    JSON_LOADS = "json-loads"
    YAML_LOAD = "yaml-load"
    PYRIGHT_PRAGMA = "pyright-pragma"


GATED: frozenset[Rule] = frozenset(
    {
        Rule.FIXED_TUPLE,
        Rule.CAST,
        Rule.IGNORE_COMMENT,
        Rule.NOQA,
        Rule.GETATTR_FAMILY,
        Rule.LONG_MODULE,
        Rule.PYRIGHT_PRAGMA,
        Rule.JSON_LOADS,
        Rule.YAML_LOAD,
    }
)

BOUNDARY_RULES: frozenset[Rule] = frozenset({Rule.JSON_LOADS, Rule.YAML_LOAD, Rule.ISINSTANCE_DICT})
"""Rules a designated boundary module may break: it is where raw parsed data is turned into typed shapes."""

_JSON_LOADERS = frozenset({"json.loads", "json.load"})
_YAML_LOADERS = frozenset(
    f"yaml.{name}"
    for name in (
        "load",
        "safe_load",
        "full_load",
        "unsafe_load",
        "load_all",
        "safe_load_all",
        "full_load_all",
        "unsafe_load_all",
    )
)
_ENVIRON = frozenset({"os.environ"})

type FileCounts = dict[str, int]
type RuleCounts = dict[Rule, FileCounts]


@dataclass(slots=True, frozen=True)
class Violation:
    rule: Rule
    path: str
    count: int


@dataclass(frozen=True, slots=True)
class _RatchetConfig:
    pyright_pragma_allow: Annotated[list[StrictStr], Field(alias="pyright-pragma-allow")] = field(
        default_factory=list[StrictStr]
    )
    boundary_modules: Annotated[list[StrictStr], Field(alias="boundary-modules")] = field(
        default_factory=list[StrictStr]
    )
    str_key_receivers: Annotated[list[StrictStr], Field(alias="str-key-receivers")] = field(
        default_factory=list[StrictStr]
    )


@dataclass(frozen=True, slots=True)
class _RepoHealthConfig:
    ratchet: _RatchetConfig = field(default_factory=_RatchetConfig)


@dataclass(frozen=True, slots=True)
class _ToolConfig:
    repo_health: Annotated[_RepoHealthConfig, Field(alias="repo-health")] = field(default_factory=_RepoHealthConfig)


@dataclass(frozen=True, slots=True)
class _Pyproject:
    tool: _ToolConfig = field(default_factory=_ToolConfig)


@dataclass(frozen=True, slots=True)
class RatchetConfig:
    """The exemptions under `[tool.repo-health.ratchet]` in pyproject.toml."""

    pyright_pragma_allow: frozenset[str] = frozenset()
    """Repo-relative paths that may keep a file-level pyright pragma."""
    boundary_modules: frozenset[str] = frozenset()
    """Repo-relative paths allowed to parse raw JSON/YAML and narrow it with `isinstance(x, dict)`."""
    str_key_receivers: frozenset[str] = frozenset()
    """Dotted receivers that are homogeneous string-keyed maps, not records; `*.attr` matches any `x.attr`."""


def load_config(pyproject: Path) -> RatchetConfig:
    """Read `[tool.repo-health.ratchet]`; a missing table means no exemptions."""
    raw = decode(_Pyproject, tomllib.loads(pyproject.read_text(encoding="utf-8"))).tool.repo_health.ratchet
    return RatchetConfig(
        frozenset(raw.pyright_pragma_allow), frozenset(raw.boundary_modules), frozenset(raw.str_key_receivers)
    )


@dataclass(slots=True)
class _Visitor(ast.NodeVisitor):
    aliases: dict[str, str]
    bindings: dict[str, frozenset[str]] = field(default_factory=dict[str, frozenset[str]])
    str_key_receivers: frozenset[str] = frozenset()
    counts: Counter[Rule] = field(default_factory=Counter[Rule])

    def _is_map_receiver(self, node: ast.expr) -> bool:
        """A receiver read by string key because it is a homogeneous map (the environment, or configured)."""
        name = self._name(node)
        if not name:
            return False
        if name in _ENVIRON or name in self.str_key_receivers:
            return True
        _, dot, attr = name.rpartition(".")
        return bool(dot) and f"*.{attr}" in self.str_key_receivers

    def _loader(self, node: ast.expr) -> bool:
        """Any reference counts, not just a call, so aliasing `json.loads` to a variable does not hide it.

        A local name imported more than once (say in two functions) is checked against every import that binds it.
        """
        head, _, rest = _dotted_name(node).partition(".")
        names = {f"{target}.{rest}" if rest else target for target in self.bindings.get(head, {head})}
        if names & _JSON_LOADERS:
            self.counts[Rule.JSON_LOADS] += 1
            return True
        if names & _YAML_LOADERS:
            self.counts[Rule.YAML_LOAD] += 1
            return True
        return False

    @override
    def visit_Name(self, node: ast.Name) -> None:
        self._loader(node)

    @override
    def visit_Attribute(self, node: ast.Attribute) -> None:
        if not self._loader(node):
            self.generic_visit(node)

    def _name(self, node: ast.expr) -> str:
        """Dotted name with its first segment resolved through the module's imports."""
        head, _, rest = _dotted_name(node).partition(".")
        resolved = self.aliases.get(head, head)
        return f"{resolved}.{rest}" if rest else resolved

    @override
    def visit_FunctionDef(self, node: ast.FunctionDef) -> None:
        self._function(node)

    @override
    def visit_AsyncFunctionDef(self, node: ast.AsyncFunctionDef) -> None:
        self._function(node)

    def _function(self, node: ast.FunctionDef | ast.AsyncFunctionDef) -> None:
        args = node.args
        for arg in [*args.posonlyargs, *args.args, *args.kwonlyargs, args.vararg, args.kwarg]:
            if arg is not None:
                self._annotation(arg.annotation)
        self._annotation(node.returns)
        self.generic_visit(node)

    @override
    def visit_AnnAssign(self, node: ast.AnnAssign) -> None:
        self._annotation(node.annotation)
        self.generic_visit(node)

    @override
    def visit_TypeAlias(self, node: ast.TypeAlias) -> None:
        self._annotation(node.value)
        self.generic_visit(node)

    @override
    def visit_ClassDef(self, node: ast.ClassDef) -> None:
        if any(self._name(base) in {"NamedTuple", "typing.NamedTuple"} for base in node.bases):
            self.counts[Rule.FIXED_TUPLE] += 1
        self.generic_visit(node)

    @override
    def visit_Call(self, node: ast.Call) -> None:
        name = self._name(node.func)
        if name in {"cast", "typing.cast"}:
            self.counts[Rule.CAST] += 1
        elif name in {"getattr", "hasattr", "setattr"}:
            self.counts[Rule.GETATTR_FAMILY] += 1
        elif name in {"namedtuple", "collections.namedtuple", "NamedTuple", "typing.NamedTuple"}:
            self.counts[Rule.FIXED_TUPLE] += 1
        elif name == "isinstance" and len(node.args) == 2 and _mentions_dict(node.args[1]):
            self.counts[Rule.ISINSTANCE_DICT] += 1
        elif (
            isinstance(node.func, ast.Attribute)
            and node.func.attr == "get"
            and _is_str_constant(node.args[:1])
            and not self._is_map_receiver(node.func.value)
        ):
            self.counts[Rule.STR_KEY_GET] += 1
        self.generic_visit(node)

    @override
    def visit_Subscript(self, node: ast.Subscript) -> None:
        """Only reads count: a write such as `out["k"] = v` builds a payload rather than consuming a record."""
        is_read = isinstance(node.ctx, ast.Load)
        is_literal = self._name(node.value) in {"Literal", "typing.Literal"}
        is_str_key = isinstance(node.slice, ast.Constant) and isinstance(node.slice.value, str)
        if is_read and is_str_key and not is_literal and not self._is_map_receiver(node.value):
            self.counts[Rule.STR_KEY_SUBSCRIPT] += 1
        self.generic_visit(node)

    def _annotation(self, node: ast.expr | None) -> None:
        if node is None:
            return
        for sub in ast.walk(node):
            if isinstance(sub, ast.Constant) and isinstance(sub.value, str):
                self._annotation(_parse_quoted(sub.value))
            elif self._is_fixed_tuple(sub):
                self.counts[Rule.FIXED_TUPLE] += 1

    def _is_fixed_tuple(self, node: ast.AST) -> bool:
        """`tuple[A, B]` and `Tuple[A]` are shapes; `tuple[T, ...]` is a sequence and allowed."""
        if not isinstance(node, ast.Subscript):
            return False
        if self._name(node.value) not in {"tuple", "Tuple", "typing.Tuple"}:
            return False
        elts = node.slice.elts if isinstance(node.slice, ast.Tuple) else [node.slice]
        is_homogeneous = len(elts) == 2 and isinstance(elts[1], ast.Constant) and elts[1].value is Ellipsis
        return not is_homogeneous


def _parse_quoted(annotation: str) -> ast.expr | None:
    try:
        return ast.parse(annotation, mode="eval").body
    except SyntaxError:
        return None


def _import_bindings(tree: ast.Module) -> dict[str, frozenset[str]]:
    """Every fully qualified name each locally bound import name refers to, across all scopes."""
    bindings: dict[str, set[str]] = {}
    for node in ast.walk(tree):
        if isinstance(node, ast.Import):
            for alias in node.names:
                bindings.setdefault(alias.asname or alias.name.partition(".")[0], set[str]()).add(
                    alias.name if alias.asname else alias.name.partition(".")[0]
                )
        elif isinstance(node, ast.ImportFrom) and node.module and not node.level:
            for alias in node.names:
                bindings.setdefault(alias.asname or alias.name, set[str]()).add(f"{node.module}.{alias.name}")
    return {name: frozenset(targets) for name, targets in bindings.items()}


def _import_aliases(tree: ast.Module) -> dict[str, str]:
    """Map each locally bound import name to the fully qualified name it refers to."""
    aliases: dict[str, str] = {}
    for node in ast.walk(tree):
        if isinstance(node, ast.Import):
            for alias in node.names:
                if alias.asname:
                    aliases[alias.asname] = alias.name
        elif isinstance(node, ast.ImportFrom) and node.module and not node.level:
            for alias in node.names:
                aliases[alias.asname or alias.name] = f"{node.module}.{alias.name}"
    return aliases


def _dotted_name(node: ast.expr) -> str:
    if isinstance(node, ast.Name):
        return node.id
    if isinstance(node, ast.Attribute):
        prefix = _dotted_name(node.value)
        return f"{prefix}.{node.attr}" if prefix else ""
    return ""


def _is_str_constant(args: list[ast.expr]) -> bool:
    return bool(args) and isinstance(args[0], ast.Constant) and isinstance(args[0].value, str)


def _mentions_dict(node: ast.expr) -> bool:
    if isinstance(node, ast.Tuple):
        return any(_mentions_dict(elt) for elt in node.elts)
    return _dotted_name(node) == "dict"


def _comments(source: str) -> Iterator[tokenize.TokenInfo]:
    try:
        for tok in tokenize.generate_tokens(io.StringIO(source).readline):
            if tok.type == tokenize.COMMENT:
                yield tok
    except (tokenize.TokenError, SyntaxError):
        return


def _relaxes_checking(comment: tokenize.TokenInfo) -> bool:
    """A file-level `# pyright:` directive that switches a mode down or a rule off; `# pyright: ignore` is not one."""
    match = _PYRIGHT_DIRECTIVE.match(comment.string)
    if match is None or comment.line[: comment.start[1]].strip():
        return False
    for item in match.group("body").split(","):
        name, eq, level = (part.strip().lower() for part in item.partition("="))
        if (not eq and name in _RELAXED_MODES) or (eq and level in _RELAXED_LEVELS):
            return True
    return False


def count_source(source: str, str_key_receivers: frozenset[str] = frozenset()) -> Counter[Rule]:
    """Count every rule's occurrences in one module's source."""
    tree = ast.parse(source)
    visitor = _Visitor(_import_aliases(tree), _import_bindings(tree), str_key_receivers)
    visitor.visit(tree)
    counts = visitor.counts
    for comment in _comments(source):
        if _TYPE_IGNORE.search(comment.string):
            counts[Rule.IGNORE_COMMENT] += 1
        elif _relaxes_checking(comment):
            counts[Rule.PYRIGHT_PRAGMA] += 1
        if _NOQA.search(comment.string):
            counts[Rule.NOQA] += 1
    if len(source.splitlines()) > LONG_MODULE_LINES:
        counts[Rule.LONG_MODULE] = 1
    return counts


def _tracked_files(root: Path) -> list[Path]:
    r = subprocess.run(
        ["git", "ls-files", "--", f"{SOURCE_ROOT}/*.py"], capture_output=True, text=True, cwd=root, check=True
    )
    return [root / line for line in r.stdout.splitlines() if line]


def measure(root: Path, config: RatchetConfig | None = None) -> RuleCounts:
    """Per-rule, per-file counts for every tracked Python file under src/."""
    receivers = config.str_key_receivers if config else frozenset[str]()
    result: RuleCounts = {rule: {} for rule in Rule}
    for path in _tracked_files(root):
        rel = path.relative_to(root).as_posix()
        for rule, n in count_source(path.read_text(encoding="utf-8"), receivers).items():
            if n:
                result[rule][rel] = n
    return result


def _exempt(rule: Rule, path: str, config: RatchetConfig) -> bool:
    if rule is Rule.PYRIGHT_PRAGMA:
        return path in config.pyright_pragma_allow
    return rule in BOUNDARY_RULES and path in config.boundary_modules


def violations(actual: RuleCounts, config: RatchetConfig | None = None) -> tuple[Violation, ...]:
    """Every file with a gated, unexempted occurrence, in rule then path order."""
    exemptions = config or RatchetConfig()
    return tuple(
        Violation(rule, path, count)
        for rule in sorted(GATED)
        for path, count in sorted(actual.get(rule, {}).items())
        if count and not _exempt(rule, path, exemptions)
    )


def _repo_root() -> Path:
    r = subprocess.run(["git", "rev-parse", "--show-toplevel"], capture_output=True, text=True, check=True)
    return Path(r.stdout.strip())


def _totals_table(actual: RuleCounts) -> Table:
    table = Table(title="Type-soup gate")
    table.add_column("Rule")
    table.add_column("Gate")
    table.add_column("Now", justify="right")
    for rule in Rule:
        table.add_row(rule.value, "gated" if rule in GATED else "tracked", str(sum(actual[rule].values())))
    return table


@_app.command()
def ratchet(
    report: bool = typer.Option(False, "--report", help="Print totals for every rule."),
) -> None:
    """Fail if any gated code smell appears under src/."""
    root = _repo_root()
    config = load_config(root / "pyproject.toml")
    actual = measure(root, config)

    if report:
        _console.print(_totals_table(actual))

    found = violations(actual, config)
    for v in found:
        _console.print(f"[red]{v.path}[/]: {v.count} {v.rule.value}")
    if found:
        _console.print("Remove them. See docs/python-types.md for the replacements.")
        sys.exit(1)
    _console.print("No gated type soup.")


def main() -> None:
    _app()
