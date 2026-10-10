"""Type-soup gate: code smells that must not appear under src/.

Gated rules fail on any occurrence. Tracked rules are reported but never fail.
See docs/python-types.md.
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
from typing import Annotated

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
    }
)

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


@dataclass(frozen=True, slots=True)
class _RepoHealthConfig:
    ratchet: _RatchetConfig = field(default_factory=_RatchetConfig)


@dataclass(frozen=True, slots=True)
class _ToolConfig:
    repo_health: Annotated[_RepoHealthConfig, Field(alias="repo-health")] = field(default_factory=_RepoHealthConfig)


@dataclass(frozen=True, slots=True)
class _Pyproject:
    tool: _ToolConfig = field(default_factory=_ToolConfig)


@dataclass(slots=True)
class _Visitor(ast.NodeVisitor):
    aliases: dict[str, str]
    counts: Counter[Rule] = field(default_factory=Counter[Rule])

    def _name(self, node: ast.expr) -> str:
        """Dotted name with its first segment resolved through the module's imports."""
        head, _, rest = _dotted_name(node).partition(".")
        resolved = self.aliases.get(head, head)
        return f"{resolved}.{rest}" if rest else resolved

    def visit_FunctionDef(self, node: ast.FunctionDef) -> None:
        self._function(node)

    def visit_AsyncFunctionDef(self, node: ast.AsyncFunctionDef) -> None:
        self._function(node)

    def _function(self, node: ast.FunctionDef | ast.AsyncFunctionDef) -> None:
        args = node.args
        for arg in [*args.posonlyargs, *args.args, *args.kwonlyargs, args.vararg, args.kwarg]:
            if arg is not None:
                self._annotation(arg.annotation)
        self._annotation(node.returns)
        self.generic_visit(node)

    def visit_AnnAssign(self, node: ast.AnnAssign) -> None:
        self._annotation(node.annotation)
        self.generic_visit(node)

    def visit_TypeAlias(self, node: ast.TypeAlias) -> None:
        self._annotation(node.value)
        self.generic_visit(node)

    def visit_ClassDef(self, node: ast.ClassDef) -> None:
        if any(self._name(base) in {"NamedTuple", "typing.NamedTuple"} for base in node.bases):
            self.counts[Rule.FIXED_TUPLE] += 1
        self.generic_visit(node)

    def visit_Call(self, node: ast.Call) -> None:
        name = self._name(node.func)
        if name in {"cast", "typing.cast"}:
            self.counts[Rule.CAST] += 1
        elif name in {"getattr", "hasattr", "setattr"}:
            self.counts[Rule.GETATTR_FAMILY] += 1
        elif name in {"namedtuple", "collections.namedtuple", "NamedTuple", "typing.NamedTuple"}:
            self.counts[Rule.FIXED_TUPLE] += 1
        elif name == "json.loads":
            self.counts[Rule.JSON_LOADS] += 1
        elif name == "isinstance" and len(node.args) == 2 and _mentions_dict(node.args[1]):
            self.counts[Rule.ISINSTANCE_DICT] += 1
        elif isinstance(node.func, ast.Attribute) and node.func.attr == "get" and _is_str_constant(node.args[:1]):
            self.counts[Rule.STR_KEY_GET] += 1
        self.generic_visit(node)

    def visit_Subscript(self, node: ast.Subscript) -> None:
        is_literal = self._name(node.value) in {"Literal", "typing.Literal"}
        if not is_literal and isinstance(node.slice, ast.Constant) and isinstance(node.slice.value, str):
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


def count_source(source: str) -> Counter[Rule]:
    """Count every rule's occurrences in one module's source."""
    tree = ast.parse(source)
    visitor = _Visitor(_import_aliases(tree))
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


def measure(root: Path) -> RuleCounts:
    """Per-rule, per-file counts for every tracked Python file under src/."""
    result: RuleCounts = {rule: {} for rule in Rule}
    for path in _tracked_files(root):
        rel = path.relative_to(root).as_posix()
        for rule, n in count_source(path.read_text(encoding="utf-8")).items():
            if n:
                result[rule][rel] = n
    return result


def pragma_allowlist(pyproject: Path) -> frozenset[str]:
    """Paths under `[tool.repo-health.ratchet] pyright-pragma-allow` that may keep a file-level pyright pragma."""
    config = decode(_Pyproject, tomllib.loads(pyproject.read_text(encoding="utf-8")))
    return frozenset(config.tool.repo_health.ratchet.pyright_pragma_allow)


def violations(actual: RuleCounts, pragma_allow: frozenset[str] = frozenset()) -> tuple[Violation, ...]:
    """Every file with a gated occurrence, in rule then path order."""
    return tuple(
        Violation(rule, path, count)
        for rule in sorted(GATED)
        for path, count in sorted(actual.get(rule, {}).items())
        if count and not (rule is Rule.PYRIGHT_PRAGMA and path in pragma_allow)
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
    actual = measure(root)

    if report:
        _console.print(_totals_table(actual))

    found = violations(actual, pragma_allowlist(root / "pyproject.toml"))
    for v in found:
        _console.print(f"[red]{v.path}[/]: {v.count} {v.rule.value}")
    if found:
        _console.print("Remove them. See docs/python-types.md for the replacements.")
        sys.exit(1)
    _console.print("No gated type soup.")


def main() -> None:
    _app()
