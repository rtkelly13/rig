"""Orca's project sidebar, held to the layout `managed-projects.json` declares.

Each managed project may carry `"orca": {"group": "personal/knowledge"}`: the
group, and any subgroups, it belongs under in Orca. Groups are `/`-joined
names from the top. A top-level group is normally Orca's folder-scan group
for a code-root folder (`~/code/rtkelly-labs`), and its subgroups are the
ones made by hand. `"group": ""` puts a project at the top level, in no
group. A project without the field is not meant to be in Orca.

| kind | what it means | `--apply` |
|---|---|---|
| `unregistered` | declared and cloned, but not in Orca | registers it, then moves it |
| `wrong-group` | in Orca, but under another group or none | moves it |
| `missing-group` | a declared group Orca does not have | creates it |
| `undeclared` | in Orca, but its managed-projects entry has no `orca.group` | nothing: a config fix |
| `unmanaged` | in Orca, owned by an estate account, not in managed-projects | nothing: a config fix |
| `stale` | in Orca, but its folder is gone | nothing |
| `no-clone` | declared, but neither in Orca nor cloned where its group expects | nothing |

Only the personal estate counts (`ESTATE_OWNERS`). Work repos keep their
hand-made Orca layout, and the audit never reports them.

Orca's state is read, and changed, through the running app's runtime API
(`orca_runtime`), the same one its CLI and mobile app use.
"""

from __future__ import annotations

import pathlib
from collections.abc import Callable, Iterable
from dataclasses import dataclass, field
from enum import StrEnum

from shared_utilities.estate.orca_runtime import Group, OrcaRuntime, Remote, Repo
from shared_utilities.typed_json import decode_json
from shared_utilities.workspace.packages import repo_slug

#: GitHub accounts whose repos make up the personal estate (lowercase).
ESTATE_OWNERS = frozenset({"rtkelly13", "rtkelly-labs", "resultful"})
DEFAULT_CODE_ROOT = pathlib.Path.home() / "code"


class Kind(StrEnum):
    UNREGISTERED = "unregistered"
    WRONG_GROUP = "wrong-group"
    MISSING_GROUP = "missing-group"
    UNDECLARED = "undeclared"
    UNMANAGED = "unmanaged"
    STALE = "stale"
    NO_CLONE = "no-clone"


#: The kinds `--apply` can close by itself.
APPLIABLE = frozenset({Kind.UNREGISTERED, Kind.WRONG_GROUP, Kind.MISSING_GROUP})


@dataclass(frozen=True, slots=True)
class Finding:
    """One way Orca differs from the declared layout, and how to close the gap."""

    kind: str
    repo: str
    path: str
    reason: str
    suggested_action: str
    #: A command that carries out the action, or "" when it is a config fix.
    command: str


# ---------------------------------------------------------------- the declared layout


@dataclass(frozen=True, slots=True)
class _Placement:
    #: `/`-joined group path; "" for the top level.
    group: str = ""


@dataclass(frozen=True, slots=True)
class _Entry:
    name: str
    repo: str
    enabled: bool = True
    orca: _Placement | None = None


@dataclass(frozen=True, slots=True)
class _Managed:
    projects: tuple[_Entry, ...] = ()


@dataclass(frozen=True, slots=True)
class Declared:
    """A managed project's place in Orca: a group path, "" for the top level, None for not in Orca."""

    name: str
    repo: str
    #: `owner/name` as written in the repo URL.
    slug: str
    group: str | None


def load_declared(config: pathlib.Path) -> list[Declared]:
    """The enabled GitHub projects in *config*. A malformed file raises `ValueError`."""
    managed = decode_json(_Managed, config.read_text(encoding="utf-8"))
    declared: list[Declared] = []
    for entry in managed.projects:
        slug = repo_slug(entry.repo)
        if entry.enabled and slug is not None:
            group = entry.orca.group.strip("/") if entry.orca else None
            declared.append(Declared(entry.name, entry.repo, slug, group))
    return declared


# ---------------------------------------------------------------- Orca's state


