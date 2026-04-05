# AGENTS.md Consistency & Best Practices

Based on the official [AI Hero Guide to AGENTS.md](https://www.aihero.dev/a-complete-guide-to-agents-md), these rules define how to maintain a high-performance, context-efficient environment for AI agents.

## Core Philosophy

An `AGENTS.md` file is a **configuration layer** between the agent's base instructions and the codebase. It should prioritize high-level context and ruthless minimization to preserve the agent's reasoning capacity.

## The Rules

### 1. Respect the Instruction Budget

- **The 200-Rule**: Frontier LLMs typically follow 150–200 instructions consistently. Every line in `AGENTS.md` consumes this budget.
- **Ruthless Minimization**: If an instruction isn't relevant to *every* task, it doesn't belong in the root `AGENTS.md`.
- **Avoid "Ball of Mud"**: Do not add a new rule every time an agent makes a mistake. This leads to conflicting instructions and "token bloat."

### 2. Practice Progressive Disclosure

Use a "discoverable resource tree" instead of one massive file.

- **The Pointer Pattern**: Use `AGENTS.md` to point to specialized documentation (e.g., "For TypeScript conventions, see `docs/TYPESCRIPT.md`").
- **Just-in-Time Context**: Ensure heavy documentation (testing patterns, API schemas) is only loaded when the agent is actually performing those tasks.
- **Nested Files**: In monorepos, place specific `AGENTS.md` files in subdirectories to provide localized context only when needed.

### 3. Capabilities, Not Structure

- **Stable Concepts Only**: Document domain concepts that are unlikely to change (e.g., the difference between a "User" and an "Account").
- **Empower the Agent**: Describe the *shape* and *purpose* of the project. Avoid documenting volatile file paths.
- **Let the Agent Explore**: Let the agent use its own tools (`grep`, `ls`, `find`) to generate "just-in-time" documentation during its planning phase.

### 4. Essential Root Content

A perfect root `AGENTS.md` should ideally contain only:

1. **One-Sentence Project Description**: Acts as a role-based anchor.
1. **Package Manager**: Explicitly state the tool (e.g., `uv`, `pnpm`).
1. **Critical Commands**: Non-standard build, test, or typecheck commands.
1. **Entry Points**: Links to the next level of documentation (Progressive Disclosure).

### 5. Maintenance & Hygiene

- **No Auto-Generation**: Never use scripts to auto-generate `AGENTS.md`. They prioritize comprehensiveness over restraint.
- **Symlink for Compatibility**: Use `ln -s AGENTS.md CLAUDE.md` to maintain a single source of truth across different agent tools.
- **Ruthless Pruning**: Periodically remove redundant, vague, or obvious instructions.

## Agent DX (Developer Experience) vs Human DX

As documented in [Rewrite Your CLI for AI Agents](https://justin.poehnelt.com/posts/rewrite-your-cli-for-ai-agents/), CLI tools must be built or adapted to serve agents predictably.

- **Human DX** focuses on discoverability and visual forgiveness (e.g., ANSI colors, interactive "Are you sure?" prompts, formatted ASCII tables).
- **Agent DX** requires **defense-in-depth and predictable structure**:
  1. **Structured Output**: Agents struggle to reliably parse formatted tables or stylized panels. **Always use the `--json` flag** when invoking the `help` or `qv query` commands.
  1. **Non-Interactivity**: Ensure flags exist to bypass interactive prompts (e.g., `--yes`, `--headless`, `--apply`).
  1. **Hardened Errors**: Errors should be emitted in a machine-readable format when structured output is requested, rather than relying on visual (red text) cues.
