"""Host-routed static sites: Vercel static parity in the resolver, and the route mounted in `rig web`."""

from __future__ import annotations

import http.client
import json
import threading
from collections.abc import Iterator
from pathlib import Path

import pytest

from desktop_manager.web_cli import mounted_routes
from rig.image_drift.server import StudioServer
from rig.local_sites.sites import (
    DEFAULT_CACHE_CONTROL,
    NotBuilt,
    NotFound,
    Redirect,
    ServeFile,
    SiteConfigError,
    SiteRules,
    StaticSite,
    content_type,
    headers_for,
    host_name,
    load_rules,
    load_sites,
    parse_rules,
    resolve,
    site_for_host,
    source_pattern,
)
from rig.local_sites.web import LocalSitesRoute

pytestmark = pytest.mark.ci

IMMUTABLE = "public, max-age=31536000, immutable"

# The shape of the design system's vercel.json: a Vercel config the resolver must accept as-is.
VERCEL_CONFIG = {
    "$schema": "https://openapi.vercel.sh/vercel.json",
    "framework": None,
    "buildCommand": "pnpm build:deploy",
    "outputDirectory": "deploy-output",
    "cleanUrls": False,
    "trailingSlash": False,
    "headers": [
        {"source": "/assets/(.*)", "headers": [{"key": "Cache-Control", "value": IMMUTABLE}]},
        {"source": "/site/_next/static/(.*)", "headers": [{"key": "Cache-Control", "value": IMMUTABLE}]},
        {
            "source": "/index.json",
            "headers": [
                {"key": "Cache-Control", "value": DEFAULT_CACHE_CONTROL},
                {"key": "Access-Control-Allow-Origin", "value": "*"},
            ],
        },
    ],
}


@pytest.fixture
def deploy_output(tmp_path: Path) -> Path:
    root = tmp_path / "deploy-output"
    for rel, body in {
        "index.html": "<html>storybook</html>",
        "iframe.html": "<html>iframe</html>",
        "index.json": '{"v": 5}',
        "assets/app-abc123.js": "console.log(1)",
        "site/index.html": "<html>site home</html>",
        "site/docs/index.html": "<html>site docs</html>",
        "site/_next/static/chunk-1.js": "chunk",
    }.items():
        path = root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        _ = path.write_text(body, encoding="utf-8")
    _ = (tmp_path / "secret.txt").write_text("outside", encoding="utf-8")
    return root


@pytest.fixture
def site(tmp_path: Path, deploy_output: Path) -> StaticSite:
    rules = tmp_path / "vercel.json"
    _ = rules.write_text(json.dumps(VERCEL_CONFIG), encoding="utf-8")
    return StaticSite(name="design-system", host="design-system.localhost", root=deploy_output, rules_path=rules)


@pytest.fixture
def rules() -> SiteRules:
    return parse_rules(VERCEL_CONFIG)


# --- Rules ----------------------------------------------------------------------------------------


def test_source_pattern_matches_literal_and_wildcard() -> None:
    assert source_pattern("/index.json").match("/index.json")
    assert not source_pattern("/index.json").match("/index.jsonx")
    assert source_pattern("/assets/(.*)").match("/assets/a/b.js")
    assert not source_pattern("/assets/(.*)").match("/assetsx/a.js")


@pytest.mark.parametrize("source", ["/:path*", "/(.*).js", "/blog/:slug", "assets/(.*)"])
def test_source_pattern_refuses_syntax_it_does_not_implement(source: str) -> None:
    with pytest.raises(SiteConfigError, match="path-to-regexp"):
        _ = source_pattern(source)


@pytest.mark.parametrize(
    ("config", "message"),
    [
        ({"cleanUrls": True}, "cleanUrls"),
        ({"trailingSlash": True}, "trailingSlash"),
        ({"rewrites": []}, "rewrites"),
        ({"redirects": [], "routes": []}, "redirects, routes"),
        ({"headers": [{"source": "/a", "headers": [{"key": "X"}]}]}, "supported Vercel subset"),
    ],
)
def test_parse_rules_refuses_what_it_would_serve_differently(config: object, message: str) -> None:
    with pytest.raises(SiteConfigError, match=message):
        _ = parse_rules(config)


def test_headers_default_then_rules_lower_cased(rules: SiteRules) -> None:
    assert headers_for(rules, "/iframe.html") == {"cache-control": DEFAULT_CACHE_CONTROL}
    assert headers_for(rules, "/assets/app.js") == {"cache-control": IMMUTABLE}
    assert headers_for(rules, "/index.json") == {
        "cache-control": DEFAULT_CACHE_CONTROL,
        "access-control-allow-origin": "*",
    }


def test_load_rules_without_a_file_is_vercel_defaults() -> None:
    assert load_rules(None) == SiteRules()


