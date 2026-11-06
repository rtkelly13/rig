# Local static sites

The rig web server (`rig web`, the `com.rtkelly.rig.web` LaunchAgent on 127.0.0.1:8090,
preview on 8091) also serves built static sites by `Host` header, so a repo with a static deploy
needs no server process of its own. It is for this machine only: it listens on loopback and there
is no auth. Anything meant for other people is hosted elsewhere.

A request whose `Host` names a registered site is served from that site's directory at `/`. Every
other request (`127.0.0.1`, `localhost`, an unregistered `*.localhost`) reaches the dashboard as
before. A site is served at a host root, not under a path, because sites such as the design system
use root-relative links.

## Registering a site

[`config/local-sites.json`](../config/local-sites.json):

```json
{
  "sites": [
    {
      "name": "design-system",
      "host": "design-system.localhost",
      "root": "~/code/rtkelly-labs/design-system/deploy-output",
      "rules": "~/code/rtkelly-labs/design-system/vercel.json"
    }
  ]
}
```

| Key | Meaning |
|:----|:--------|
| `host` | Matched against the `Host` header without its port, case-insensitively, so the site answers on 8090 and 8091 alike |
| `root` | The built output directory; `~` expands |
| `rules` | Optional. A Vercel config to serve the site by (below); without one, no redirects and Vercel's default cache header |

The registry is read when the server starts: restart the LaunchAgent after editing it. The rules
file is read on every request, so a rebuild or a `vercel.json` change needs no restart. A broken
registry is logged and ignored rather than stopping the dashboard; a broken rules file answers 500
for that site only.

**Not built yet.** When `root` does not exist the site answers `503` with a page naming the
directory and the build command. Rig never builds a site itself.

## The rules file

The rules file is a Vercel config, so `vercel.json` works as-is and nothing is duplicated. Rig
reads the subset that decides whether a static URL resolves and what headers it carries, the same
subset as the design system's `scripts/vercel-headers.mjs`. Anything outside it is refused when the
file is read, rather than served differently from Vercel:

| Key | Supported | Behaviour |
|:----|:----------|:----------|
| `cleanUrls` | `false` only | No extension is stripped or added. `/iframe.html` is a file; `/site/docs` serves `site/docs/index.html`; `/iframe` is a 404 |
| `trailingSlash` | `false` or unset | `false`: `/site/docs/` answers 308 to `/site/docs`, query kept. `/` never redirects |
| `headers` | `source` as a literal path, optionally ending in `(.*)` | Every matching rule applies in file order, on top of the default `Cache-Control: public, max-age=0, must-revalidate`. Header names are sent lower-cased |
| `redirects`, `rewrites`, `routes` | no | Refused |

Other keys (`buildCommand`, `git`, `$schema` and so on) are ignored. When a repo emits a trimmed
copy of these keys next to its build output, point `rules` at that file instead of `vercel.json`.

## Reaching a site

Browsers resolve `*.localhost` to loopback themselves, so `http://design-system.localhost:8090/`
works in Chrome and Firefox with no DNS setup (check Safari before relying on it). **macOS's system resolver does not**:
`curl`, Node and Python fail to resolve the name. From those, connect to 127.0.0.1 and set the
host:

```bash
curl -H 'Host: design-system.localhost' http://127.0.0.1:8090/
curl --resolve design-system.localhost:8090:127.0.0.1 http://design-system.localhost:8090/
```

A non-browser client that needs the name itself (an MCP client config, for instance) needs an
`/etc/hosts` line: `127.0.0.1 design-system.localhost`.

## Methods

Site hosts answer `GET` and `HEAD`. Any other method is `405` with `Allow: GET, HEAD`, and never
reaches the dashboard's API. That is where a later `POST /mcp` route would go.

## How it mounts

It is a [web route](web-routes.md) with one difference: it claims requests by `Host`, not by an
`/api/ops/<feature>/` path. So `mounted_routes()` lists it first, and on a site's host no other
route or dashboard handler is reached.

## Code

- `src/rig/local_sites/sites.py`: the registry, the rules subset and path resolution. No HTTP.
- `src/rig/local_sites/web.py`: `LocalSitesRoute`, mounted by `desktop_manager.web_cli.mounted_routes()`.
- Tests: `tests/test_local_sites.py`.
