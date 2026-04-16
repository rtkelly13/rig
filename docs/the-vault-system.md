# The Vault System Context

This document is shared-utilities-owned context for work involving the local `the-vault-system` repository.

## Purpose

Keep repo-specific operational context for TVS available on demand without hard-coding it back into TVS docs, defaults, or examples.

## Scope

- `the-vault-system` should stay generic in committed code and documentation.
- Concrete Slack workspace URLs, browser profile names, channel IDs, and migration notes should be resolved at runtime from local context.
- If those details are needed for an agent task, enrich from the local machine, current user instructions, or explicit local configuration instead of committing them to TVS.

## Operating Rules

- Prefer explicit `--url` and `--channel` values for TVS Slack commands.
- Treat `~/.tvs/.env.slack` as session state only, not as a source of durable repo defaults.
- Use local browser profile discovery when profile selection matters.
- Do not back-link TVS to this document; keep the enrichment one-way from shared-utilities.

## Usage

Read this document when a TVS task depends on local operational context that should not live in the TVS repository itself.