def test_load_rules_reports_a_missing_file(tmp_path: Path) -> None:
    with pytest.raises(SiteConfigError, match="cannot read"):
        _ = load_rules(tmp_path / "absent.json")


# --- Registry -------------------------------------------------------------------------------------


def test_load_sites_expands_home_and_lower_cases_hosts(tmp_path: Path) -> None:
    cfg = tmp_path / "local-sites.json"
    _ = cfg.write_text(
        json.dumps({"sites": [{"name": "ds", "host": "DS.localhost", "root": "~/out", "rules": "~/out/v.json"}]}),
        encoding="utf-8",
    )
    [loaded] = load_sites(cfg)
    assert loaded.host == "ds.localhost"
    assert loaded.root == Path.home() / "out"
    assert loaded.rules_path == Path.home() / "out" / "v.json"


def test_load_sites_missing_file_is_empty(tmp_path: Path) -> None:
    assert load_sites(tmp_path / "absent.json") == []


def test_load_sites_refuses_duplicate_hosts(tmp_path: Path) -> None:
    cfg = tmp_path / "local-sites.json"
    entry = {"name": "a", "host": "a.localhost", "root": "/x"}
    _ = cfg.write_text(json.dumps({"sites": [entry, {**entry, "name": "b"}]}), encoding="utf-8")
    with pytest.raises(SiteConfigError, match="declared twice"):
        _ = load_sites(cfg)


def test_checked_in_registry_loads() -> None:
    assert {s.name for s in load_sites()} >= {"design-system"}


@pytest.mark.parametrize(
    ("header", "expected"),
    [
        ("design-system.localhost:8080", "design-system.localhost"),
        ("Design-System.LOCALHOST", "design-system.localhost"),
        ("[::1]:8080", "[::1]"),
        ("", None),
        (None, None),
    ],
)
def test_host_name(header: str | None, expected: str | None) -> None:
    assert host_name(header) == expected


def test_site_for_host_ignores_unknown_hosts(site: StaticSite) -> None:
    assert site_for_host([site], "design-system.localhost:8081") == site
    assert site_for_host([site], "127.0.0.1:8080") is None
    assert site_for_host([site], "other.localhost:8080") is None


# --- Resolution (serve-deploy.mjs parity) ---------------------------------------------------------


def test_root_serves_index_without_redirect(site: StaticSite, rules: SiteRules) -> None:
    outcome = resolve(site, rules, "/")
    assert isinstance(outcome, ServeFile)
    assert outcome.path.name == "index.html"
    assert outcome.path.parent == site.root.resolve()


def test_trailing_slash_redirects_and_keeps_query(site: StaticSite, rules: SiteRules) -> None:
    assert resolve(site, rules, "/site/docs/?q=1") == Redirect(location="/site/docs?q=1")
    assert resolve(site, rules, "/site/docs//") == Redirect(location="/site/docs")


def test_encoded_trailing_slash_redirects_without_looping(site: StaticSite, rules: SiteRules) -> None:
    assert resolve(site, rules, "/site/docs%2F") == Redirect(location="/site/docs")


def test_redirect_location_is_percent_encoded(site: StaticSite, rules: SiteRules) -> None:
    assert resolve(site, rules, "/a%20b/") == Redirect(location="/a%20b")


def test_trailing_slash_unset_serves_both_forms(site: StaticSite) -> None:
    for path in ("/site/docs", "/site/docs/"):
        assert isinstance(resolve(site, SiteRules(), path), ServeFile)


def test_extensionless_path_serves_directory_index(site: StaticSite, rules: SiteRules) -> None:
    outcome = resolve(site, rules, "/site/docs")
    assert isinstance(outcome, ServeFile)
    assert outcome.path == (site.root / "site" / "docs" / "index.html").resolve()


def test_clean_urls_off_never_adds_html(site: StaticSite, rules: SiteRules) -> None:
    assert isinstance(resolve(site, rules, "/iframe.html"), ServeFile)
    assert resolve(site, rules, "/iframe") == NotFound()


def test_percent_encoded_paths_are_decoded(site: StaticSite, rules: SiteRules) -> None:
    assert isinstance(resolve(site, rules, "/iframe%2Ehtml?id=x"), ServeFile)


@pytest.mark.parametrize("path", ["/../secret.txt", "/%2e%2e/secret.txt", "/site/../../secret.txt", "/a%00b"])
def test_traversal_and_nul_are_not_found(site: StaticSite, rules: SiteRules, path: str) -> None:
    assert resolve(site, rules, path) == NotFound()


def test_symlinked_index_outside_root_is_not_found(site: StaticSite, rules: SiteRules, tmp_path: Path) -> None:
    outside = tmp_path / "outside.html"
    _ = outside.write_text("secret")
    linked = site.root / "linked"
    linked.mkdir()
    (linked / "index.html").symlink_to(outside)
    assert resolve(site, rules, "/linked") == NotFound()


