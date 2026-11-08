# C4 Behaviour Map Implementation Plan

> **For agentic workers:** Steps use checkbox (`- [ ]`) syntax for tracking. Work the phases in order: each one
> ends on a gate that the next phase relies on.

**Goal:** Map every behaviour a repo exposes through the C4 mechanism in `src/rig/c4_okf/`, for Python, C# and
TypeScript repos. Behaviours include commands, routes, scheduled tasks, hooks and the public API. The map is for
judging a repo's feature surface: what can be cut or merged.

To make that work across languages, put a language-neutral **code model** between scanning and rendering. One
scanner per language feeds it, and any external tool that writes the JSON can feed it too.

**Three reference outputs.** All are kept under `experiments/c4-okf/` and gated by `--check`:

| Repo | Language | Bundle | Why it is a good test |
|---|---|---|---|
| `rig` | Python (uv, Typer) | `rig/` | the surface being cleaned up: ~200 commands over 15 entry points |
| `Parquet.SourceGenerator` | C# (.NET 10, Roslyn) | `parquet-sourcegenerator/` (exists) | the regression baseline: its derived output must not change when the model is introduced |
| `design-system` | TypeScript (pnpm workspace, React) | `design-system/` (new) | a different shape: packages and apps, a public export surface, stories and visual tests |

**Why now:**
- rig is about 84k lines with 15 console entry points and roughly 200 commands. That count comes from a regex
  over `@*.command(`, which misses estate's sub-CLIs, so the real number is higher.
- Nothing lists them in one place, with evidence, so cleanup decisions are made one command at a time.

**Prior art this reconciles:**
1. `dotnet_scan.py`'s dataclasses (`Project`, `Component`, `SourceFile`, `TypeInfo`, `Edge`) and its two
   pathways, type references and the call graph, which are scored against each other.
2. The codemap prompt filed in the vault (`Resources/Engineering/AI/Codemap Prompt - Interactive Code Map.md`):
   - closed edge types;
   - evidence on every claim, and `unknown` rather than a guess;
   - aliases with their source;
   - flows;
   - word/name mismatches;
   - a lock with a fingerprint per module.

## The code model (language-neutral)

A model is one JSON document validated by `schema/code-model.schema.json`. Pydantic dataclasses in
`rig.c4_okf.model` generate that schema, and `--check` fails if the checked-in copy drifts.

Any producer that writes the JSON is a scanner:
- the Python and .NET scanners in rig;
- a Roslyn tool in a .NET repo;
- a TypeScript script in a Node repo.

The renderers only ever read the model.

```
scan_dotnet ─┐
scan_python ─┤
scan_ts     ─┼─> code-model.json ──> render_okf  (C4 concepts: levels 2-4, Dynamic views for flows)
external    ─┘                   └─> render_surface (feature-surface report, cleanup signals)
```

| Section | Fields | Notes |
|---|---|---|
| `source` | `repo`, `commit`, `date`, `dirty`, `web`, `scope[]`, `excluded[]`, `producer` | `date` is the commit date, so a re-run over one commit is byte-identical. |
| `elements[]` | `id`, `kind`, `parent`, `name`, `language`, `path`, `symbol`, `summary`, `tests[]`, `aliases[]`, `facts{}`, `tags[]` | `kind`: `person`, `system`, `container`, `component`, `code`, `datastore`, `queue`, `external`. `parent` gives the C4 nesting. |
| `relations[]` | `from`, `to`, `type`, `evidence[]`, `pathways[]`, `status` | `type` is closed: `imports`, `calls`, `reads`, `writes`, `publishes`, `subscribes`, `invokes`. `status` is `known` or `unknown`. A relation with no evidence must be `unknown`. |
| `behaviours[]` | `id`, `kind`, `name`, `owner`, `handler{path,symbol}`, `params[]`, `help`, `touches[]`, `signals{}` | `kind`: `cli-command`, `http-route`, `scheduled-task`, `hook`, `mcp-tool`, `public-api`, `diagnostic`, `package-script`, `story`. This is the feature surface. |
| `flows[]` | `id`, `trigger`, `steps[]`, `outcome` | `trigger` is a behaviour id. Every step must name an existing element id. |
| `mismatches[]` | `word`, `code_name`, `path`, `change` | Listed only. Nothing is renamed. |
| `fingerprints{}` | element id → `sha256` over tracked paths and contents | Written to the lock, so a later run can name the stale elements. |

