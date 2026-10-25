# Estate command policy

One policy decides what an AI agent may run on this machine, and every harness is a
projection of it.

- **Source of truth**: [`config/cli-allowlists.json`](../config/cli-allowlists.json)
- **Classifier**: [`src/shared_utilities/policy/engine.py`](../src/shared_utilities/policy/engine.py)
- **Projections**: [`src/shared_utilities/policy/projections.py`](../src/shared_utilities/policy/projections.py)
- **Runtime guard**: [`plugins/opencode/estate-guard.ts`](../plugins/opencode/estate-guard.ts)

Nothing here is hand-authored per harness. A rule added to the JSON reaches Claude
Code, Antigravity, OpenCode and Codex the next time `workspace policy sync` runs.
Hand-adding rules to `~/.config/opencode/opencode.jsonc` is how the policy drifted
before; those strays were folded back in by #193.

## Commands

```bash
uv run workspace policy check -- "<command>"   # classify one command
uv run workspace policy sync                   # project into every harness config
uv run workspace policy sync --dry-run         # show the diff without writing
uv run workspace policy exec -- <command>      # run it, refused unless allowed
```

## Risk tiers

| Tier | Meaning | Claude | Antigravity | OpenCode | Codex |
|---|---|---|---|---|---|
| `safe` | Read-only inspection and validation | `Bash(...)` allow | `command(...)` allow | `allow` | `allow` |
| `local` | Mutates the local checkout (builds, format, watchers) | unlisted → prompt | unlisted → prompt | `ask` | `prompt` |
| `external` | Touches remote infrastructure or registries | unlisted → prompt | unlisted → prompt | `ask` | `prompt` |
| `denied` | Destroys work or escapes the working directory | `deny` | `deny` | `deny` | `forbidden` |

Antigravity uses `command(...)` rules only; the legacy `unsandboxed(...)` form is
being retired (#170).

Matching is `fnmatch` over the **whole command string**, and the first matching rule
wins, so a `denied` prefix always beats the `safe` family it sits inside.

### Patterns carry a trailing space deliberately

`"cat *"` matches `cat file`, not `catalog`. A bare `"cat*"` would permit `catalog`,
`find * -delete` and `sort -o out.txt` — which is why the read-only families are
written with a space and why each mutating flag under them is denied explicitly:

| Family | Denied member | Why |
|---|---|---|
| `find` | `-delete`, `-exec`, `-ok` | turns a read-only search into deletion or arbitrary execution |
| `sort` | `-o` | writes a file; stdout-only sorts stay safe |
| `git reflog` | `expire`, `delete` | destroys local recovery history |
| `agent-browser` | `eval`, `connect` | runs JavaScript in the live session; attaches CDP to any port |

Machine-specific entries, such as the absolute-path `uv` denials, stay in the local
`opencode.jsonc` and never enter estate policy: the point of the file is that it is
portable across machines.

## What is safe, and what is deliberately not

Safe is read-only and idempotent — `uv run help`, `uv run pytest`, git inspection
(`status`, `diff`, `log`, `show`, `rev-parse`, `cat-file`, `for-each-ref`, …),
`gh` reads (`pr view`, `run view`, `search`, …), and the Unix text and process
inspection tools (`cat`, `grep`, `jq`, `du`, `ps`, `lsof`, …).

Everything that mutates stays unlisted, so the harness prompts:

| Family | Tools | Why not auto-approved |
|---|---|---|
| File mutation | `mkdir`, `cp`, `mv`, `ln`, `touch`, `sed`, `xattr` | bypasses the agent's tracked edits and diff review; `sed -i` can corrupt a file irreversibly |
| Git mutation | `commit`, `add`, `checkout`, `switch`, `restore`, `merge`, `rebase`, `cherry-pick`, `rm`, `mv` | discards unstaged edits or records changes without review |
| Dependencies | `pnpm install`, `npm install`, `pnpm add` | fetches unvetted code and rewrites lockfiles |
| Execution | `python`, `node`, `dotnet run`, arbitrary binaries | arbitrary code outside a tested runner; use `uv run pytest` |
| Desktop | `open`, `code`, `osascript`, `defaults` | GUI and OS preference changes with user privileges |
| Network egress | `curl`, `dig` | exfiltration and remote script retrieval |
| System storage | `docker system`, `brew cleanup`, `diskutil`, `hdiutil` | system-wide destruction |

## Denied outright

| Pattern | Rationale |
|---|---|
| `git reset --hard*` | Discards tracked changes. |
| `git clean -fd*` | Deletes untracked files. |
| `git branch -D*` | Force-deletes a branch; `estate tidy` owns branch removal. |
| `rm -rf *` | Broad deletion. |
| `git -C *`, `pnpm --filter/-F/--dir/-C` | Directory-escape flags. Set the working directory (`Cwd`) and run the command directly. |
| `gh auth refresh/logout/token*`, `gh repo delete*` | Credential and repository destruction. |

## Runtime guard: no chaining

`estate-guard.ts` runs before the `shell` tool executes, on top of the projections.
It refuses two things the projections cannot express:

1. **Chaining and substitution** — `;`, `&&`, `||`, `$(...)`, backticks, newlines.
   A chain is classified by its first token, so `git status && rm -rf ~` would be
   auto-approved as `safe`. Agents run one command per call instead.
2. **Hard-denied prefixes** — the `denied` tier above, enforced even under
   `opencode --auto`, which otherwise auto-approves anything not explicitly denied.

Because `--auto` auto-approves the `ask` tier, `denied` is the only tier that still
stops an agent. That is the trade: fewer interruptions, at the cost of the prompt
being gone from `local` and `external`. Review `denied` as the security boundary, not
the long tail of `ask`.

## Changing it

1. Add or amend a rule in `config/cli-allowlists.json` with a rationale.
2. `uv run workspace policy sync --dry-run` to see the projection diff.
3. `uv run workspace policy sync`.
4. `uv run pytest tests/test_policy.py`.

A misshapen rule fails closed: the loader raises rather than dropping it, so a
patternless entry breaks `uv run status --ci` instead of silently widening the
policy (`test_policy_file_fails_closed_on_a_misshapen_rule`).
