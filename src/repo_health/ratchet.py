"""Type-soup ratchet: per-file counts of code smells that may only go down.

Gated rules fail when any file's count rises above the committed baseline, and
when the baseline is looser than the code (so a fix is locked in by the PR that
makes it). Tracked rules are reported but never fail. See docs/python-types.md.
"""

from __future__ import annotations

import ast
import io
import json
import re
import subprocess
import sys
import tokenize
from collections import Counter
from collections.abc import Iterator
from dataclasses import dataclass, field
from enum import StrEnum
from pathlib import Path

import typer
from rich.console import Console
from rich.table import Table

BASELINE_FILE = "ratchet-baseline.json"
SOURCE_ROOT = "src"
LONG_MODULE_LINES = 800

_TYPE_IGNORE = re.compile(r"#\s*(type|pyright):\s*ignore")
_NOQA = re.compile(r"#\s*noqa\b", re.IGNORECASE)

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


GATED: frozenset[Rule] = frozenset(
    {Rule.FIXED_TUPLE, Rule.CAST, Rule.IGNORE_COMMENT, Rule.NOQA, Rule.GETATTR_FAMILY, Rule.LONG_MODULE}
)

type FileCounts = dict[str, int]
type RuleCounts = dict[Rule, FileCounts]


@dataclass(slots=True, frozen=True)
class Violation:
    rule: Rule
    path: str
    baseline: int
    actual: int


@dataclass(slots=True, frozen=True)
class Comparison:
    regressions: tuple[Violation, ...]
    stale: tuple[Violation, ...]

    @property
    def passed(self) -> bool:
        return not self.regressions and not self.stale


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


def _comments(source: str) -> Iterator[str]:
    try:
        for tok in tokenize.generate_tokens(io.StringIO(source).readline):
            if tok.type == tokenize.COMMENT:
                yield tok.string
    except (tokenize.TokenError, SyntaxError):
        return


def count_source(source: str) -> Counter[Rule]:
    """Count every rule's occurrences in one module's source."""
    tree = ast.parse(source)
    visitor = _Visitor(_import_aliases(tree))
    visitor.visit(tree)
    counts = visitor.counts
    for comment in _comments(source):
        if _TYPE_IGNORE.search(comment):
            counts[Rule.IGNORE_COMMENT] += 1
        if _NOQA.search(comment):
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


def load_baseline(path: Path) -> RuleCounts:
    raw: dict[str, dict[str, int]] = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}
    return {rule: dict(raw.get(rule.value, {})) for rule in GATED}


def dump_baseline(counts: RuleCounts) -> str:
    gated = {rule.value: dict(sorted(counts[rule].items())) for rule in sorted(GATED)}
    return json.dumps(gated, indent=2) + "\n"


def compare(baseline: RuleCounts, actual: RuleCounts) -> Comparison:
    regressions: list[Violation] = []
    stale: list[Violation] = []
    for rule in sorted(GATED):
        files = baseline.get(rule, {}).keys() | actual.get(rule, {}).keys()
        for path in sorted(files):
            was = baseline.get(rule, {}).get(path, 0)
            now = actual.get(rule, {}).get(path, 0)
            if now > was:
                regressions.append(Violation(rule, path, was, now))
            elif now < was:
                stale.append(Violation(rule, path, was, now))
    return Comparison(tuple(regressions), tuple(stale))


def _repo_root() -> Path:
    r = subprocess.run(["git", "rev-parse", "--show-toplevel"], capture_output=True, text=True, check=True)
    return Path(r.stdout.strip())


def _totals_table(baseline: RuleCounts, actual: RuleCounts) -> Table:
    table = Table(title="Type-soup ratchet")
    table.add_column("Rule")
    table.add_column("Gate")
    table.add_column("Baseline", justify="right")
    table.add_column("Now", justify="right")
    for rule in Rule:
        gated = rule in GATED
        was = str(sum(baseline.get(rule, {}).values())) if gated else ""
        table.add_row(rule.value, "gated" if gated else "tracked", was, str(sum(actual[rule].values())))
    return table


@_app.command()
def ratchet(
    update: bool = typer.Option(False, "--update", help="Rewrite the baseline to match the code."),
    report: bool = typer.Option(False, "--report", help="Print totals for every rule."),
) -> None:
    """Fail if any gated code-smell count rose above, or fell below, the committed baseline."""
    root = _repo_root()
    baseline_path = root / BASELINE_FILE
    baseline = load_baseline(baseline_path)
    actual = measure(root)

    if report:
        _console.print(_totals_table(baseline, actual))

    if update:
        baseline_path.write_text(dump_baseline(actual), encoding="utf-8", newline="\n")
        _console.print(f"Wrote {BASELINE_FILE}")
        return

    result = compare(baseline, actual)
    for v in result.regressions:
        _console.print(f"[red]{v.path}[/]: {v.rule.value} rose from {v.baseline} to {v.actual}")
    for v in result.stale:
        _console.print(f"[yellow]{v.path}[/]: {v.rule.value} fell from {v.baseline} to {v.actual}")
    if result.regressions:
        _console.print("Remove the new occurrences. See docs/python-types.md for the replacements.")
    if result.stale:
        _console.print("Lock in the improvement: run `uv run ratchet --update` and commit the baseline.")
    if not result.passed:
        sys.exit(1)
    _console.print("Ratchet holds.")


def main() -> None:
    _app()
