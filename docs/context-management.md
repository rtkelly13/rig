# A Complete Guide to AGENTS.md

The `AGENTS.md` file serves as a configuration layer that customizes how AI coding agents behave within a Git repository, providing both personal and project-scope guidance.

## Key Concepts

### Instruction Budget

Every token in `AGENTS.md` consumes an "instruction budget" on each request. Large or bloated files reduce available tokens for task-specific instructions, leading to agent confusion and inefficiency.

### Stale Documentation

Outdated information, especially regarding file paths, can "poison" the agent's context, causing incorrect actions. It is recommended to describe capabilities and domain concepts rather than volatile structural details.

### Progressive Disclosure

The core principle for effective context management is to provide agents only the information they need at a given moment, pointing them to other resources for deeper details. Agents are adept at navigating documentation hierarchies.

### Minimal Root AGENTS.md

The ideal `AGENTS.md` should be concise, containing only:

- A one-sentence project description.
- Package manager specification (if non-standard).
- Non-standard build/typecheck commands.

### Separation of Concerns

Detailed guidelines (e.g., language-specific rules, testing patterns) should reside in separate, linked Markdown files (e.g., `docs/TYPESCRIPT.md`), ensuring they are loaded only when relevant.

### Monorepo Support

`AGENTS.md` files can be placed in subdirectories within monorepos, merging with the root to provide package-specific guidelines.

## Core Structure (Ideal)

1. **One-sentence Project Description**: A brief statement anchoring the repository's purpose.
1. **Package Manager Specification**: Explicitly states the package manager if it's not the default (e.g., `uv`).
1. **Non-standard Build/Typecheck Commands**: Includes commands that deviate from standard practices.
1. **Links to Detailed Documentation**: Markdown links to separate files for specific domains (e.g., "For PARA conventions, see `docs/PARA.md`").

______________________________________________________________________

*Source: [A Complete Guide To AGENTS.md](https://www.aihero.dev/a-complete-guide-to-agents-md)*