**Evidence** is `{path, symbol, line, pathway}`. `pathway` names how a scanner saw the relation, for example
`references`, `calls`, `imports` or `typer`. A relation seen by two pathways lists both. That keeps the
README's "both / references only / calls only" scorecard computable from the model.

**Aliases** are `{word, source: {kind, ref}}`, where `kind` is one of `readme`, `docs`, `help`, `route`,
`issue` or `commit`. An alias that can't be found again in its source is dropped. Nothing is made up.

## Mapping each language onto C4

### Python (rig)

| C4 level | rig source | Discovered by |
|---|---|---|
| Context (1) | hand-written `experiments/c4-okf/rig/system-context.md` | a person |
| Container (2) | each `[project.scripts]` entry point and top package (`rig`, `desktop_manager`, `repo_health`), plus external state: GitHub, git, `rig.db`, Chrome, win32, launchd, Orca | `pyproject.toml`, plus the ports listed in `docs/target-architecture.md` |
| Component (3) | Typer sub-apps and feature packages (`rig.estate`, `rig.devenv`, ...) | Typer introspection, package layout |
| Code (4) | modules, with their commands and handlers | Typer introspection, `grimp` |

**Behaviours come from Typer itself, never from a regex.**
- A subprocess imports each entry point's app.
- It walks `registered_commands` and `registered_groups` recursively.
- It prints JSON with each command's name, help, params, and handler module and qualname.

Running this as a subprocess through `rig.proc` keeps `rig.c4_okf` self-contained, and keeps the four
import-linter contracts intact. The scanner never imports the features it maps.

**Relations come from `grimp`.** It is already installed by import-linter.
- Imports are `imports` relations.
- A module that reaches a port is `reads` or `writes` on that external element. The ports are `rig.proc` git
  and gh, `rig.db`, the win32 adapters and the Chrome drivers.
- Anything the scanner can't classify is `unknown`.

### C# (Parquet.SourceGenerator)

The existing scan stays as it is: `.csproj` files are containers, namespaces are components, types are code,
and type references and the Roslyn call graph are the two pathways. On top of that:

- **Behaviours:**
  - public types and members of each packable project (`public-api`);
  - the generator's diagnostic IDs, read from `DiagnosticDescriptor` declarations (`diagnostic`);
  - the attributes users apply to opt in.
- **Tests:** test projects that reference a project, and the test classes that name a type, become each
  element's `tests[]`.

### TypeScript (design-system)

The scanner reads files and never runs Node, in the same way the C# scan never runs .NET.

| C4 level | Source | Discovered by |
|---|---|---|
| Container (2) | each workspace package and app (`packages/*`, `apps/*` from `pnpm-workspace.yaml`) | `package.json` `name`, `dependencies` on `workspace:*` (`imports`) |
| Component (3) | top-level directories under each package's `src/`; a barrel `index.ts` names the public ones | the layout, plus the barrel re-exports |
| Code (4) | modules (`.ts`, `.tsx`), with their exported symbols | `export` declarations |

- **Relations:** `import` and `export ... from` specifiers. They are resolved through `tsconfig` `paths`, the
  `exports` map in `package.json`, and relative paths. A specifier that can't be resolved is `unknown`, never
  dropped.
- **Behaviours:**
  - the package `exports` map, and the symbols each entry exports (`public-api`);
  - `package.json` scripts (`package-script`);
  - Storybook stories (`story`), which double as each component's tests along with `*.test.ts(x)` files.
- **Second pathway, optional:** a Node script in the design-system repo using the TypeScript compiler API can
  emit the same model with resolved imports. Its counts are scored against the regex pathway, as the Roslyn
  call graph is for C#. This is the "external producer" case, and it proves the schema stands on its own.

## Cleanup signals (`render_surface`)

The report gives one row per behaviour, sorted so the likeliest cuts come first:

