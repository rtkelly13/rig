# Vault Lint Policy

This document defines the TVS vault lint model, lint-code semantics, ignore behavior, and the recommended repair workflow.

## Scope

Vault lint currently checks three broad areas:

- metadata validity and required fields
- filename quality and rename suggestions
- duplicate note groups

Primary command surfaces:

- `uv run tvs graph lint`
- `uv run tvs graph lint --json`
- `uv run tvs status --json`
- `uv run tvs graph repair ...`

## Severity Model

- `error`: should block a clean lint result and make `graph lint` / `status` fail
- `warning`: advisory issue that should be visible, but not necessarily block non-strict health checks

Current behavior:

- metadata errors are blocking
- metadata warnings are advisory
- filename issues are advisory
- duplicate groups are blocking

## Lint Codes

### Metadata

- `TVS000`: invalid frontmatter
- `TVS001`: missing `type`
- `TVS002`: missing required field
- `TVS003`: empty required field
- `TVS004`: empty required list
- `TVS005`: unknown note type

### Filenames

- `TVS101`: URL-shaped filename
- `TVS102`: non-ASCII filename
- `TVS103`: inconsistent filename separators
- `TVS104`: repeated filename separators
- `TVS105`: dots in filename stem
- `TVS106`: handle-style filename prefix
- `TVS107`: filename can be simplified
- `TVS108`: path is not portable to Windows

### Duplicates

- `TVS201`: duplicate note group

## `lint_ignore` Frontmatter

Notes can suppress specific lint codes directly in frontmatter.

Supported keys:

- `lint_ignore`
- `lint-ignore`

Supported forms:

```yaml
---
lint_ignore: TVS101
---
```

```yaml
---
lint_ignore:
  - TVS101
  - TVS105
---
```

Special values:

- `ALL`: ignore all lint findings for the file
- `TVS`: ignore all TVS lint codes for the file

Guidance:

- prefer fixing the note over ignoring the lint
- use targeted ignores for intentional exceptions
- avoid broad ignores unless the note is intentionally outside normal policy

## Repair Workflow

Recommended order:

1. Run `uv run tvs graph lint --json` to inspect raw issues.
2. Fix invalid frontmatter first.
3. Repair metadata with `uv run tvs graph repair metadata --apply` when appropriate.
4. Repair filenames with `uv run tvs graph repair filenames --apply`.
5. Review duplicates with `uv run tvs graph repair duplicates` before applying.
6. Re-run `uv run tvs graph lint --json` and `uv run tvs status --json`.

## Filename Policy

Filename stems should be:

- ASCII-only
- hyphenated rather than dotted or whitespace-heavy
- free of raw URL fragments where a human title exists
- stable enough for backlinks and social-draft derivation

Filename and path portability matters too:

- avoid Windows-invalid characters such as `*`, `:`, `?`, `<`, `>`, `|`, `"`, and `\`
- avoid Windows reserved device names such as `CON`, `PRN`, `AUX`, `NUL`, `COM1`, and `LPT1`
- treat these as warnings so the vault can surface portability risks before they break Windows clones or workspace automation

Examples:

- `Draw.IO.md` -> `draw-io.md`
- `https---twitter.com-JetBrains_Aqua-social.md` -> `jetbrains-aqua-social.md`

## Social Media Host Allowlist

The current concrete host list treated as social-media sources is:

- `x.com`
- `twitter.com`
- `linkedin.com`
- `facebook.com`
- `instagram.com`
- `threads.net`
- `reddit.com`
- `youtube.com`
- `youtu.be`
- `tiktok.com`
- `bsky.app`
- `bluesky.app`
- `mastodon.social`

These hosts are used for social-note placement and social classification. Subdomains such as `www.youtube.com` also match.

## Machine-Readable Output

Use `uv run tvs graph lint --json` when you need:

- metadata errors vs warnings separated
- grouped filename issues with lint-code arrays
- duplicate groups in a stable object structure

Use `uv run tvs status --json` when you need a broader vault health wrapper around lint, links, conflicts, and quality checks.
