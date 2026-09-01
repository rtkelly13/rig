"""Tests for system setup steps (runtimes, git, fonts)."""

from pathlib import Path

import pytest

from shared_utilities.devenv.config.models import GitIdentity
from shared_utilities.devenv.steps.git import apply_conditional_git_includes
from shared_utilities.devenv.steps.runtimes import detect_required_python_version


@pytest.mark.ci
def test_detect_required_python_version_default(tmp_path: Path, monkeypatch: pytest.MonkeyPatch):
    monkeypatch.chdir(tmp_path)
    assert detect_required_python_version() == "3.13"


@pytest.mark.ci
def test_detect_required_python_version_from_pyproject(tmp_path: Path, monkeypatch: pytest.MonkeyPatch):
    monkeypatch.chdir(tmp_path)
    pyproject = tmp_path / "pyproject.toml"
    pyproject.write_text('[project]\nrequires-python = ">=3.12"\n', encoding="utf-8")
    assert detect_required_python_version() == "3.12"


@pytest.mark.ci
def test_apply_conditional_git_includes(tmp_path: Path, monkeypatch: pytest.MonkeyPatch):
    monkeypatch.setattr("pathlib.Path.home", lambda: tmp_path)

    identities = [
        GitIdentity(
            id="personal",
            name="Personal Dev",
            email="personal@example.com",
            match_directory="~/code/personal/",
        ),
        GitIdentity(
            id="work",
            name="Work Dev",
            email="work@example.com",
            match_directory="~/code/work/",
        ),
    ]

    apply_conditional_git_includes(identities, dry_run=False)

    gitconfig = tmp_path / ".gitconfig"
    assert gitconfig.is_file()
    content = gitconfig.read_text(encoding="utf-8")
    assert 'includeIf "gitdir:~/code/personal/"' in content
    assert 'includeIf "gitdir:~/code/work/"' in content

    personal_profile = tmp_path / ".gitconfig-personal"
    assert personal_profile.is_file()
    assert "personal@example.com" in personal_profile.read_text(encoding="utf-8")
