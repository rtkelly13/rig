"""Where each managed project lives on disk.

Repos owned by the personal account sit directly in the estate root
(``~/code/personal/<name>``). Repos owned by one of the estate's own GitHub
orgs sit in a sibling folder named for the org (``~/code/<org>/<name>``), so the
folder tree mirrors GitHub ownership. Anything else (forks, reference clones)
stays in the estate root.
"""

from __future__ import annotations

import pathlib

from rig.roots import ORG_OWNERS
from rig.workspace.repo_resolver import parse_github_owner_and_name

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
