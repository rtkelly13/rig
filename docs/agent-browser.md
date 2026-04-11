# Agent Browser Guidance

This document defines consistent expectations for using browser and web-fetching capabilities in repositories that consume shared governance from `shared-utilities`.

## When To Use It

- Use browser or web-fetch tools when the task depends on information that is not present in the workspace.
- Prefer repository files, checked-in docs, and local configuration first.
- Use the narrowest external source that can answer the question.

## Consistency Rules

- Start from local context before consulting the browser.
- Prefer authoritative sources such as official product docs, vendor references, and first-party repository pages.
- Avoid broad exploratory browsing when a direct URL or targeted page will do.
- Cross-check external guidance against the repository's pinned versions, existing patterns, and current code.
- Treat browser content as supporting context, not a substitute for reading the code you are changing.
- Summarize the external guidance you used instead of pasting large excerpts.
- Mention the relevant URL or source in your final summary when external guidance materially affected the change.

## Quality And Risk

- If external guidance conflicts with the repository's current implementation, call out the mismatch explicitly.
- Prefer repository-local behavior over generic examples when they disagree.
- Be cautious with stale blog posts, AI-generated articles, and unofficial summaries.
- Do not rely on browser-only assumptions for configuration, secrets, credentials, or environment-specific behavior.

## Default Workflow

1. Read the local code and docs first.
2. Fetch the smallest authoritative external source needed.
3. Apply the change in the repo's established style.
4. Verify against local commands or tests when feasible.
5. Reference the external source briefly if it influenced the outcome.