@dataclass(frozen=True, slots=True)
class Registration:
    """A repo registered in Orca."""

    id: str
    name: str
    path: pathlib.Path
    #: `owner/name` from the remote, lowercase; None for a folder without a GitHub remote.
    slug: str | None
    group_id: str | None


def _slug_of(remote: Remote | None) -> str | None:
    key = remote.canonical_key if remote else None
    if not key or not key.lower().startswith("github.com/"):
        return None
    return key[len("github.com/") :].lower()


def registration(repo: Repo) -> Registration:
    path = pathlib.Path(repo.path)
    return Registration(repo.id, repo.display_name or path.name, path, _slug_of(repo.remote), repo.group_id)


@dataclass(frozen=True, slots=True)
class Groups:
    """Orca's project groups, addressed by their `/`-joined path."""

    rows: tuple[Group, ...]
    _by_id: dict[str, Group] = field(init=False, repr=False)

    def __post_init__(self) -> None:
        object.__setattr__(self, "_by_id", {row.id: row for row in self.rows})

    def path_of(self, group_id: str | None) -> str | None:
        """The group's path, or None for no group or one Orca no longer has."""
        names: list[str] = []
        seen: set[str] = set()
        current = group_id
        while current is not None and current not in seen:
            row = self._by_id.get(current)
            if row is None:
                return None
            seen.add(current)
            names.append(row.name)
            current = row.parent_id
        return "/".join(reversed(names)) or None

    def id_of(self, path: str) -> str | None:
        return next((row.id for row in self.rows if self.path_of(row.id) == path), None)

    def has(self, path: str) -> bool:
        return self.id_of(path) is not None

    def folder(self, top: str) -> pathlib.Path | None:
        """The code-root folder a top-level group was scanned from."""
        for row in self.rows:
            if row.parent_id is None and row.name == top and row.parent_path:
                return pathlib.Path(row.parent_path)
        return None


@dataclass(frozen=True, slots=True)
class Snapshot:
    """What Orca holds right now."""

    registrations: tuple[Registration, ...]
    groups: Groups


def snapshot(runtime: OrcaRuntime) -> Snapshot:
    return Snapshot(tuple(registration(r) for r in runtime.repos()), Groups(runtime.groups()))


# ---------------------------------------------------------------- the comparison


def expected_clone(project: Declared, groups: Groups, code_root: pathlib.Path) -> pathlib.Path:
    """Where a declared project's clone belongs: its top group's folder, then its repo name.

    A top-level project has no group folder, so the first code-root folder holding
    a clone of that name wins, or the code root itself when none does.
    """
    name = project.slug.split("/", maxsplit=1)[-1]
    top = (project.group or "").split("/", maxsplit=1)[0]
    if top:
        return (groups.folder(top) or code_root / top) / name
    candidates = sorted(child / name for child in code_root.iterdir() if child.is_dir()) if code_root.is_dir() else []
    return next((c for c in candidates if c.is_dir()), code_root / name)


@dataclass(slots=True)
class _Audit:
    groups: Groups
    code_root: pathlib.Path
    exists: Callable[[pathlib.Path], bool]
    findings: list[Finding] = field(default_factory=list[Finding])
    missing: set[str] = field(default_factory=set[str])

    def add(self, kind: Kind, repo: str, path: pathlib.Path | str, reason: str, action: str, command: str = "") -> None:
        shown = path.as_posix() if isinstance(path, pathlib.Path) else path
        self.findings.append(Finding(kind.value, repo, shown, reason, action, command))

    def declared(self, project: Declared, found: Registration | None) -> None:
        group = project.group
        if group is None:
            if found is not None:
                self.add(
                    Kind.UNDECLARED,
                    project.name,
                    found.path,
                    "in Orca, but managed-projects.json gives it no orca.group",
                    'add "orca": {"group": ...} to its managed-projects.json entry',
                )
            return
        where = group or "the top level"
        if group and not self.groups.has(group) and group not in self.missing:
            self.missing.add(group)
            self.add(Kind.MISSING_GROUP, group, group, f"Orca has no group {group}", "create it", "estate orca --apply")
        if found is None:
            clone = expected_clone(project, self.groups, self.code_root)
            if self.exists(clone):
                self.add(
                    Kind.UNREGISTERED,
                    project.name,
                    clone,
                    "cloned, but not in Orca",
                    f"register it and move it to {where}",
                    "estate orca --apply",
                )
            else:
                self.add(
                    Kind.NO_CLONE,
                    project.name,
                    clone,
                    "neither in Orca nor cloned where its group expects",
                    "clone it, then run estate orca --apply",
                    f"git clone {project.repo} {clone.as_posix()}",
                )
            return
        if not self.exists(found.path):
            self.add(
                Kind.STALE,
                project.name,
                found.path,
                "registered in Orca, but the folder is gone",
                "remove it from Orca, or clone it back",
            )
            return
        actual = self.groups.path_of(found.group_id) or ""
        if actual != group:
            self.add(
                Kind.WRONG_GROUP,
                project.name,
                found.path,
                f"under {actual or 'no group'}, declared {where}",
                f"move it to {where}",
                "estate orca --apply",
            )