| Signal | Source | Why it matters |
|---|---|---|
| last changed | `git log -1 --format=%cs -- <handler file>` | The cheapest decisive signal: untouched for months, with no tests, is a candidate. |
| tests | test functions that import or invoke the handler (grimp over `tests/`) | No test means behaviour nobody pins. |
| documented | mentions in `docs/` and in the help index | An undocumented command is unknown to agents. |
| allowlisted | `config/cli-allowlists.json` | Agents may run it unprompted, which suggests real use. |
| invoked by | scheduled task XML, launchd plists, hooks, other commands | A command something else calls cannot simply go. |
| overlaps | the same handler, or near-identical names, under several entry points | Candidates to merge, for example `help` and `status`, which rig and the standalone scripts both expose (G5 #56). |

Rolled up per container: commands, lines, median age, share with tests. This becomes the scorecard for G5
("One CLI root under rig", #56) and for cuts in the style of C5.

## Richer C4 views

`render_okf` writes more than boxes:
- **Element notes** list the role, entrypoints, tests, aliases with their sources, behaviours, and evidence
  links (blob URLs at the commit).
- **Relation labels** carry their type. The `## Derivation` note keeps the per-pathway counts.
- **Flows** become C4 `Dynamic` concepts. Each step links to its element.
- **Unknowns and mismatches** each get a findings section in `rig c4 check` and a panel in the viewer.

## Phases

- [ ] **0. Branch and tracking issue.**
  - Branch `c4-behaviour-map` off `origin/main`.
  - Open an issue for this plan and rename the branch `<n>-c4-behaviour-map`.
- [ ] **1. Schema.**
  - Write the `rig.c4_okf.model` dataclasses (new module; `derive.py` is already 520 lines).
  - Generate `schema/code-model.schema.json` from them.
  - Add `rig c4 schema --check`.
- [ ] **2. .NET onto the model.**
  - Change `dotnet_scan` to emit the model, and `render_okf` to read it.
  - **Gate:** `rig c4 derive dotnet ... --check` passes on `experiments/c4-okf/parquet-sourcegenerator`, with
    Parquet.SourceGenerator at `348590d`. The output must be byte-identical. If it isn't, the schema lost
    something.
- [ ] **3. Typer introspection.**
  - Write a subprocess helper that emits behaviours as JSON.
  - Test it on a small fixture package under `tests/` with two entry points and a nested group, not on rig.
- [ ] **4. Python scanner.**
  - Elements from `pyproject.toml` and the package layout, relations from `grimp`, behaviours from phase 3.
  - Add `rig c4 derive python REPO OUT`.
  - Fixture tests: determinism (a re-run writes nothing) and `unknown` marking.
- [ ] **4b. TypeScript scanner.**
  - Workspaces, the `exports` map, import resolution, and behaviours (exports, scripts, stories).
  - Add `rig c4 derive ts REPO OUT`.
  - Test it on a small fixture workspace under `tests/`: two packages, a `workspace:*` dependency, a barrel
    export, and one unresolvable import that must come out as `unknown`.
- [ ] **4c. C# behaviours.**
  - Add public API, diagnostics and tests to the .NET scan.
  - The phase 2 gate still holds for the C4 views. The new sections appear only in the model and in the
    surface report until the baseline is regenerated on purpose.
- [ ] **5. Surface report.**
  - Add `rig c4 surface MODEL`, which prints the table and the scorecard, with `--json`.
- [ ] **6. The three reference bundles.**
  - `rig/`: derive levels 2-4 beneath the hand-written context view.
  - `parquet-sourcegenerator/`: regenerate it with behaviours, pinned to a stated commit.
  - `design-system/`: write a context view by hand, then derive beneath it. Pin to `2eb0ec1` or the current
    main at the time.
  - Each bundle gets a lock file and a surface report, and the viewer's bundle picker lists all three.
  - Update `experiments/c4-okf/README.md`.
- [ ] **7. Cleanup proposals.**
  - Read the report and propose cuts and merges as issues. Each issue cites its row.
  - Nothing is deleted in this plan.

## Not in scope

- Renaming anything a mismatch names.
- Deleting commands. Phase 7 proposes; each cut lands on its own.
- Running Node or .NET from rig. Both scanners read files; compiler-backed producers live in their own repos.
