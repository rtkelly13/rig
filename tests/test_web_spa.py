"""Browser contracts for URL navigation and the inbox's durable attention states."""

from __future__ import annotations

import re
import threading
from collections.abc import Iterator
from contextlib import closing
from dataclasses import dataclass, replace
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


def test_deep_links_filters_reload_and_history_are_one_document(browser_app: BrowserApp) -> None:
    page, url = browser_app.page, browser_app.url
    page.goto(url + "/triage/inbox/owner/repo/1?repo=owner%2Frepo")
    expect(page.get_by_role("heading", name="Fix the first issue", exact=True)).to_be_visible()
    page.evaluate("window.rigDocumentSentinel = 42")
    page.get_by_role("link", name="UI references", exact=True).click()
    expect(page).to_have_url(url + "/triage/references")
    expect(page.get_by_role("heading", name="Triage interface catalogue")).to_be_visible()
    assert page.evaluate("window.rigDocumentSentinel") == 42
    page.go_back()
    expect(page.get_by_role("heading", name="Fix the first issue", exact=True)).to_be_visible()
    expect(page.get_by_role("combobox", name="Repository", exact=True)).to_have_value("owner/repo")
    page.get_by_role("textbox", name="Search queue").fill("first")
    expect(page).to_have_url(url + "/triage/inbox/owner/repo/1?repo=owner%2Frepo&q=first")
    page.reload()
    expect(page.get_by_role("textbox", name="Search queue")).to_have_value("first")
    expect(page.get_by_role("heading", name="Fix the first issue", exact=True)).to_be_visible()
    page.evaluate("window.rigDocumentSentinel = 43")
    page.get_by_role("link", name="Estate", exact=True).click()
    expect(page.get_by_role("heading", name="Estate Managed Repositories")).to_be_visible()
    assert page.evaluate("window.rigDocumentSentinel") == 43
    page.go_back()
    expect(page.get_by_role("heading", name="Fix the first issue", exact=True)).to_be_visible()


def test_archive_read_snooze_and_head_change_restore_attention(browser_app: BrowserApp) -> None:
    page, url = browser_app.page, browser_app.url
    page.goto(url + "/triage/inbox/owner/repo/1")
    expect(page.get_by_role("button", name="Archive", exact=True)).to_be_enabled()
    expect(page.get_by_role("button", name="Mark unread", exact=True)).to_be_enabled()
    page.get_by_role("button", name="Mark unread", exact=True).click()
    expect(page.get_by_role("button", name="Mark read", exact=True)).to_be_enabled()
    page.get_by_role("button", name="Mark read", exact=True).click()
    page.get_by_role("button", name="Archive", exact=True).click()
    expect(page.get_by_role("button", name="Move to inbox", exact=True)).to_be_visible()
    assert next(entry for entry in store.read_entries(browser_app.db) if entry.item.number == 1).archived
    page.get_by_role("link", name="Done", exact=True).click()
    expect(page.locator(".queue-row")).to_have_count(1)
    page.locator(".queue-row").click()
    page.get_by_role("button", name="Move to inbox", exact=True).click()
    expect(page.get_by_role("button", name="Archive", exact=True)).to_be_visible()
    page.get_by_role("button", name="Snooze", exact=True).first.click()
    expect(page.get_by_role("button", name="Resume", exact=True).first).to_be_visible()
    page.get_by_role("link", name="Snoozed", exact=True).click()
    expect(page.locator(".queue-row")).to_have_count(1)
    page.locator(".queue-row").click()
    page.get_by_role("button", name="Resume", exact=True).first.click()
    page.get_by_role("button", name=re.compile(r"^reviewed$", re.IGNORECASE)).click()
    expect(page.get_by_role("heading", name="Waiting for the next change")).to_be_visible()
    page.get_by_role("link", name="Waiting", exact=True).click()
    expect(page.locator(".queue-row")).to_have_count(1)
    with closing(store.connect(browser_app.db)) as conn, conn:
        item = next(entry.item for entry in store.entries(conn) if entry.item.number == 1)
        store.save(conn, [replace(item, head="c" * 40)])
    page.goto(url + "/triage/inbox/owner/repo/1")
    expect(page.get_by_role("heading", name="A new commit needs your review")).to_be_visible()
    expect(page.locator(".queue-row")).to_have_count(2)


def test_drafts_survive_navigation_keyboard_and_mobile_layout(browser_app: BrowserApp) -> None:
    page, url = browser_app.page, browser_app.url
    page.goto(url + "/triage/inbox/owner/repo/1")
    notes = page.get_by_role("textbox", name="Review notes", exact=True)
    notes.fill("Keep this draft while inspecting another PR")
    notes.press("j")
    expect(page).to_have_url(url + "/triage/inbox/owner/repo/1")
    notes.fill("Draft retained")
    page.locator("h1").click()
    page.keyboard.press("j")
    expect(page.get_by_role("heading", name="<script> must stay text", exact=True)).to_be_visible()
    page.keyboard.press("k")
    expect(notes).to_have_value("Draft retained")
    page.reload()
    expect(notes).to_have_value("Draft retained")
    page.set_viewport_size({"width": 390, "height": 844})
    expect(page.get_by_role("heading", name="Fix the first issue", exact=True)).to_be_visible()
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
    assert page.locator(".detail-pane").evaluate("element => element.scrollWidth <= element.clientWidth")
    page.get_by_role("link", name="UI references", exact=True).click()
    expect(page.get_by_role("heading", name="Triage interface catalogue")).to_be_visible()
    assert page.evaluate("document.documentElement.scrollWidth <= innerWidth")
