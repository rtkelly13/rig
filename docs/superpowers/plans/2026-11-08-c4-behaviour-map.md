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
3. A review of similar tools (2026-11-08). The model stays ours, because none of them carries both per-claim
   evidence and a behaviour surface. Their facts are taken in as inputs:

| Tool | Used as | What it supplies |
|---|---|---|
| tree-sitter `tags.scm` queries | **cheap pathway**, all languages | definitions and references from one engine, with a query file per language, instead of three regex scanners |
| SCIP indexers (`scip-python`, `scip-typescript`, `scip-dotnet`) | **precise pathway**, optional input | compiler-resolved references with symbol and position, in one Protobuf format |
| knip (TypeScript), vulture (Python) | cleanup signal | unused exports, files and functions |
| `git log --numstat` (CodeScene's ideas, built in) | cleanup signal | hotspots (churn × size) and change coupling |
| Backstage catalog vocabulary | schema shape | behaviours as elements, linked by `provides` and `consumes`; external state as resources |
| LikeC4 | renderer | a `.c4` export gets LikeC4's layout, dynamic views, viewer and MCP server |
| DuckDB (jQAssistant's idea) | query layer | architecture questions as SQL over the model |
| PageRank (Aider's repo map) | view selection | picks the primary nodes when a view would be too large |

## The code model (language-neutral)

A model is one JSON document validated by `schema/code-model.schema.json`. Pydantic dataclasses in
`rig.c4_okf.model` generate that schema, and `--check` fails if the checked-in copy drifts.

Any producer that writes the JSON is a scanner:
- the Python, C# and TypeScript scanners in rig;
- a Roslyn tool in a .NET repo;
- a TypeScript script in a Node repo.

The renderers only ever read the model.

```
            tree-sitter tags (cheap) ─┐
SCIP index, if given (precise) ───────┤
manifests, Typer, exports map ────────┼─> scan_{python,dotnet,ts} ─> code-model.json
knip / vulture JSON, git history ─────┘                                    │
                                     ┌─────────────────────────────────────┤
                                     ├─> render_okf     C4 concepts, levels 2-4; Dynamic views for flows
                                     ├─> render_likec4  a .c4 workspace
                                     ├─> render_surface the feature-surface report and cleanup signals
                                     └─> rig c4 query   DuckDB over the model
```

| Section | Fields | Notes |
|---|---|---|
| `source` | `repo`, `commit`, `date`, `dirty`, `web`, `scope[]`, `excluded[]`, `producer`, `inputs[]` | `date` is the commit date, so a re-run over one commit is byte-identical. `inputs` lists each external input (a SCIP index, knip or vulture output) with its tool, version and sha256. |
| `elements[]` | `id`, `kind`, `parent`, `name`, `language`, `path`, `symbol`, `summary`, `tests[]`, `aliases[]`, `facts{}`, `signals{}`, `tags[]` | `kind`: `person`, `system`, `container`, `component`, `code`, `behaviour`, `resource`, `external`. `parent` gives the C4 nesting. |
| `relations[]` | `from`, `to`, `type`, `evidence[]`, `pathways[]`, `status` | `type` is closed: `imports`, `calls`, `reads`, `writes`, `publishes`, `subscribes`, `invokes`, `provides`, `consumes`. `status` is `known` or `unknown`. A relation with no evidence must be `unknown`. |
| `flows[]` | `id`, `trigger`, `steps[]`, `outcome` | `trigger` is a behaviour element. Every step must name an existing element id. |
| `mismatches[]` | `word`, `code_name`, `path`, `change` | Listed only. Nothing is renamed. |
| `fingerprints{}` | element id → `sha256` over tracked paths and contents | Written to the lock, so a later run can name the stale elements. |

**Behaviours are elements, in the Backstage style.**
- A behaviour element has `facts.behaviour_kind`: one of `cli-command`, `http-route`, `scheduled-task`,
  `hook`, `mcp-tool`, `public-api`, `diagnostic`, `package-script` or `story`.
- It also has `facts.params` and `facts.help`, and its `symbol` is the handler.
- The code that implements it `provides` it. Whatever calls it (a scheduled task, a hook, another command)
  `consumes` it.
- This puts behaviours in the same graph as everything else, so "who uses this command" is the same query as
  "who imports this module".

**Resources are external state.**
- git, gh, `rig.db`, Chrome, win32, launchd and Orca are `resource` elements.
- A module reaching one is a `reads` or `writes` relation, the same as Backstage's `dependsOn` on a resource.

**Evidence** is `{path, symbol, line, pathway}`. `pathway` is one of:
- `tags`: tree-sitter;
- `scip`;
- `imports`: grimp, or a resolved import specifier;
- `typer`;
- `manifest`: `.csproj`, `package.json` or `pyproject.toml`;
- `history`: git.

A relation seen by several pathways lists each one. The per-pathway scorecard (`tags` only, `scip` only, both)
is computed from the model, as the `## Derivation` note already is for C#.

**Aliases** are `{word, source: {kind, ref}}`, where `kind` is one of `readme`, `docs`, `help`, `route`,
`issue` or `commit`. An alias that can't be found again in its source is dropped. Nothing is made up.

**Signals** are per element, filled by the surface pass (see below). Each signal records its source tool, so
the report can say where a number came from.

## The two pathways

**Cheap: tree-sitter tags.** One engine covers all three languages.
- Each language has a `tags.scm` query, vendored from the upstream grammar and trimmed. Captures named
  `definition.*` are definitions, and captures named `reference.*` are references.
- References are resolved to definitions by name within the import scope, the same rule the C# regex scan uses
  today.
- Grammars come from the per-language wheels (`tree-sitter-python`, `tree-sitter-typescript`,
  `tree-sitter-c-sharp`), pinned. These are the only new hard dependencies in this plan.
- The C# scan keeps its regex pathway until the phase 2 gate passes on the model. Phase 4c then moves it to
  tags, and the C# output must still pass `--check` or the difference is explained in the PR.

**Precise: SCIP, optional.**
- `--scip PATH` takes an index built in the target repo:
  - `scip-python index`;
  - `scip-typescript index`;
  - `scip-dotnet index`.
- rig reads the Protobuf and never runs Node or .NET itself. Each reference occurrence becomes evidence with
  `pathway: scip`, its symbol and its line.
- This replaces Parquet.SourceGenerator's `scripts/CallGraph.cs` input and the TypeScript compiler-API producer
  this plan used to propose. The Roslyn call-graph input stays accepted until the SCIP numbers match or beat
  it.
- Record each indexer's version in `source.inputs`.

**Experiment, 2026-11-08.** Each reference repo was indexed from a scratch clone, and the index was scored
against the existing pathways. The scripts were kept out of the repo.

| Indexer | Repo | Time | Index | Caller ranges (`enclosing_range`) |
|---|---|---|---|---|
| scip-dotnet v0.2.14 | Parquet.SourceGenerator `348590d` | 16-22 s | 285 docs, 101k occurrences, 8 MB | not emitted |
| scip-typescript v0.6.1 | design-system `2eb0ec1` | 43 s | 560 docs, 132k occurrences, 13 MB | on functions, methods, types and modules; not on `const` arrow functions |
| scip-python v0.6.8 | rig `src/` | 139 s | 421 docs, 102k references, 14 MB | not emitted |

**Results:**

- **C#: SCIP matches both existing pathways and labels what they couldn't.**
  - At namespace level it reproduces the checked-in bundle exactly: Parquet.SourceGenerator 16 edges and
    Legacy 8. It covers every Roslyn call-graph edge (11 and 5).
  - The 8 edges the bundle calls "type references only" are property and field reads on `Models` records:
    530 such reads in Parquet.SourceGenerator alone. The Roslyn call graph sees only method calls, and
    leaves 80-84% of call sites unresolved. SCIP lets these edges be typed as `reads`.
  - So the phase 2 gate can hold with SCIP as a third pathway, and `CallGraph.cs` can retire once 4d lands.
- **Python: SCIP covers 1,213 of grimp's 1,214 module edges and finds 251 more.**
  - 81 of the extra edges touch 26 modules grimp cannot see. These are all of `rig.devenv`'s
    `steps/`, `engine/`, `providers/`, `config/` and `doctor/`. They have no `__init__.py` under a regular
    package, so **import-linter's contracts do not cover them today**. File that as its own fix.
  - 57 go straight to the defining module through a re-export (`from rig.flags import FLAGS` lands on
    `rig.flags.registry`). That is more precise than grimp.
  - Most of the rest are a child referring to its parent package, via the first segment of
    `from desktop_manager.win32 import ...`. grimp leaves those out by design, and the reader should too.
- **TypeScript: workspace packages resolve only through source.**
  - design-system's `exports` map points at an unbuilt `dist/`, so all 73 of the site's imports of
    `@rtkelly-labs/design-system` came out unresolved.
  - Mapping the package to `src/index.ts` through `paths` resolved 2,097 references into source.
  - So the index is built with a source mapping: a `source` export condition with `customConditions`, or
    `paths`. Propose that in the design-system repo. A `dist/` build would resolve to `.d.ts` symbols
    instead.
- **Caller attribution works without `enclosing_range`.** Mapping each rig reference line to the innermost
  `def` places 82% of 19,022 cross-module references inside a function: 4,116 calls and 11,554 reads.
  - The rest are module level: imports, decorators and constants.
  - The experiment used `ast` ranges. The tags pass gives the same ranges for all three languages.

**Rules the reader must follow, all learned from the run:**

1. **scip-dotnet:** pass `--allow-global-symbol-definitions`.
   - Otherwise source symbols get no package, and a namespace keeps only its last segment:
     `Parquet.SourceGenerator.Emitter` and `...Legacy.Emitter` are both `Emitter/`.
   - With the flag, the package is the assembly, which gives the container directly.
   - A linked source file appears once per project that compiles it, so take a document's project from
     its symbols, never from its path.
2. **scip-python:**
   - pass `--environment` with JSON from `importlib.metadata`, because uv venvs have no `pip`;
   - put the venv's `bin/` first on `PATH`;
   - ignore the version for the repo's own package, because references carry the installed version
     (`rig 0.1.0`) while definitions carry `--project-version`;
   - every reference is ReadAccess, so roles cannot tell reads from writes in Python;
   - drop references to `../typings` stubs.
3. **scip-dotnet's SourceLink:** it fails when `origin` is a local path, which only matters for a clone.
   Projects that fail NuGet audit (Parquet.SourceGenerator's two AOT projects, `Microsoft.DotNet.ILCompiler`
   8.0.31) are still indexed.
4. **Relation types come from the symbol suffix:**
   - `().` is `calls`;
   - a term (`.`) is `reads`, or `writes` where the language sets WriteAccess;
   - a type (`#`) is a mention. It counts towards an edge, but it is not a call.
5. **Decoding:** `scip print --json` was used for the experiment. In rig, decode `index.scip` with a
   small protobuf wire decoder over only the fields used, which avoids a `protobuf` dependency.
   `scip-code/scip` (v0.10.0) is the format's home now.

## Mapping each language onto C4

### Python (rig)

| C4 level | rig source | Discovered by |
|---|---|---|
| Context (1) | hand-written `experiments/c4-okf/rig/system-context.md` | a person |
| Container (2) | each `[project.scripts]` entry point and top package (`rig`, `desktop_manager`, `repo_health`) | `pyproject.toml` |
| Component (3) | Typer sub-apps and feature packages (`rig.estate`, `rig.devenv`, ...) | Typer introspection, package layout |
| Code (4) | modules | tags, `grimp` |
| Behaviour | each command, route, scheduled task and hook | Typer introspection, route tables, task XML, hook config |
| Resource | git, gh, `rig.db`, Chrome, win32, launchd, Orca | the ports in `docs/target-architecture.md` |

**Behaviours come from Typer itself, never from a regex.**
- A subprocess imports each entry point's app.
- It walks `registered_commands` and `registered_groups` recursively.
- It prints JSON with each command's name, help, params, and handler module and qualname.

Running this as a subprocess through `rig.proc` keeps `rig.c4_okf` self-contained, and keeps the four
import-linter contracts intact. The scanner never imports the features it maps.

**Imports come from `grimp`**, which is already installed by import-linter. Tags supply references between
modules that grimp can't see, such as a callback passed by name.

### C# (Parquet.SourceGenerator)

The existing scan's shape stays: `.csproj` files are containers, namespaces are components, types are code.
On top of that:

- **Behaviours:**
  - public types and members of each packable project (`public-api`). Read `PublicAPI.Shipped.txt` where the
    repo has adopted PublicApiAnalyzers; otherwise use tags over `public` declarations. Adopting the analyzer
    is a change in that repo, proposed separately.
  - the generator's diagnostic IDs, read from `DiagnosticDescriptor` declarations (`diagnostic`);
  - the attributes users apply to opt in.
- **Tests:** test projects that reference a project, and the test classes that name a type, become each
  element's `tests[]`.

### TypeScript (design-system)

The scanner reads files and never runs Node.

| C4 level | Source | Discovered by |
|---|---|---|
| Container (2) | each workspace package and app (`packages/*`, `apps/*` from `pnpm-workspace.yaml`) | `package.json` `name`; `workspace:*` dependencies are `imports` |
| Component (3) | top-level directories under each package's `src/`; a barrel `index.ts` names the public ones | the layout, plus the barrel re-exports |
| Code (4) | modules (`.ts`, `.tsx`), with their exported symbols | tags |
| Behaviour | the `exports` map's entries and their symbols (`public-api`), `package.json` scripts (`package-script`), Storybook stories (`story`) | manifests, tags |

- **Relations:** `import` and `export ... from` specifiers. They are resolved through `tsconfig` `paths`, the
  `exports` map in `package.json`, and relative paths. A specifier that can't be resolved is `unknown`, never
  dropped.
- **Tests:** stories and `*.test.ts(x)` files.

## Cleanup signals (`render_surface`)

The report gives one row per behaviour, and per code element on request, sorted so the likeliest cuts come
first:

| Signal | Source | Why it matters |
|---|---|---|
| last changed | `git log -1 --format=%cs -- <file>` | Untouched for months, with no tests, is a candidate. |
| hotspot | commits × lines over a window (default 12 months), from `git log --numstat` | High churn in a large file is where cleanup pays off. Low churn in dead code is where it's safe. |
| change coupling | files that change in the same commits, as a share of their changes | Two commands always edited together are candidates to merge. A coupling across containers is a hidden dependency. |
| unused | knip JSON for TypeScript; vulture for Python, at confidence ≥ 80 | Exported or defined but never referenced. This is the strongest cut signal. |
| tests | test elements linked to it | No test means behaviour nobody pins. |
| documented | mentions in `docs/` and in the help index | An undocumented command is unknown to agents. |
| allowlisted | `config/cli-allowlists.json` | Agents may run it unprompted, which suggests real use. |
| consumed by | `consumes` relations: scheduled tasks, launchd, hooks, other commands | A behaviour something else consumes cannot simply go. |
| overlaps | the same handler, or near-identical names, under several entry points | Candidates to merge, for example `help` and `status`, which rig and the standalone scripts both expose (G5 #56). |

- **knip** runs in the target repo (`pnpm dlx knip --reporter json`), and the scanner reads its output with
  `--knip PATH`.
- **vulture** is pure Python, so rig adds it as a dependency and runs it itself.

Rolled up per container: behaviours, lines, median age, hotspot share, unused share, test share. This becomes
the scorecard for G5 ("One CLI root under rig", #56) and for cuts in the style of C5.

## Outputs

**OKF concepts (`render_okf`)** write more than boxes:
- **Element notes** list the role, tests, aliases with their sources, the behaviours it provides, its signals,
  and evidence links (blob URLs at the commit).
- **Relation labels** carry their type. The `## Derivation` note keeps the per-pathway counts.
- **Flows** become C4 `Dynamic` concepts. Each step links to its element.
- **Unknowns and mismatches** each get a findings section in `rig c4 check` and a panel in the viewer.
- **Primary nodes by PageRank.** When a view has more than 20 elements, PageRank over its relations picks
  the 20 most central. The rest fold into their parent with a count, and the view's notes list what was folded.

**LikeC4 (`render_likec4`)** writes one `.c4` workspace per bundle: element kinds, relations with their type as
the relationship kind, flows as dynamic views, and evidence links as element `link`s.
- Viewing it needs Node in the target environment (`npx likec4 serve`). rig only writes the files.
- If LikeC4's viewer and MCP server prove better than the hand-built OKF viewer, retiring that viewer becomes
  a follow-up decision. This plan doesn't make it.

**Queries (`rig c4 query`)** load a model into an in-memory DuckDB, with one table per section and evidence
unnested, and run SQL. Saved queries live beside the bundle as `*.sql`, starting with:
- behaviours with no tests and no consumers;
- relations that are `unknown`;
- change-coupled pairs that cross containers;
- behaviours that are unused and haven't changed in more than six months.

## Phases

- [ ] **0. Branch and tracking issue.**
  - Branch `c4-behaviour-map` off `origin/main`.
  - Open an issue for this plan and rename the branch `<n>-c4-behaviour-map`.
- [ ] **1. Schema.**
  - Write the `rig.c4_okf.model` dataclasses (new module; `derive.py` is already 520 lines), with behaviours
    and resources as element kinds and `provides`/`consumes` as relation types.
  - Generate `schema/code-model.schema.json` from them.
  - Add `rig c4 schema --check`.
- [ ] **2. .NET onto the model.**
  - Change `dotnet_scan` to emit the model, and `render_okf` to read it.
  - **Gate:** `rig c4 derive dotnet ... --check` passes on `experiments/c4-okf/parquet-sourcegenerator`, with
    Parquet.SourceGenerator at `348590d`. The output must be byte-identical. If it isn't, the schema lost
    something.
- [ ] **3. Tags engine and Typer introspection.**
  - `rig.c4_okf.tags`: load a grammar and its `tags.scm`, and return definitions and references with lines.
    Test it on one small fixture file per language.
  - Write a subprocess helper that emits Typer behaviours as JSON. Test it on a small fixture package under
    `tests/` with two entry points and a nested group, not on rig.
- [ ] **4. Python scanner.**
  - Elements from `pyproject.toml` and the package layout, imports from `grimp`, references from tags,
    behaviours from Typer.
  - Add `rig c4 derive python REPO OUT`.
  - Fixture tests: determinism (a re-run writes nothing) and `unknown` marking.
- [ ] **4b. TypeScript scanner.**
  - Workspaces, the `exports` map, import resolution, tags, and behaviours (exports, scripts, stories).
  - Add `rig c4 derive ts REPO OUT`.
  - Test it on a small fixture workspace under `tests/`: two packages, a `workspace:*` dependency, a barrel
    export, and one unresolvable import that must come out as `unknown`.
- [ ] **4c. C# onto tags, and C# behaviours.**
  - Move the reference pathway from regex to tags. Explain any `--check` difference in the PR.
  - Add public API, diagnostics and tests.
- [ ] **4d. SCIP ingestion.**
  - Add `--scip PATH` to all three `derive` commands.
  - Score `tags` against `scip` per bundle. Build each index in its own repo, never from rig.
  - Gate: on Parquet.SourceGenerator, the SCIP pathway finds at least what `CallGraph.cs` does.
- [ ] **5. Signals and the surface report.**
  - History pass: last changed, hotspot, and change coupling from `git log --numstat`.
  - vulture for Python, run by rig. knip for TypeScript, read from `--knip PATH`.
  - Add `rig c4 surface MODEL`, which prints the table and the scorecard, with `--json`.
- [ ] **6. Outputs.**
  - PageRank selection of primary nodes in `render_okf`.
  - `render_likec4` and `rig c4 export likec4 MODEL OUT`.
  - `rig c4 query MODEL SQL|FILE` over DuckDB, with the saved queries above.
- [ ] **7. The three reference bundles.**
  - `rig/`: derive levels 2-4 beneath the hand-written context view.
  - `parquet-sourcegenerator/`: regenerate it with behaviours, pinned to a stated commit.
  - `design-system/`: write a context view by hand, then derive beneath it. Pin to `2eb0ec1` or the current
    main at the time.
  - Each bundle gets a lock file, a surface report and a `.c4` export, and the viewer's bundle picker lists all
    three.
  - Update `experiments/c4-okf/README.md`.
- [ ] **8. Cleanup proposals.**
  - Read the reports and propose cuts and merges as issues. Each issue cites its row and the query that found
    it.
  - Nothing is deleted in this plan.

## Not in scope

- Renaming anything a mismatch names.
- Deleting commands. Phase 8 proposes; each cut lands on its own.
- Running Node or .NET from rig. SCIP indexes and knip output are built in the target repo and passed in.
- Adopting PublicApiAnalyzers in Parquet.SourceGenerator. Propose it there.
- Retiring the OKF viewer in favour of LikeC4.