def audit(
    declared: Iterable[Declared],
    state: Snapshot,
    *,
    code_root: pathlib.Path = DEFAULT_CODE_ROOT,
    exists: Callable[[pathlib.Path], bool] = pathlib.Path.is_dir,
) -> list[Finding]:
    """Every difference between the declared layout and Orca, in managed-projects order."""
    by_slug = {r.slug: r for r in state.registrations if r.slug is not None}
    run = _Audit(state.groups, code_root, exists)
    known: set[str] = set()
    for project in declared:
        slug = project.slug.lower()
        known.add(slug)
        run.declared(project, by_slug.get(slug))
    for slug, found in sorted(by_slug.items()):
        if slug not in known and slug.split("/", maxsplit=1)[0] in ESTATE_OWNERS:
            run.add(
                Kind.UNMANAGED,
                found.name,
                found.path,
                f"in Orca, but {slug} is not in managed-projects.json",
                "add it to managed-projects.json with an orca.group, or remove it from Orca",
            )
    return run.findings


# ---------------------------------------------------------------- applying it


def _ensure_group(runtime: OrcaRuntime, groups: Groups, path: str, log: Callable[[str], None]) -> Groups:
    """Create each missing segment of *path*, parents first; return the groups afterwards."""
    parent_id: str | None = None
    names = path.split("/")
    for depth in range(1, len(names) + 1):
        prefix = "/".join(names[:depth])
        existing = groups.id_of(prefix)
        if existing is None:
            created = runtime.create_group(names[depth - 1], parent_id)
            groups = Groups((*groups.rows, created))
            log(f"created group {prefix}")
            existing = created.id
        parent_id = existing
    return groups


def apply(
    runtime: OrcaRuntime,
    declared: Iterable[Declared],
    *,
    code_root: pathlib.Path = DEFAULT_CODE_ROOT,
    exists: Callable[[pathlib.Path], bool] = pathlib.Path.is_dir,
    log: Callable[[str], None] = lambda _line: None,
) -> None:
    """Register, create groups and move projects until Orca matches what can be matched.

    Top-level projects move last, so each lands at the bottom of the top level.
    Config fixes (`undeclared`, `unmanaged`), stale registrations and missing
    clones are left for a human.
    """
    projects = list(declared)
    state = snapshot(runtime)
    for finding in audit(projects, state, code_root=code_root, exists=exists):
        if finding.kind == Kind.UNREGISTERED:
            _ = runtime.add_repo(pathlib.Path(finding.path))
            log(f"registered {finding.repo}")

    state = snapshot(runtime)
    groups = state.groups
    for group in sorted({p.group for p in projects if p.group}, key=lambda g: g.count("/")):
        groups = _ensure_group(runtime, groups, group, log)

    by_slug = {r.slug: r for r in state.registrations if r.slug is not None}
    placed = [p for p in projects if p.group is not None and p.slug.lower() in by_slug]
    for project in sorted(placed, key=lambda p: p.group == ""):
        found = by_slug[project.slug.lower()]
        target = project.group or ""
        if not exists(found.path) or (groups.path_of(found.group_id) or "") == target:
            continue
        _ = runtime.move_repo(found.id, groups.id_of(target) if target else None)
        log(f"moved {project.name} to {target or 'the top level'}")