def test_missing_root_is_not_built(tmp_path: Path, rules: SiteRules) -> None:
    unbuilt = StaticSite(name="x", host="x.localhost", root=tmp_path / "nope")
    assert resolve(unbuilt, rules, "/") == NotBuilt(root=tmp_path / "nope")


# --- Server routing -------------------------------------------------------------------------------


@pytest.fixture
def server_port(tmp_path: Path, site: StaticSite) -> Iterator[int]:
    templates = tmp_path / "templates"
    templates.mkdir()
    _ = (templates / "index.html").write_text("<html>dashboard</html>", encoding="utf-8")
    unbuilt = StaticSite(name="unbuilt", host="unbuilt.localhost", root=tmp_path / "missing")
    bad_rules = tmp_path / "bad-vercel.json"
    _ = bad_rules.write_text('{"cleanUrls": true}', encoding="utf-8")
    broken = StaticSite(name="broken", host="broken.localhost", root=site.root, rules_path=bad_rules)
    server = StudioServer(
        host="127.0.0.1",
        port=0,
        assets_root=tmp_path / "assets",
        variations_root=tmp_path / "variations",
        templates_dir=templates,
        feedback_file=tmp_path / "feedback.md",
        db_path=tmp_path / "rig.db",
        routes=(LocalSitesRoute(sites=(site, unbuilt, broken)),),
    )
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        yield server.server_address[1]
    finally:
        server.shutdown()
        server.server_close()


def _request(port: int, method: str, path: str, host: str) -> tuple[int, dict[str, str], bytes]:
    # http.client, not urllib: urllib follows the 308 and would hide it.
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
    try:
        conn.request(method, path, headers={"Host": host})
        response = conn.getresponse()
        return response.status, {k.lower(): v for k, v in response.getheaders()}, response.read()
    finally:
        conn.close()


SITE_HOST = "design-system.localhost:8080"


def test_site_host_serves_site_root(server_port: int) -> None:
    status, headers, body = _request(server_port, "GET", "/", SITE_HOST)
    assert status == 200
    assert body == b"<html>storybook</html>"
    assert headers["content-type"] == "text/html; charset=utf-8"
    assert headers["cache-control"] == DEFAULT_CACHE_CONTROL


def test_other_hosts_keep_the_dashboard(server_port: int) -> None:
    for host in ("127.0.0.1:8080", "localhost:8080", "other.localhost:8080"):
        status, _, body = _request(server_port, "GET", "/", host)
        assert (status, body) == (200, b"<html>dashboard</html>")


def test_site_applies_header_rules(server_port: int) -> None:
    _, asset, _ = _request(server_port, "GET", "/assets/app-abc123.js", SITE_HOST)
    assert asset["cache-control"] == IMMUTABLE
    assert asset["content-type"] == "text/javascript; charset=utf-8"
    _, index, _ = _request(server_port, "GET", "/index.json", SITE_HOST)
    assert index["access-control-allow-origin"] == "*"


def test_site_redirects_trailing_slash(server_port: int) -> None:
    status, headers, _ = _request(server_port, "GET", "/site/docs/", SITE_HOST)
    assert status == 308
    assert headers["location"] == "/site/docs"


def test_site_dashboard_paths_are_not_reachable(server_port: int) -> None:
    status, _, _ = _request(server_port, "GET", "/api/projects", SITE_HOST)
    assert status == 404


def test_site_head_has_headers_and_no_body(server_port: int) -> None:
    status, headers, body = _request(server_port, "HEAD", "/iframe.html", SITE_HOST)
    assert status == 200
    assert headers["content-length"] == str(len("<html>iframe</html>"))
    assert body == b""


def test_site_post_is_method_not_allowed(server_port: int) -> None:
    status, headers, _ = _request(server_port, "POST", "/mcp", SITE_HOST)
    assert status == 405
    assert headers["allow"] == "GET, HEAD"


def test_unbuilt_site_answers_503(server_port: int) -> None:
    status, headers, body = _request(server_port, "GET", "/", "unbuilt.localhost:8080")
    assert status == 503
    assert headers["cache-control"] == "no-store"
    assert b"is not built" in body


def test_site_with_unusable_rules_answers_500(server_port: int) -> None:
    status, _, body = _request(server_port, "GET", "/", "broken.localhost:8080")
    assert status == 500
    assert b"cleanUrls" in body


def test_dashboard_head_still_unsupported(server_port: int) -> None:
    status, _, _ = _request(server_port, "HEAD", "/", "127.0.0.1:8080")
    assert status == 501


def test_content_type_falls_back_to_mimetypes() -> None:
    assert content_type(Path("a.wasm")) == "application/wasm"
    assert content_type(Path("a.unknownext")) == "application/octet-stream"


def test_local_sites_route_is_mounted_first() -> None:
    assert isinstance(mounted_routes()[0], LocalSitesRoute)
