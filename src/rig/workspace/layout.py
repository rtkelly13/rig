"""Where each managed project lives on disk.

Repos owned by the personal account sit directly in the estate root
(``~/code/personal/<name>``). Repos owned by one of the estate's own GitHub
orgs sit in a sibling folder named for the org (``~/code/<org>/<name>``), so the
folder tree mirrors GitHub ownership. Anything else (forks, reference clones)
stays in the estate root.
"""

from __future__ import annotations

import pathlib

from rig.workspace.repo_resolver import parse_github_owner_and_name

#: GitHub orgs whose repos get a sibling folder of their own, spelled as the
#: folder is named on disk.
ORG_OWNERS: tuple[str, ...] = ("Resultful", "rtkelly-labs")

_ORG_FOLDER_BY_OWNER = {org.lower(): org for org in ORG_OWNERS}


def org_folder(repo: str) -> str | None:
    """The org folder a repo belongs in, or None when it belongs in the estate root."""
    slug = parse_github_owner_and_name(repo)
    if slug is None:
        return None
    return _ORG_FOLDER_BY_OWNER.get(slug.owner.lower())


def project_relpath(name: str, repo: str) -> str:
    """A project's location relative to the estate root, as a POSIX path."""
    org = org_folder(repo)
    return f"../{org}/{name}" if org else name


def project_dir(estate_dir: pathlib.Path, name: str, repo: str) -> pathlib.Path:
    """The directory a managed project is expected to be cloned into."""
    org = org_folder(repo)
    return estate_dir.parent / org / name if org else estate_dir / name


def org_dirs(estate_dir: pathlib.Path) -> list[pathlib.Path]:
    """The org folders next to the estate root, whether or not they exist yet."""
    return [estate_dir.parent / org for org in ORG_OWNERS]


def repo_parent_dirs(estate_dir: pathlib.Path) -> list[pathlib.Path]:
    """Every folder whose children are estate clones: the root, then each org folder."""
    return [estate_dir, *org_dirs(estate_dir)]
