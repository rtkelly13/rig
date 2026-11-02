"""Browser contracts for URL navigation and the inbox's durable attention states."""

from __future__ import annotations

import threading
from collections.abc import Iterator
from contextlib import closing
from dataclasses import dataclass
from pathlib import Path

import pytest
from playwright.sync_api import Page, expect, sync_playwright

from rig.image_drift.server import StudioServer
from rig.triage import github, service, store
from rig.triage.models import Item

pytestmark = pytest.mark.ci


@dataclass(frozen=True, slots=True)
class BrowserApp:
    url: str
    db: Path
    page: Page


@pytest.fixture
def browser_app(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> Iterator[BrowserApp]:
    db = tmp_path / "rig.db"
    monkeypatch.setattr(service, "queue_path", lambda: tmp_path / "queue.md")
    monkeypatch.setattr(github, "observe", lambda item: item)
    monkeypatch.setattr(github, "activity", lambda _item: [])
    items = [
        Item(
            "owner/repo",
            1,
            "pr",
            "Fix the first issue",
            "OPEN",
            "2026-01-01T00:00:00Z",
            "2026-01-02T00:00:00Z",
            "a" * 40,
            1,
            0,
            6,
        ),
        Item(
            "owner/repo",
            2,
            "pr",
            "<script> must stay text",
            "OPEN",
            "2026-01-02T00:00:00Z",
            "2026-01-02T00:00:00Z",
            "b" * 40,
            2,
            1,
            40,
        ),
        Item("owner/other", 3, "issue", "Triage the bug", "OPEN", "2026-01-03T00:00:00Z", "2026-01-03T00:00:00Z"),
    ]
    with closing(store.connect(db)) as conn, conn:
        store.save(conn, items)
    server = StudioServer(port=0, db_path=db, assets_root=tmp_path / "assets", variations_root=tmp_path / "variations")
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch()
        page = browser.new_page(viewport={"width": 1440, "height": 1000})
        try:
            yield BrowserApp(f"http://127.0.0.1:{server.server_address[1]}", db, page)
        finally:
            browser.close()
            server.shutdown()
            server.server_close()
            thread.join()


def test_shell_navigation_uses_one_document_and_restores_deep_links(browser_app: BrowserApp) -> None:
    page, url = browser_app.page, browser_app.url
    page.goto(url + "/estate")
    expect(page.get_by_role("heading", name="Estate Managed Repositories")).to_be_visible()
    page.evaluate("window.rigDocumentSentinel = 42")
    page.get_by_role("link", name="Asset studio", exact=True).click()
    expect(page).to_have_url(url + "/studio")
    expect(page.locator("#view-workbench")).to_be_visible()
    assert page.evaluate("window.rigDocumentSentinel") == 42
    page.reload()
    expect(page.locator("#view-workbench")).to_be_visible()
    page.go_back()
    expect(page.get_by_role("heading", name="Estate Managed Repositories")).to_be_visible()
