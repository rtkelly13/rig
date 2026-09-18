from __future__ import annotations

import shutil
from pathlib import Path

from shared_utilities.obsidian.markdown_link_checker import check_markdown_links


def _copy_fixture_docs(tmp_path: Path) -> Path:
    fixture_root = Path(__file__).resolve().parents[1] / "fixtures" / "markdown_link_checker" / "docs"
    destination = tmp_path / "docs"
    shutil.copytree(fixture_root, destination)
    return destination


def test_check_markdown_links_accepts_single_file(tmp_path: Path) -> None:
    doc = tmp_path / "doc.md"
    target = tmp_path / "target.md"
    target.write_text("# Target\n", encoding="utf-8")
    doc.write_text("See [target](target.md).\n", encoding="utf-8")

    report = check_markdown_links([doc])

    assert report["ok"] is True
    assert report["checked_files"] == [str(doc.resolve())]
    assert report["broken"] == []


def test_check_markdown_links_reports_broken_relative_targets(tmp_path: Path) -> None:
    doc = tmp_path / "doc.md"
    doc.write_text("Broken [target](missing.md).\n", encoding="utf-8")

    report = check_markdown_links([tmp_path])

    assert report["ok"] is False
    assert report["checked_files"] == [str(doc.resolve())]
    assert report["broken"] == [
        {
            "path": str(doc.resolve()),
            "line": 1,
            "link": "missing.md",
            "resolved_path": str((tmp_path / "missing.md").resolve()),
        }
    ]


def test_check_markdown_links_ignores_external_and_non_markdown_links(tmp_path: Path) -> None:
    doc = tmp_path / "doc.md"
    doc.write_text(
        "\n".join(
            [
                "[site](https://example.com)",
                "[mail](mailto:test@example.com)",
                "[image](image.png)",
                "[template](<link>)",
            ]
        ),
        encoding="utf-8",
    )

    report = check_markdown_links([tmp_path])

    assert report["ok"] is True
    assert report["broken"] == []


def test_check_markdown_links_reports_broken_links_in_fixture_tree(tmp_path: Path) -> None:
    docs_root = _copy_fixture_docs(tmp_path)

    report = check_markdown_links([docs_root])

    assert report["ok"] is False
    assert report["checked_files"] == [
        str((docs_root / "guide.md").resolve()),
        str((docs_root / "index.md").resolve()),
        str((docs_root / "nested" / "note.md").resolve()),
    ]
    assert report["broken"] == [
        {
            "path": str((docs_root / "guide.md").resolve()),
            "line": 5,
            "link": "missing.md",
            "resolved_path": str((docs_root / "missing.md").resolve()),
        },
        {
            "path": str((docs_root / "nested" / "note.md").resolve()),
            "line": 5,
            "link": "../ghost.md",
            "resolved_path": str((docs_root / "ghost.md").resolve()),
        },
    ]
