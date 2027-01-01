# Docs

Each folder has a README saying what is in it and when to read each part. Command flags, defaults
and findings are in each CLI's `--help`; these guides hold what `--help` can't.

## By subject

| Folder | Covers |
|:-------|:-------|
| [agents/](agents/README.md) | `AGENTS.md` rules and audit, the command policy, the skills catalog |
| [repo-governance/](repo-governance/README.md) | GitHub-side conventions: required checks, rulesets, policy config, ls-lint, Vercel gating, org and apps |
| [open-source/](open-source/README.md) | Running public repos: the expectations hub, OSS automation, review tooling, upstream bug reports |
| [packages/](packages/README.md) | Publishing to npm and NuGet: package audit, trusted publishing, new-package runbooks |
| [estate/](estate/README.md) | The clones on this machine: disk, worktrees, shelving, caches, Orca's sidebar, and the Beads state repo |
| [factory/](factory/README.md) | The software factory: one work machine, with findings, stand-down, the shepherd and tasks as layers |
| [git/](git/README.md) | Stacking, splitting, landing, waiting for a merge (`rig gh pr wait`) and conflict techniques |
| [desktop-manager/](desktop-manager/README.md) | Windows workspace restore, runtime copies, work items, Chrome tabs |
| [csharp-port/](csharp-port/README.md) | C# migration ownership, deprecation gate, rollout inventory and platform acceptance |
| [agent-browser/](agent-browser/README.md) | Browser automation profiles, connection approaches, ChatGPT Work schedules |
| [project-reviews/](project-reviews/README.md) | Live scheduled-review policies and their evaluation |
| [brand-assets/](brand-assets/README.md) | **Authoritative** for brand asset layout, thresholds and the promotion gate |
| [vault/](vault/README.md) | Maintaining the Obsidian vault with the `vault` CLI |
| [adr/](adr/) | Architecture decision records |

## Single guides

| Guide | When to read |
|:------|:-------------|
| [target-architecture.md](target-architecture.md) | Before restructuring code: the end state rig converges on, its layers and how they are enforced |
| [development.md](development.md) | Before writing tests or touching CI: which tests run where, Windows-safe test rules, every quality gate |
| [nuget-dependencies.md](nuget-dependencies.md) | Adding or updating a C# package: which are pinned, which float, and how Renovate and Paket move them |
| [image-stack-evaluation.md](image-stack-evaluation.md) | The measurements behind ADR 0024: renderer and raster library results, vtracer checksums, what was not measured |
| [csharp-quality-and-guardrails.md](csharp-quality-and-guardrails.md) | C# static analysis, banned APIs, performance mode, and functional coding guardrails |
| [github-api.md](github-api.md) | The fluent REST and GraphQL GitHub client API, query building, and typed deserialization |
| [testing.md](testing.md) | Choosing BDD, property or example tests, and the C# coverage floor |
| [test-quality.md](test-quality.md) | What the research says about measuring test quality, and the scorecard for each type of test |
| [feature-flags.md](feature-flags.md) | Switching a feature on or off across rig tools: `rig flags`, defaults and overrides in `rig.db` |
| [memory.md](memory.md) | `rig memory`: where memory goes by family and process tree, its findings and the sampled history |
| [web-routes.md](web-routes.md) | Serving JSON or a page from `rig web`: the `Route` protocol, error envelope, write guard and composition root |
| [observability.md](observability.md) | Adding or reading traces from the CLI tools |
| [otel-stack.md](otel-stack.md) | The always-on local OTLP collector on 4317/4318: install, startup job, 7-day files, forwarding |
| [mail.md](mail.md) | Gmail triage: where the untracked rules, their Drive backup and the Apps Script live; recovery |
| [triage.md](triage.md) | `rig triage`: the estate-wide PR and issue queue and its `rig web` page |
| [triage-signals.md](triage-signals.md) | The action signals and groups `rig triage` sorts the queue by |
| [web-ops.md](web-ops.md) | The Operations pages under `/ops` in `rig web` |
| [mcp-tooling.md](mcp-tooling.md) | MCP footprint measurements, estate audit and opt-in lifecycle setup |
| [orca.md](orca.md) | `workspace orca doctor/sync/lost-tabs`: agent launch flags, worktree folders and per-repo setup |
| [orca-setup.md](orca-setup.md) | Orca repo icons, per-repo setup and archive scripts, and updates |
| [orca-driving.md](orca-driving.md) | Recovering agent tabs after a Windows shutdown, and driving Orca from outside |
| [obs-recording.md](obs-recording.md) | Recording a live talk with OBS |
| [bootable-usb-windows.md](bootable-usb-windows.md) | Rewriting an Ubuntu LTS install stick from Windows |
