import pathlib

import pytest

from rig.repo_governance.repo_discovery import estate_dir_for


def _estate(tmp_path: pathlib.Path) -> pathlib.Path:
    code = tmp_path / "code"
    (code / "personal" / "rig" / ".git" / "worktrees" / "w1").mkdir(parents=True)
    (code / "AGENTS.md").write_text("# estate\n", encoding="utf-8")
    return code


@pytest.mark.ci
def test_main_clone_resolves_to_the_personal_dir(tmp_path: pathlib.Path) -> None:
    code = _estate(tmp_path)
    assert estate_dir_for(code / "personal" / "rig") == code / "personal"


@pytest.mark.ci
def test_worktree_inside_the_clone_resolves_to_the_personal_dir(tmp_path: pathlib.Path) -> None:
    code = _estate(tmp_path)
    worktree = code / "personal" / "rig" / "temp" / "wt"
    worktree.mkdir(parents=True)
    (worktree / ".git").write_text(
        f"gitdir: {code / 'personal' / 'rig' / '.git' / 'worktrees' / 'w1'}\n", encoding="utf-8"
    )
    assert estate_dir_for(worktree) == code / "personal"


@pytest.mark.ci
def test_worktree_outside_the_estate_follows_its_main_clone(tmp_path: pathlib.Path) -> None:
    """An Orca worktree's siblings are other worktrees of rig, not the estate."""
    code = _estate(tmp_path)
    worktree = tmp_path / "orca" / "workspaces" / "rig" / "urchin"
    worktree.mkdir(parents=True)
    (worktree.parent / "angelshark").mkdir()
    (worktree / ".git").write_text(
        f"gitdir: {code / 'personal' / 'rig' / '.git' / 'worktrees' / 'w1'}\n", encoding="utf-8"
    )
    assert estate_dir_for(worktree) == code / "personal"
