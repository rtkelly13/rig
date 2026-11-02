# Local port ranges

Each managed project that runs local apps (a dev server, a review UI, Storybook)
claims a range of ports in `config/managed-projects.json`, and starts its apps
inside it:

```json
{
  "name": "rig",
  "repo": "git@github.com:rtkelly13/rig.git",
  "ports": { "start": 8090, "end": 8099 }
}
```

A port then names its project:

- **No collisions.** Two repos' servers never reach for the same port, so
  starting one never kills or shadows the other.
- **Browser tabs group with their repo.** `chrome-tabs group` puts a tab on
  `localhost` or `127.0.0.1` whose port is inside a project's range into that
  project's repo group, beside its PRs and issues. A port outside every range is
  left ungrouped rather than guessed. Grouping by URL needs a driver that reports
  URLs, which today is macOS.

## The rules

`rig.workspace.ports.load_port_claims` enforces them, and a test holds the
committed config to them:

- A range lies within 1024–65535, with `start` no greater than `end`.
- No two enabled projects' ranges overlap. The error names both projects.
- A project with ports has a GitHub `repo`, which is what its tabs group under.

`ports` is optional. Add it when a project gains its first local app.

## Allocating

Claim ten-port blocks above 8090, in order, and do not reuse a released block
for a different repo while old bookmarks may still point at it. Keep away from
the ports every framework defaults to (3000, 5173, 8000, 8080): defaults are
what collide.

| project | ports |
|---|---|
| rig | 8090–8099 |
