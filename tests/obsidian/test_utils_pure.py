"""Pure utility-function tests for ``tvs.obsidian.utils``."""

from __future__ import annotations

import hashlib
from pathlib import Path

from shared_utilities.obsidian.utils import (
    clean_url,
    clean_ws,
    get_vault_urls,
    is_http_url,
    normalize_url,
    safe_inline,
    sanitize_filename,
    sha256,
    stable_id,
    truncate,
)


def test_clean_ws_normalizes_whitespace() -> None:
    assert clean_ws("  foo   bar\t\tbaz\n") == "foo bar baz"
    assert clean_ws("") == ""


def test_safe_inline_keeps_single_line() -> None:
    assert safe_inline("  foo\r\nbar|baz  ") == "foo bar/baz"


def test_truncate_adds_ellipsis_only_when_needed() -> None:
    assert truncate("hello", 10) == "hello"
    assert truncate("hello world", 8) == "hello..."
    assert truncate("hello", 3) == "hel"


def test_normalize_url_strips_tracking_fragment_and_www() -> None:
    assert normalize_url("https://www.Example.com/page/?utm_source=x#section") == "https://example.com/page"
    assert normalize_url("https://x.com/someuser/status/12345") == "https://x.com/i/status/12345"


def test_is_http_url_accepts_http_and_https_only() -> None:
    assert is_http_url("https://example.com") is True
    assert is_http_url("http://example.com") is True
    assert is_http_url("ftp://example.com") is False
    assert is_http_url("not-a-url") is False


def test_sha256_matches_hashlib() -> None:
    assert sha256("hello") == hashlib.sha256(b"hello").hexdigest()


def test_clean_url_removes_tracking_params_only() -> None:
    result = clean_url("https://example.com/page?id=42&utm_source=newsletter&fbclid=abc")
    assert result == "https://example.com/page?id=42"


def test_stable_id_is_deterministic_and_fragment_insensitive() -> None:
    first = stable_id("Chrome", ["Tech"], "https://example.com/page#section")
    second = stable_id("Chrome", ("Tech",), "https://example.com/page")
    assert first == second
    assert first.startswith("bm-")
    assert len(first) == 13


def test_sanitize_filename_removes_forbidden_chars() -> None:
    result = sanitize_filename('foo:bar/baz*qux?"<>|')
    assert result == "foo-bar-baz-qux"
    assert sanitize_filename("   ") == "Untitled"


def test_get_vault_urls_scans_markdown_frontmatter(tmp_path: Path) -> None:
    top = tmp_path / "note.md"
    top.write_text("---\nsource: https://example.com/page#frag\n---\n", encoding="utf-8")
    nested_dir = tmp_path / "sub"
    nested_dir.mkdir()
    nested = nested_dir / "other.md"
    nested.write_text("---\nurl: https://docs.example.com/guide\n---\n", encoding="utf-8")

    result = get_vault_urls(tmp_path)
    assert result == {
        "https://example.com/page": top,
        "https://docs.example.com/guide": nested,
    }
