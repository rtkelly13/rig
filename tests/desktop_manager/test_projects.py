from __future__ import annotations

import subprocess
from pathlib import Path

from desktop_manager.projects import (
    ProjectInfo,
    clone_project,
    collect_linked_projects,
    discover_unlinked_projects,
    extract_repo_summary,
    infer_repo_name,
    link_project,
)


def test_infer_repo_name_handles_https_and_dot_git() -> None:
    assert infer_repo_name("https://github.com/example/tooling.git") == "tooling"


def test_infer_repo_name_handles_ssh_style_urls() -> None:
    assert infer_repo_name("git@github.com:example/tooling.git") == "tooling"


def test_extract_repo_summary_reads_first_paragraph(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    repo.mkdir()
    (repo / "README.md").write_text(
        "# Repo\n\nUseful utilities for personal automation.\n\n## More\n", encoding="utf-8"
    )

    assert extract_repo_summary(repo) == "Useful utilities for personal automation."


def test_collect_linked_projects_reads_projects_dir(monkeypatch, tmp_path: Path) -> None:
    real_repo = tmp_path / "peer" / "alpha"
    real_repo.mkdir(parents=True)
    (real_repo / ".git").mkdir()

    class FakeEntry:
        name = "alpha"

        def is_dir(self) -> bool:
            return True

        def is_symlink(self) -> bool:
            return False

        def resolve(self) -> Path:
            return real_repo.resolve()

    class FakeProjectsDir:
        def exists(self) -> bool:
            return True

        def iterdir(self) -> list[FakeEntry]:
            return [FakeEntry()]

    fake_projects_dir = FakeProjectsDir()

    def fake_get_projects_dir() -> FakeProjectsDir:
        return fake_projects_dir

    monkeypatch.setattr("desktop_manager.projects.get_projects_dir", fake_get_projects_dir)

    projects = collect_linked_projects()

    assert projects == [ProjectInfo(name="alpha", path=real_repo.resolve(), summary="", is_linked=True)]


def test_discover_unlinked_projects_skips_self_and_linked(monkeypatch, tmp_path: Path) -> None:
    root = tmp_path / "shared-utilities"
    linked_repo = tmp_path / "linked"
    unlinked_repo = tmp_path / "peer-tool"
    root.mkdir()
    linked_repo.mkdir()
    unlinked_repo.mkdir()
    (linked_repo / ".git").mkdir()
    (unlinked_repo / ".git").mkdir()

    monkeypatch.setattr("desktop_manager.projects.get_repo_root", lambda: root)
    monkeypatch.setattr("desktop_manager.projects.get_peer_dir", lambda: tmp_path)
    monkeypatch.setattr(
        "desktop_manager.projects.collect_linked_projects",
        lambda: [ProjectInfo(name="linked", path=linked_repo.resolve(), summary="", is_linked=True)],
    )

    projects = discover_unlinked_projects()

    assert [(project.name, project.path) for project in projects] == [("peer-tool", unlinked_repo.resolve())]


def test_link_project_creates_symlink(monkeypatch, tmp_path: Path) -> None:
    repo = tmp_path / "peer" / "tool"
    projects_dir = tmp_path / "projects"
    repo.mkdir(parents=True)
    (repo / ".git").mkdir()

    monkeypatch.setattr("desktop_manager.projects.get_projects_dir", lambda: projects_dir)

    link_path = link_project(repo)

    assert link_path.exists()
    assert link_path.resolve() == repo.resolve()


def test_clone_project_runs_git_clone_and_links(monkeypatch, tmp_path: Path) -> None:
    peer_dir = tmp_path / "personal"
    peer_dir.mkdir()
    called: list[list[str]] = []

    def fake_run(command: list[str], check: bool) -> subprocess.CompletedProcess[str]:
        called.append(command)
        clone_target = Path(command[-1])
        clone_target.mkdir(parents=True)
        (clone_target / ".git").mkdir()
        return subprocess.CompletedProcess(command, 0)

    monkeypatch.setattr("desktop_manager.projects.get_peer_dir", lambda: peer_dir)
    monkeypatch.setattr("desktop_manager.projects.subprocess.run", fake_run)
    monkeypatch.setattr(
        "desktop_manager.projects.link_project", lambda path, name=None: tmp_path / "projects" / (name or path.name)
    )

    repo_path, link_path = clone_project("https://github.com/example/tooling.git")

    assert called == [["git", "clone", "https://github.com/example/tooling.git", str(peer_dir / "tooling")]]
    assert repo_path == peer_dir / "tooling"
    assert link_path == tmp_path / "projects" / "tooling"
