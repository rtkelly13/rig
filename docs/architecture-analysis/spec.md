# Architecture Analysis Specification (`rig arch`)

> **Status:** Design specification (no implementation).
> **Tracking issue (graph schema & diffs):** [rtkelly-labs/Diffra#162](https://github.com/rtkelly-labs/Diffra/issues/162)
> **Governing docs:** [AGENTS.md](../../AGENTS.md), [docs/target-architecture.md](../target-architecture.md), [docs/web-routes.md](../web-routes.md), and `rtkelly-labs/Diffra` (`docs/datasets.md`, `docs/protocol.md`).

## 1. Context, Goals, and Non-Goals

The personal code estate spans five language ecosystems across `personal/`, `rtkelly-labs/`, and `Resultful/`:

- **.NET 10 / 11 (C# and F#):** `rig`, `Parquet.SourceGenerator`, `Parquet.TypeProvider` (F#), `Lake.NET`, `Diffra`, `Diffra.Guardrails`, `diffra-pro`, `Arrow.SourceGenerator`, `parquet-dotnet`, `oxbow`, `Resultful`, `Union.Assertions`, `ProceduralGeneration3DMazes` (Godot 4 / C#).
- **Python (`uv`):** `hearth`, `ynab-budget-companion`, `Diffra.Guardrails`, `github-actions`, `AWSBatch-MapReduce`, `rig/tools/image-drift`.
- **TypeScript / React (`pnpm`, Next.js, Node):** `blog`, `design-system`, `mermaid-toolkit`, `docs`, `hearth`, `ynab-budget-companion`, `Diffra.Guardrails`, `rig/web`.
- **Rust and Go:** work repos and future projects outside `personal/`.

Every language hits the same structural drift: dependency cycles between namespaces or modules, upward layer violations, and sibling features reaching directly into one another instead of pushing shared primitives down a layer.

### The Core Lesson from Prior Art (`30-break-core-cycles`)

On branch `30-archunit-cycle-rule` / `30-break-core-cycles`, `rig` adopted `TngTech.ArchUnitNET` (`0.13.5`) in `tests/Rig.Architecture.Tests/CycleTests.cs` with `SliceRuleDefinition.Slices().Matching("Rig.Core.(*)..").Should().BeFreeOfCycles()`. It found **5** namespace cycles across `Rig.Core` and `Rig.Cli`. A hand-written graph built from `using` directives had found only **2**.

Why: `using` directives miss fully qualified references, inherited base types, generic type arguments, custom attributes, global usings, and compiler-synthesized references. Compiled IL sees every real type reference.

**Design rule:** Prefer tools that resolve real symbols through a compiler, bytecode/IL, or HIR over import/regex scrapers. Where a language ecosystem lacks a lightweight symbol-level tool (notably dynamic Python), use the best static AST/module resolver available and **record the resolution fidelity explicitly** on every emitted graph so consumers never mistake import scraping for symbol resolution.

### Goals

1. Provide one language-neutral dependency graph model, rule evaluator, diff engine, CLI surface (`rig arch`), web visualizer (`rig web`), and Diffra dataset contract across every estate language.
2. Wrap proven open-source tools behind one narrow port (`IArchitectureExtractor`) executed through `IProc` — never write language parsers or type-checkers in `rig`.
3. Enforce [target-architecture.md](../target-architecture.md) invariants across repos: layers (`composition > features > adapters > domain > leaves`), acyclicity at every depth, feature independence, and 3-step ratcheted gate rollouts with explicit exceptions.
4. Surface PR architecture deltas in Diffra ("surface, do not enforce" in the Delta: HTML for people, Markdown for agents) and inspect any repo interactively in `rig web` as a layered DAG.

### Non-Goals

- Writing custom parsers, name resolvers, or type-checkers for any language.
- Replacing fast in-repo unit-test architecture assertions (e.g., `tests/Rig.Architecture.Tests`) where a repo wants sub-second feedback inside `dotnet test`.
- Replacing `rig c4` human-authored narrative bundles (though `rig arch graph` may later replace `Rig.Core.C4.DotnetScan`'s heuristic edge scraping as an upstream input).
- Automated refactoring (`--apply` mutating source files).

---

## 2. Open-Source Tool Survey

### Resolution Fidelity Taxonomy

Every wrapped tool is classified by what its edges actually mean. This value is written into the normalized graph's `analyzer.resolution` field:

| Fidelity | Meaning | Sees | Blind spots |
| :--- | :--- | :--- | :--- |
| `il-symbol` | Compiled .NET IL / metadata inspection (Mono.Cecil) | Every type, member, generic argument, attribute, inheritance, and compiler-generated reference across C# and F# | Requires a build first; compile-time constants inlined by compiler; source line numbers require portable PDBs |
| `hir-symbol` | Compiler/IDE semantic HIR (`rust-analyzer` / Roslyn) | Every resolved symbol, trait impl, method call, macro expansion, and visibility boundary | Requires valid project manifest/toolchain; slower than syntax-only scans |
| `compiler-package` | Language toolchain package loader (`go list`) | Exact compiler-resolved package import graph (production + test packages) | Package granularity only (not intra-package symbol graph) |
| `compiler-module` | Compiler pre-processor + module resolver (`tsc` + `enhanced-resolve`) | Exact file/module imports, `tsconfig.json` paths, `package.json` exports, and `type-only` vs runtime imports | Barrel re-exports attribute edges to the barrel unless traced; dynamic `import(expr)` with runtime strings |
| `import-ast` | Static AST parsing of `import` / `from` statements (`grimp`) | Static imports, relative imports, `if TYPE_CHECKING:` guards, exact file and line numbers | Dynamic `importlib.import_module()`, runtime monkey-patching, attribute-level symbol resolution |
| `text-scrape` | Regex or lexical scanning of source text | Explicit textual import lines only | Misses qualified references, aliases, macros, re-exports, global imports (**rejected**) |

### Language-by-Language Survey

#### .NET (C# and F#)

| Tool | Repo / Source | License | Maintenance | Mechanism & Fidelity | Output Format | Verdict |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **ArchUnitNET** | [TNG/ArchUnitNET](https://github.com/TNG/ArchUnitNET) | Apache-2.0 | Active (`v0.13.5` on NuGet; already pinned on `30-archunit-cycle-rule`) | Mono.Cecil IL inspection (`il-symbol`); analyzes both C# and F# compiled DLLs | In-process .NET `Architecture` object graph (`IType`, `TypeDependency`, `Slices`) | **Recommend** (via `Rig.Arch.Dotnet` sidecar) |
| **NetArchTest** | [BenMorris/NetArchTest](https://github.com/BenMorris/NetArchTest) / [eNhancedEdition](https://github.com/B3njamin0/NetArchTest.eNhancedEdition) | MIT | Upstream stagnant at `v1.3.2`; community fork active | Mono.Cecil IL inspection (`il-symbol`) | Pass/fail `TestResult` with failing type names only; no slice cycle API or graph model | **Retire** (replace existing `LayerTests.cs` usage with ArchUnitNET) |
| **NsDepCop** | [realvizu/NsDepCop](https://github.com/realvizu/NsDepCop) | **GPL-2.0** | Active (`v3.3.x`, supports C# 14) | Roslyn compiler analyzer (`hir-symbol`) | MSBuild/IDE compiler diagnostics (`NSDEPCOP01`); XML config; no graph JSON export; **C#/VB only (no F#)** | **Reject** (GPL-2.0 copyleft, no F#, no graph export) |

**Why ArchUnitNET:** Apache-2.0, actively maintained, already validated on `rig` (`30-break-core-cycles`), inspects compiled IL via Mono.Cecil so both C# and F# (`Parquet.TypeProvider`) work identically, and exposes `Architecture` / `IType` / `TypeDependency` programmatically so a thin sidecar (`Rig.Arch.Dotnet`, modeled on `src/Rig.Paket`) can emit the normalized graph JSON without pulling `Mono.Cecil` or `ArchUnitNET` into `Rig.Core`. Consolidating onto ArchUnitNET also lets `rig` drop `NetArchTest.Rules` rather than carrying two Cecil wrappers.

#### Python

| Tool | Repo / Source | License | Maintenance | Mechanism & Fidelity | Output Format | Verdict |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **grimp** (engine behind **import-linter**) | [python-grimp/grimp](https://github.com/python-grimp/grimp), [seddonym/import-linter](https://github.com/seddonym/import-linter) | BSD-2-Clause | Active; Grimp's parser was rewritten in Rust for fast static graph construction | Static Rust AST import parser (`import-ast`); handles relative imports, `if TYPE_CHECKING:` (`exclude_type_checking_imports`), and line-level details via `get_import_details()` | Python `ImportGraph` API (easily serialized to JSON by a ~25-line emitter); `import-linter` adds CLI contract checks & UI | **Recommend** (`grimp` for extraction; `import-linter` optional per-repo) |
| **pydeps** | [thebjorn/pydeps](https://github.com/thebjorn/pydeps) | BSD-2-Clause | Active (`v3.0.9`) | `modulefinder` / bytecode import tracing against live `sys.path` (`import-ast` / runtime-path dependent) | Graphviz DOT/SVG, JSON via `--show-deps --no-output` and `--externals` | **Reject** (requires importable env, drops unreferenced modules by default, no line-level evidence) |
| **tach** *(noted alternative)* | [tach-org/tach](https://github.com/tach-org/tach) | MIT | Active (Rust core, Python CLI) | Parallel Rust AST import parser (`import-ast`) | CLI check, `tach show` graph/DOT, strict `__all__` public-interface enforcement via `tach.toml` | **Alternative** (strong if Python repos want decentralized `tach.toml` interface fences; narrower graph API than `grimp`) |

**Why Grimp:** BSD-2-Clause, Rust-accelerated AST parsing, no target code execution required, first-class `TYPE_CHECKING` separation, and `ImportGraph.get_import_details(importer, imported)` returns exact `line_number` and `line_contents` for every edge. We wrap `grimp` directly rather than parsing `import-linter`'s terminal output because `rig arch` owns the cross-language graph and rule engine; Python repos can still run `import-linter` locally if they want native Python CI contracts.

#### TypeScript / JavaScript

| Tool | Repo / Source | License | Maintenance | Mechanism & Fidelity | Output Format | Verdict |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **dependency-cruiser** | [sverweij/dependency-cruiser](https://github.com/sverweij/dependency-cruiser) | MIT | Very active (`v18.x`) | TypeScript Compiler API (`ts.preProcessFile` / `tsPreCompilationDeps`) + `webpack/enhanced-resolve` (`compiler-module`); respects `tsconfig.json` `paths`, `baseUrl`, `package.json` `exports`, pnpm workspaces, and flags `type-only` vs runtime imports | Rich, schema-documented JSON (`--output-type json`), DOT, Mermaid, HTML, exit codes | **Recommend** |
| **madge** | [pahen/madge](https://github.com/pahen/madge) | MIT | Low activity (`v8.0.0` mid-2024; occasional TS parser lag on newer TS versions) | `@typescript-eslint/typescript-estree` + filing resolver (`import-ast` / `compiler-module`) | Minimal JSON (`{ "file": ["dep"] }`), `--circular` list, DOT/SVG; no `type-only` distinction or edge metadata | **Reject** |

**Why dependency-cruiser:** MIT, actively maintained (`v18.x`), handles Next.js / React / pnpm monorepos and `tsconfig.json` path aliases accurately, distinguishes `type-only` imports from runtime imports (essential for triaging TypeScript cycles), and emits comprehensive structured JSON natively with zero wrapper script.

#### Rust

| Tool | Repo / Source | License | Maintenance | Mechanism & Fidelity | Output Format | Verdict |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **cargo-modules** | [regexident/cargo-modules](https://github.com/regexident/cargo-modules) | MPL-2.0 | Active (`v0.28.0`) | Built on `rust-analyzer` (`ra_ap_hir`, `ra_ap_ide`) (`hir-symbol`); sees real module ownership, `use` paths, traits, types, functions, and `--cfg-test` | Graphviz DOT (`cargo modules dependencies --lib --no-externs --no-sysroot`), CLI tree, built-in `--acyclic` check | **Recommend** (plus `cargo metadata` for workspace crate edges) |

**Why cargo-modules:** True HIR-level symbol resolution via `rust-analyzer` rather than `use`-statement scraping, actively maintained (`v0.28.0`), and directly models Rust's module tree with `--no-externs`, `--no-sysroot`, and `--acyclic`. MPL-2.0 is file-level weak copyleft and safe to invoke as an external subprocess via `IProc`. Its DOT output has a small, regular grammar that `RustArchAdapter` parses directly (without requiring Graphviz `dot` to be installed). For multi-crate workspaces, `cargo metadata --format-version 1` (Apache-2.0/MIT, built into Cargo) supplies inter-crate edges.

#### Go

| Tool | Repo / Source | License | Maintenance | Mechanism & Fidelity | Output Format | Verdict |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **`go list -json`** | Standard Go toolchain ([pkg.go.dev/cmd/go](https://pkg.go.dev/cmd/go)) | BSD-3-Clause | Active (Go core team) | Go compiler package loader (`compiler-package`); returns exact `ImportPath`, `Imports`, `TestImports`, `XTestImports`, `GoFiles`, `Module` | Streamed JSON objects natively | **Recommend** |
| **goda** | [loov/goda](https://github.com/loov/goda) | MIT | Maintained (rolling `@latest`) | Wraps `golang.org/x/tools/go/packages` (`compiler-package`) | Graphviz DOT, graph algebra queries, binary-size `cut` analysis (no raw JSON graph schema) | **Optional companion** (not required by `rig`) |

**Why `go list -json`:** Zero external dependencies (obeying "a new dependency must replace more code than it costs"), native JSON directly from the Go compiler's package loader, and full separation of `Imports`, `TestImports`, and `XTestImports`. Note that Go's compiler already forbids package import cycles at compile time; for Go repos, `rig arch` delivers **layering rules, feature independence, `xtest` coupling visibility, and PR edge diffs**.

#### Multi-Language Options Evaluated

| Tool / Standard | Repo / Source | License | Maintenance | Mechanism & Fidelity | Coverage & Limitations | Verdict |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **emerge** | [glato/emerge](https://github.com/glato/emerge) | MIT | Dormant / low activity (last major release mid-2024) | File-level regex/lexical scrapers (`text-scrape`) | Misses Rust and C# IL symbol resolution; browser-UI-first | **Reject** (repeats the `using`-scraper failure mode) |
| **multilang-depends** | [multilang-depends/depends](https://github.com/multilang-depends/depends) | MIT | Academic/research active | ANTLR / tree-sitter AST extraction (`import-ast` + heuristic symbol matching) | Core focus is Java, C/C++, Python, Ruby; lacks first-class C#/F#, modern TS/Next.js, Rust, Go; adds JVM runtime | **Reject** |
| **tree-sitter / stack-graphs** | [tree-sitter](https://github.com/tree-sitter/tree-sitter), [github/stack-graphs](https://github.com/github/stack-graphs) | MIT / Apache-2.0 | `tree-sitter` active; **`github/stack-graphs` is archived and unmaintained** | Concrete syntax trees only; cross-file binding rules must be authored per language | Building name resolution on raw tree-sitter means writing analyzers per language | **Reject** |
| **LSIF** | [microsoft/lsif-node](https://github.com/microsoft/lsif-node) | MIT | **Deprecated** (superseded by SCIP) | LSP dump as NDJSON graph (`hir-symbol`) | Slow, huge outputs, replaced across the industry by SCIP | **Reject** |
| **SCIP** (`scip-dotnet`, `scip-typescript`, `scip-python`, `scip-go`, `rust-analyzer scip`) | [sourcegraph/scip](https://github.com/sourcegraph/scip) | Apache-2.0 | Active industry standard | Compiler/type-checker symbol indexers emitting `.scip` Protobuf (`hir-symbol`) | Best-in-class symbol fidelity, **but** `scip-dotnet` uses Roslyn and **does not support F#** (`Parquet.TypeProvider`), and running full SCIP indexers + protobuf decoding is heavier than native wrappers for Phase 1 | **Defer as future drop-in adapter** (`ScipAdapter`) |

### Summary Recommendation

| Language | Recommended Tool | Fidelity | Invocation via `IProc` |
| :--- | :--- | :--- | :--- |
| **.NET (C# & F#)** | `TngTech.ArchUnitNET` (`0.13.5+`) | `il-symbol` | `Rig.Arch.Dotnet` sidecar (stdin/stdout JSON) |
| **TypeScript / JS** | `dependency-cruiser` (`v18+`) | `compiler-module` | `pnpm exec depcruise --output-type json` |
| **Python** | `grimp` | `import-ast` | `uv run --with grimp python -c <emitter>` |
| **Rust** | `cargo-modules` + `cargo metadata` | `hir-symbol` | `cargo modules dependencies --lib --no-externs --no-sysroot` |
| **Go** | `go list -json ./...` | `compiler-package` | `go list -json ./...` |

---

## 3. Normalized Language-Neutral Graph Model (JGF v2.1 + SCIP Profile)

Rather than inventing an incompatible custom graph format, `rig arch` and `Diffra` co-opt **two established standards** at their natural seam (formalised in [rtkelly-labs/Diffra#162](https://github.com/rtkelly-labs/Diffra/issues/162)):

1. **SCIP (`sourcegraph/scip`, `scip.proto`)** for **direct high-fidelity ingestion (`--from-scip <index.scip>`) and canonical vocabulary**: `Language` enum names (`CSharp`, `FSharp`, `Python`, `TypeScript`, `Rust`, `Go`), strict POSIX `relative_path`, `SymbolRole` bitflags (`Definition`, `Import`, `Test`, `Generated`), `Relationship` kinds (`reference`, `implementation`, `type_definition`), and SCIP symbol descriptor strings. Folding a `.scip` Protobuf into module edges maps each `Document` (or symbol `<namespace>/` prefix) to its node and rolls cross-module `Occurrence`s and `Relationship`s into bounded evidence-backed edges.
2. **JSON Graph Format v2.1 (`jsongraph/json-graph-specification`, `json-graph-schema_v2.json`)** for the **formalised interchange schema (`arch-graph-v1.schema.json`)**: valid JGF v2.1 out of the box, with `{ "graphs": [...] }` for multi-language repos, `nodes` as a **keyed object** (matching Diffra's keyed-collection comparator directly), canonical edge IDs (`<source>-><target>`), and strictly typed `metadata` sub-schemas (`additionalProperties: false`) borrowing `dependency-cruiser`'s `typeOnly` and Robert Martin `instability` ($I = C_e / (C_a + C_e)$).

### Determinism and Canonicalization Rules

To satisfy both `rig`'s strict JSON boundary and Diffra's JCS-compatible protocol (`Diffra/docs/protocol.md`, `Diffra/docs/datasets.md`):

1. **Ordinal sorting everywhere:** `nodes` keys, `edges`, `cycles`, `evidence`, and `warnings` are sorted by `StringComparer.Ordinal` on their canonical IDs.
2. **Repo-relative POSIX paths:** All paths use forward slashes (`/`), relative to the repository root, with no `.` or `..` segments (matching SCIP's `Document.relative_path` contract). Paths outside the repo are rejected or normalized as `<outside>/<sha256[..12]>/<filename>`.
3. **No binary floats or volatile fields in identity:** Counts are integers (or canonical decimal strings inside Diffra datasets; `instability` uses decimal strings). Machine paths and timestamps live outside the semantic graph hash.
4. **Deterministic cycle IDs:** Strongly connected components (SCCs) are computed via Tarjan's algorithm over ordinal-sorted adjacency lists, reusing `cycle:<sha256[..12]>` over sorted member IDs joined by `|` — identical to `Rig.Core.Connectivity.Condensation.CycleId`.
5. **Bounded evidence with exact counts:** Each edge stores `weight` (exact total number of distinct symbol/import references backing the edge) and `evidence` (up to `maxEvidencePerEdge`, default `20`, sorted by `relativePath`, `line`, `sourceSymbol`, `targetSymbol`).

### Core Schema (`arch-graph-v1.schema.json`, JGF v2.1 Profile)

```json
{
  "graphs": [
    {
      "id": "dotnet",
      "label": "rtkelly13/rig (dotnet)",
      "directed": true,
      "type": "rig/arch-graph@1",
      "metadata": {
        "repo": "rtkelly13/rig",
        "commit": "ea4656e7...",
        "analyzer": {
          "id": "dotnet-archunit",
          "tool": "TngTech.ArchUnitNET",
          "toolVersion": "0.13.5",
          "language": "CSharp",
          "resolution": "il-symbol"
        },
        "granularity": "namespace",
        "layers": ["composition", "features", "adapters", "domain", "leaves"],
        "cycles": {
          "cycle:a1b2c3d4e5f6": {
            "members": ["Rig.Core.A", "Rig.Core.B"],
            "edgeIds": ["Rig.Core.A->Rig.Core.B", "Rig.Core.B->Rig.Core.A"]
          }
        },
        "summary": {
          "nodeCount": 38,
          "edgeCount": 94,
          "cycleCount": 0,
          "featureCrossEdgeCount": 0,
          "layerViolationCount": 0,
          "unassignedNodeCount": 0
        },
        "warnings": []
      },
      "nodes": {
        "Rig.Core.Estate": {
          "label": "Estate",
          "metadata": {
            "kind": "namespace",
            "language": "CSharp",
            "project": "Rig.Core",
            "layer": "features",
            "slice": "Estate",
            "path": "src/Rig.Core/Estate",
            "fileCount": 33,
            "symbolCount": 64,
            "fanIn": 2,
            "fanOut": 6,
            "instability": "0.750000"
          }
        },
        "Rig.Core.Text": {
          "label": "Text",
          "metadata": {
            "kind": "namespace",
            "language": "CSharp",
            "project": "Rig.Core",
            "layer": "leaves",
            "slice": null,
            "path": "src/Rig.Core/Text",
            "fileCount": 8,
            "symbolCount": 14,
            "fanIn": 14,
            "fanOut": 0,
            "instability": "0.000000"
          }
        }
      },
      "edges": [
        {
          "id": "Rig.Core.Estate->Rig.Core.Text",
          "source": "Rig.Core.Estate",
          "target": "Rig.Core.Text",
          "relation": "symbol",
          "directed": true,
          "metadata": {
            "weight": 9,
            "layerRelation": "down",
            "sameFeatureSlice": false,
            "cyclic": false,
            "typeOnly": false,
            "evidence": [
              {
                "relativePath": "src/Rig.Core/Estate/SyncRunner.cs",
                "line": 42,
                "sourceSymbol": "Rig.Core.Estate.SyncRunner",
                "targetSymbol": "Rig.Core.Text.RepoSlug",
                "roles": ["ReadAccess"],
                "relationship": "reference"
              }
            ],
            "evidenceTruncated": false
          }
        }
      ]
    }
  ]
}
```

### Node Identity Normalization per Language

| Language | Canonical Node `id` | `kind` | `project` | Slice Depth Example (`depth: 1`) |
| :--- | :--- | :--- | :--- | :--- |
| **.NET (C# / F#)** | Full CLR namespace (e.g., `Rig.Core.Desktop.Windows`) | `namespace` | Assembly name (`Rig.Core`) | `Rig.Core.Desktop` |
| **TypeScript / JS** | Repo-relative module path without extension (e.g., `web/ops/OpsJobs` or `src/features/auth/login`) | `module` | Workspace package name (`@rtkelly-labs/design-system`) | `src/features/auth` (directory depth) |
| **Python** | Dotted Python module path (e.g., `hearth.fitness.sync`) | `module` | Distribution/root package (`hearth`) | `hearth.fitness` |
| **Rust** | Crate-qualified module path (e.g., `my_crate::storage::wal`) | `module` | Cargo crate name (`my_crate`) | `my_crate::storage` |
| **Go** | Module-relative or full import path (e.g., `github.com/org/repo/internal/sync`) | `package` | Go module path | `internal/sync` |

### Slices and Depth Projection

A **slice projection** folds a raw `ArchGraph` onto a coarser depth (for example, collapsing `Rig.Core.Desktop.Windows` and `Rig.Core.Desktop.Mac` into `Rig.Core.Desktop`, or folding TS files under `src/features/<name>/**` into `src/features/<name>`). Projection is a pure function `ArchGraph -> SliceSpec -> ArchGraph`:

- Self-edges produced by collapsing two nodes into the same slice are dropped.
- Parallel edges between two slices merge by summing `weight` and taking the deterministically sorted union of `evidence` (capped at `maxEvidencePerEdge`).
- Cycle detection (`Condensation.Condense`) runs on **both** the full-depth graph ("acyclic at every depth, namespaces included") and every declared slice rule.

### Multi-Language Repositories

Several estate repos contain two languages (e.g., `rig` has `.NET` + `web/` TypeScript + `tools/image-drift` Python; `hearth` and `ynab-budget-companion` have Python + React/TypeScript). A repo config may declare multiple **targets** (each with its own language, root, and rules). Each target produces one `ArchGraph` keyed by `targetId` (e.g., `dotnet`, `web`, `backend`), and `rig arch graph` / `rig web` can display them individually or as a multi-target bundle without forcing artificial cross-language edges.

---

## 4. Rules Model and Ratchets

Policy lives in a declarative JSON file (`.rig-arch.json`), decoded into typed records with source-generated `System.Text.Json` and validated on load. Unknown fields fail validation.

### Rule Primitives

1. **Layers (`layers`):** Ordered list from highest (index `0`, e.g. `composition`) to lowest (last index, e.g. `leaves`). Each layer declares `id`, `match` patterns (glob over canonical node IDs), and `allowSameLayer` (boolean; `false` for `features` so sibling features cannot talk sideways, `true` or `false` for other layers). By default, references may only point **downward** (`targetLayerIndex > sourceLayerIndex`), or within the same layer when `allowSameLayer: true` (still subject to slice independence and acyclicity).
2. **Feature Independence (`independence`):** A named rule declaring a slice pattern (e.g., `Rig.Core.(*)..` restricted to nodes in the `features` layer). Every edge where `sourceSlice != targetSlice` and both slices belong to the independent set is flagged as a `feature-independence` violation and counted in `featureCrossEdgeCount`.
3. **Cycle Freedom (`acyclic`):** List of slice specs (including `depth: "all"` for every node at full granularity, plus coarser depths like `depth: 1` inside a root namespace). Any SCC with `members.Count > 1` (or self-loop where applicable) emits a `cycle` violation keyed by `cycle:<sha256[..12]>`. Optionally `ignoreEdgeKinds: ["type-only"]` for TypeScript repos that allow type-only circular references while banning runtime cycles.
4. **Explicit Allow / Forbid Rules (`edges`):** Targeted rules (`effect: "forbid" | "allow"`, `from`, `to`, optional `kinds` filter) for specific constraints such as "Core never depends on `Spectre.Console` or `Microsoft.AspNetCore`" or "No production module imports from `tests/**`".
5. **Unassigned Nodes (`unassignedNodes`):** `"error" | "warn" | "ignore"` (default `"warn"` during adoption, `"error"` once layered). Catches newly created namespaces or top-level directories that forgot to join a layer.

### Ratchets: Explicit Exceptions, Never Opaque Baselines

Per [docs/target-architecture.md](../target-architecture.md#enforcement):

> Each check fails on any new violation; there is no baseline file. New gates land in three steps: add the check with today's violations listed as explicit exceptions, migrate the code, then delete the exceptions in a separate PR.

The rule model enforces this directly:

- Every temporary exemption is an entry in `exceptions` naming the exact violation key (`rule`, `from`, `to`, or `cycleId`), a human `reason`, and a tracking `issue` reference (plus optional `expires` date).
- **One-way ratchet (`stale-exception`):** When a refactor removes a previously exempted edge or breaks an exempted cycle, `rig arch check` emits a `stale-exception` finding (failing CI under `--fail-on-stale-exceptions` or `--strict`), forcing the PR that fixed the violation to delete the exception so it can never silently regress.
- **No wildcard blanket exceptions:** Exception `from` and `to` must match exact node IDs (or an exact `cycleId`), preventing a single exception from masking newly added violations.

### Concrete Example (`.rig-arch.json` for `rig`)

```json
{
  "schema": "rig/arch-config@1",
  "targets": [
    {
      "id": "dotnet",
      "language": "dotnet",
      "dotnet": {
        "solution": "rig.slnx",
        "assemblies": ["Rig.Core", "Rig.Cli", "Rig.Web"],
        "excludeNamespaces": ["Coverlet.*", "Windows.Win32.*", "System.*", "Microsoft.*"]
      },
      "layers": [
        { "id": "composition", "match": ["Rig.Cli", "Rig.Web"], "allowSameLayer": false },
        { "id": "features", "match": ["Rig.Cli.*", "Rig.Web.*", "Rig.Core.Estate*", "Rig.Core.Desktop*", "Rig.Core.Chrome*", "Rig.Core.Governance*", "Rig.Core.Vault*", "Rig.Core.ReviewQueue*", "Rig.Core.Jobs*", "Rig.Core.C4*", "Rig.Core.Connectivity*", "Rig.Core.Architecture*"], "allowSameLayer": false },
        { "id": "adapters", "match": ["Rig.Core.Processes*", "Rig.Core.GitHub*", "Rig.Core.Browser*", "Rig.Core.Storage*"], "allowSameLayer": false },
        { "id": "domain", "match": ["Rig.Core.Graphs*", "Rig.Core.Reconciliation*", "Rig.Core.Policy*"], "allowSameLayer": true },
        { "id": "leaves", "match": ["Rig.Core", "Rig.Core.Roots*", "Rig.Core.Text*", "Rig.Core.Files*", "Rig.Core.Config*", "Rig.Core.Otel*", "Rig.Core.Observability*"], "allowSameLayer": true }
      ],
      "rules": {
        "unassignedNodes": "error",
        "acyclic": [
          { "id": "all-namespaces", "scope": "Rig.*", "depth": "all" },
          { "id": "core-top-level", "scope": "Rig.Core.*", "depth": 1 }
        ],
        "independence": [
          { "id": "core-features-independent", "layer": "features", "scope": "Rig.Core.*", "depth": 1 }
        ],
        "edges": [
          { "id": "core-no-presentation", "effect": "forbid", "from": "Rig.Core*", "to": ["Rig.Cli*", "Rig.Web*", "Spectre.Console*", "Microsoft.AspNetCore*"] }
        ]
      },
      "exceptions": [
        {
          "rule": "core-features-independent",
          "from": "Rig.Core.Estate",
          "to": "Rig.Core.Orca",
          "reason": "Temporary bridge until Orca workspace discovery moves to adapters",
          "issue": "#30"
        }
      ]
    },
    {
      "id": "web",
      "language": "typescript",
      "typescript": {
        "root": "web",
        "tsConfig": "web/tsconfig.json"
      },
      "rules": {
        "acyclic": [
          { "id": "web-modules-acyclic", "scope": "web/**", "depth": "all", "ignoreEdgeKinds": ["type-only"] }
        ]
      },
      "exceptions": []
    }
  ]
}
```

---

## 5. Architecture Inside `rig`

### Layer Placement and Module Structure

The capability follows [docs/target-architecture.md](../target-architecture.md#layering) strictly — downward references only, acyclic namespaces, one port per external state, and zero `Process.Start` outside `IProc`:

```mermaid
flowchart TD
    subgraph Composition["1. Composition Roots"]
        CLI_ROOT["src/Rig.Cli/Program.cs"]
        WEB_ROOT["src/Rig.Web/RigWebHost.cs"]
    end

    subgraph Features["2. Features"]
        CLI_ARCH["Rig.Cli.Arch (ArchCommand)"]
        WEB_ARCH["Rig.Web.ArchRoutes (/api/ops/arch/*)"]
        CORE_ARCH["Rig.Core.Architecture (Coordinator, Cache, Config)"]
        CORE_CONN["Rig.Core.Connectivity (EstateGraph)"]
    end

    subgraph Adapters["3. Adapters (behind IArchitectureExtractor + IProc)"]
        PORT["IArchitectureExtractor"]
        A_DOTNET["DotnetArchAdapter -> Rig.Arch.Dotnet sidecar"]
        A_TS["TypeScriptArchAdapter -> depcruise"]
        A_PY["PythonArchAdapter -> uv run + grimp"]
        A_RS["RustArchAdapter -> cargo-modules"]
        A_GO["GoArchAdapter -> go list -json"]
        PROC["IProc (Rig.Core.Processes)"]
    end

    subgraph Domain["4. Pure Domain (No I/O)"]
        ARCH_PURE["Rig.Core.Architecture.Model / Rules / Diff"]
        GRAPHS["Rig.Core.Graphs (Tarjan SCC Condensation, DAG Rank)"]
    end

    subgraph Leaves["5. Leaves"]
        ROOTS["Rig.Core.Roots / Config / Text"]
    end

    CLI_ROOT --> CLI_ARCH
    WEB_ROOT --> WEB_ARCH
    CLI_ARCH --> CORE_ARCH
    WEB_ARCH --> CORE_ARCH
    CORE_ARCH --> PORT
    CORE_ARCH --> ARCH_PURE
    CORE_ARCH --> ROOTS
    CORE_CONN --> GRAPHS
    ARCH_PURE --> GRAPHS
    A_DOTNET -.implements.-> PORT
    A_TS -.implements.-> PORT
    A_PY -.implements.-> PORT
    A_RS -.implements.-> PORT
    A_GO -.implements.-> PORT
    A_DOTNET --> PROC
    A_TS --> PROC
    A_PY --> PROC
    A_RS --> PROC
    A_GO --> PROC
```

Key structural choices:

1. **Move Tarjan SCC condensation down to `Rig.Core.Graphs`:** `Rig.Core.Connectivity.Condensation` already implements deterministic Tarjan SCC condensation and `cycle:<sha256[..12]>` IDs. Moving a generic `DirectedGraph` + `Condensation` primitive down into pure-domain `Rig.Core.Graphs` lets both `Rig.Core.Connectivity` and `Rig.Core.Architecture` share it without creating a feature-to-feature edge.
2. **One port (`IArchitectureExtractor`), one adapter per wrapped tool:**
   ```csharp
   public interface IArchitectureExtractor
   {
       string Language { get; }
       Task<ArchExtractionResult> ExtractAsync(ArchExtractionRequest request, CancellationToken cancellationToken = default);
   }
   ```
   Every adapter receives `IProc` through its constructor, never invokes `Process.Start`, respects cancellation and timeouts, and decodes tool output once at the boundary into `ArchGraph`. One shared `FakeArchExtractor` in `tests/Rig.Core.Tests/Fakes/` drives CLI, web, and coordinator behaviour tests; each real adapter gets its own small fixture/contract test against a tiny temp project.
3. **`.NET` sidecar (`src/Rig.Arch.Dotnet`), modeled on `src/Rig.Paket`:**
   - Just as `PaketSidecar` isolates `Paket.Core`, `FSharp.Core`, and `Newtonsoft.Json` out of `Rig.Core`, `Rig.Arch.Dotnet` isolates `TngTech.ArchUnitNET` and `Mono.Cecil` into a sibling executable beside `rig` (`arch-dotnet/Rig.Arch.Dotnet`), invoked through `IProc` with JSON on stdin and `ArchGraph` JSON on stdout.
   - This keeps `Rig.Core` lightweight and makes the `.NET` extractor test through the exact same `IProc` seam as `depcruise`, `grimp`, `cargo-modules`, and `go list`.
4. **Python adapter respects `.ls-lint.yml`:** Because `.ls-lint.yml` bans `.py` files in `rig` outside `tools/image-drift`, `PythonArchAdapter` passes its ~25-line Grimp JSON emitter inline (via `uv run --with grimp python -` with the script on `StdinText` via `IProc`), avoiding any checked-in `.py` script file.
5. **Trust boundary enforcement:** Running build tools, `uv`, `pnpm`, or `cargo` inside untrusted third-party clones (`external/` or `other/` under `CodeRoot`) executes third-party code. `Rig.Core.Architecture` checks `CodeRoot`'s trust predicate and **refuses** to run extractors on untrusted paths unless explicitly overridden with an unsafe opt-in flag (tested by refusal, per [target-architecture.md](../target-architecture.md#safety-gates-are-absolute)).

### CLI Command Surface (`rig arch <verb>`)

Mounts one new area `arch` under `RigApp.BuildRoot()` (parallel to `c4`, `estate`, `governance`, `workspace`), registered in `config/command-ownership.json`:

| Command | Purpose | Key Flags | Exit Codes |
| :--- | :--- | :--- | :--- |
| `rig arch graph [path]` | Extract and emit the normalized JGF v2.1 dependency graph for a repo (or `--from-scip <file>`) | `--json`, `--out <file>`, `--from-scip <file>`, `--target <id>`, `--depth <n>`, `--slice <pattern>`, `--no-build` | `0` ok, `2` error (tool missing, build failed, untrusted path) |
| `rig arch check [path]` | Evaluate `.rig-arch.json` rules and explicit exceptions against the extracted graph | `--json`, `--sarif <file>`, `--target <id>`, `--strict` (fails on warnings & stale exceptions), `--fail-on-stale-exceptions` | `0` clean, `1` violations/drift, `2` error |
| `rig arch diff <base> <head>` | Compare two `ArchGraph` JSON files (or git commits via `--base-ref` / `--head-ref`) | `--json`, `--format table\|markdown`, `--fail-on-regression` | `0` clean (or report-only), `1` regressions with `--fail-on-regression`, `2` error |

**Why these three verbs:**
- They match `rig`'s verb vocabulary (`check` already exists in `rig c4 check` and `governance`; `diff` and `graph` are unambiguous and non-overlapping).
- No `--apply` verb: fixing a cycle or layer violation is a design refactor, not an automated write.
- Status is data: `--json` emits typed records; tables and Markdown are pure renderers over those records.
- **Relationship to `rig c4` and `Rig.Architecture.Tests`:**
  - `rig c4` manages human-authored C4/OKF architecture documentation and zoomable narrative diagrams. `rig arch` extracts ground-truth code dependency graphs, checks rules, and diffs PRs. They do not duplicate each other; in Phase 4, `rig c4 derive` can consume `rig arch graph --json` instead of scraping C# text in `DotnetScan`.
  - `tests/Rig.Architecture.Tests` stays for millisecond in-process `dotnet test` feedback inside `rig` (and can read `.rig-arch.json` or mirror its core invariants), while `rig arch check` gives identical rules across every language and CI pipeline in the estate.

### Web Portal View (`rig web`)

Follows [docs/web-routes.md](../web-routes.md) conventions:

- **Backend routes (`src/Rig.Web/ArchRoutes.cs`):** Mapped from `RigWebHost.CreateAsync`, claiming paths under `/api/ops/arch/...`, `Cache-Control: no-store`, snake_case JSON records, `{"error": ...}` envelope with `400`/`404`/`503`:
  - `GET /api/ops/arch/repos` — managed repos from `config/managed-projects.json`, detected languages, whether `.rig-arch.json` is present, and cached summary metrics (`nodes`, `edges`, `cycles`, `layer_violations`, `feature_cross_edges`).
  - `GET /api/ops/arch/graph?repo=<slug>&target=<id>&depth=<n>&refresh=true|false` — returns the normalized `ArchGraph` plus evaluated rule annotations (violation badges per edge/node, exception status) from a short-lived local cache (same caching model as `ConnectivityRoutes`).
- **Frontend route (`web/router.ts`):** `/ops/arch` and `/ops/arch/<repo>` (already served by `FrontendRoutes` for all `/ops/` paths).
- **Shared `@rtkelly-labs/design-system` primitive (`lib/layeredGraph.ts` + `components/ArchitectureMap.tsx`):**
  - Generalizes `@rtkelly-labs/design-system`'s existing `lib/serviceGraph.ts` (`layoutServiceGraph`) and `components/ServiceMap.tsx` from OTLP service spans to pinned architectural layer bands (`Composition → Features → Adapters → Domain → Leaves → Unassigned`) with Sugiyama barycentre crossing minimization inside each band.
  - Built static-safe throughout so the **exact same component** renders both live in `rig web` (`web/OpsArch.tsx`) and inside zero-JS `ds-report` HTML bundles (`@rtkelly-labs/design-system-report`, `sketch` & `midnight` themes) for Diffra PR reviews.
  - **Two modes over one layout:**
    - **Current System State mode:** full layered DAG, nodes tinted by layer with fan-in/fan-out and instability $I$, downward edges muted, upward layer violations in `intent-danger`, sibling feature-to-feature edges in `intent-warning`, excepted edges dotted, SCC cycles badged with a **Condensed SCC / Expanded Cycles** toggle, `StatCard` KPI strip, and click-to-dim neighbourhood + SCIP-shaped evidence drawer (`sourceSymbol -> targetSymbol` at `relativePath:line`).
    - **System + Diff overlay mode:** keeps the full current system DAG visible at low contrast (`opacity: 0.25`) so the reviewer sees *where in the whole system* the change landed, then overlays added (`+`, `delta-added`), removed (`−`, dashed `delta-removed`), and re-layered (`→`, `delta-moved`) changes — strictly following `design-system`'s `components/review` rule (`delta` tokens for factual change, `intent` tokens only for policy status/violations). Includes *Whole system + diff* / *Changed 1-hop neighbourhood* / *Cycles & violations only* filters.

### Reaching Other Estate Repos (Config Ownership)

Following [docs/target-architecture.md](../target-architecture.md#one-shape-for-every-feature-desired--observed--plan--apply) ("Code holds no policy, so no per-repo maps" and "A project's own build goes to that project's repo"):

1. **Per-repo `.rig-arch.json` is the single source of truth for rules.** Checked into each target repo's root so that repo's CI, Diffra workflows, local developers, and `rig arch` all evaluate the exact same layers, slices, and exceptions.
2. **Estate discovery reuses `config/managed-projects.json` + `CodeRoot`:** `rig web` and estate-wide scans discover local checkouts the exact same way `EstateGraph` does (`personal/`, `rtkelly-labs/`, `Resultful/`). No layer definitions or exceptions are duplicated inside `rig`'s `config/`.
3. **Zero-config fallback:** If a managed repo has no `.rig-arch.json` yet, `rig arch graph` and `rig web` still auto-detect its language(s) from manifests (`.slnx`/`.csproj`/`.fsproj`, `tsconfig.json`/`package.json`, `pyproject.toml`, `Cargo.toml`, `go.mod`) and render an unlayered dependency graph with cycle detection enabled — giving immediate visibility before anyone writes a config file.

---

## 6. Diffra Integration

Formalised in [rtkelly-labs/Diffra#162](https://github.com/rtkelly-labs/Diffra/issues/162), aligning directly with `rtkelly-labs/Diffra`'s dataset and protocol contracts (`Diffra/docs/datasets.md` and `Diffra/docs/protocol.md`):

- **Separation of facts and policy:** Diffra's Delta records **measured structural change only** ("surface, do not enforce"; never `pass`, `warn`, or `fail`). Policy verdicts, if desired, live in Diffra's Assessment layer or in `rig arch check` / SARIF (`diffra/findings@1`).
- **Two complementary datasets:**
  1. **`diffra/arch-graph@1` (primary):** Captures the full normalized graph structure (nodes, edges, cycles, summary metrics) so a PR comparison shows *every* structural change — including new downward edges or new cross-feature coupling that might not yet have a hard blocking rule.
  2. **`diffra/findings@1` (optional, existing Diffra type):** `rig arch check --sarif` emits rule violations as standard SARIF 2.1.0, immediately consumable by Diffra's existing `sarif` converter with zero new Diffra dataset code.

### Proposed Dataset Type: `diffra/arch-graph@1`

- **Converter name:** `rig-arch` (declared in the adopter's Diffra root file as `from: { rig-arch: "arch-graph.json" }`, reading the JSON written by `rig arch graph --json`, format version `1`).
- **Multi-target repos:** Stratified by a Diffra dimension such as `target` (`dotnet`, `web`, `backend`).

#### Dataset `data` Shape (Diffra Conventions)

Follows Diffra's keyed `{ "value": ... }` layout, canonical decimal strings for all numbers, ordinal key sorting, and repo-relative POSIX paths:

| Field | Key | Value |
| :--- | :--- | :--- |
| `nodes` | Node ID (e.g., `Rig.Core.Estate`) | `{ "kind", "project", "layer", "slice", "fileCount", "symbolCount" }` |
| `edges` | `<from>-><to>` | `{ "from", "to", "kind", "weight", "layerRelation", "sameFeatureSlice", "cyclic", "sampleEvidence" }` (`layerRelation` is `down`, `same`, `up`, or `unassigned`; `sampleEvidence` holds up to 3 canonical strings `"sourceSymbol->targetSymbol@file:line"`) |
| `cycles` | `cycle:<sha256[..12]>` | `{ "members": [...], "edgeCount": "..." }` |
| `nodeCount`, `edgeCount`, `cycleCount`, `layerViolationCount`, `featureCrossEdgeCount`, `unassignedNodeCount` | *(scalar)* | Canonical decimal strings (always exact, even when keyed fields are truncated) |

#### Limits and Truncation Budgets

- Safety limits inherit Diffra defaults (64 MiB per file, nesting depth 256, no symlinks or escaping paths).
- `maxKeys` caps `edges` (default e.g. `5000`) and `nodes`. When `edges` exceeds `maxKeys`, the converter retains edges in priority order: **(1)** cyclic edges, **(2)** upward layer-violating edges, **(3)** cross-feature edges, **(4)** highest `weight` edges, and writes the dropped count to Diffra's `truncated` field. Per Diffra rules, missing keys on a truncated side are never reported as removed.

### What a PR Comparison Surfaces

Comparing PR `head` against trusted `merge-base` produces a factual Delta containing:

| Signal | Delta Classification | Surfaced Detail |
| :--- | :--- | :--- |
| **New cycle introduced** | `cycles` key added | Cycle ID, sorted member list, and the new edge(s) that closed the loop with `sampleEvidence` |
| **Cycle broken** | `cycles` key removed | Cycle ID and previously cyclic members |
| **Cycle expanded / shrunk** | Old `cycle:<h1_old>` removed + new `cycle:<h2_new>` added | Diff of member sets (rendered cleanly as cycle growth/shrinkage in reports) |
| **New upward layer edge** | `edges` key added with `layerRelation: "up"` | `from (layer)` → `to (layer)`, `weight`, and `file:line` / `symbol -> symbol` evidence |
| **New feature-to-feature edge** | `edges` key added with `sameFeatureSlice: false` in `features` layer | Source feature → target feature + evidence |
| **New normal edge** | `edges` key added (`down` / `same`) | `from -> to`, `kind`, `weight` |
| **Edge removed** | `edges` key removed | `from -> to` (highlights decoupling improvements) |
| **Edge weight spike** | Matched `edges` key with `weight` delta | Before → after count (surfaced as informational detail, not noisy alert) |
| **Node added / removed / re-layered** | `nodes` key added/removed or `layer` modified | Node ID and before/after layer |
| **Summary deltas** | Scalar counts | `cycleCount`, `layerViolationCount`, `featureCrossEdgeCount`, `edgeCount`, `nodeCount` |

#### Report Outputs

- **HTML report (for people, via `@rtkelly-labs/design-system` `ReviewReportPage` + `ds-report`):** `VerdictBand` (`no verdict` for Delta-only, or Assessment outcome) + `ProvenanceStrip` + headline `DeltaValue` strip (`cycles ↓`, `layer violations ↓`, `feature cross-edges ↓`, `edges`, `nodes`) + **`ArchitectureMap` in System + Diff overlay mode** (static-safe SVG, zero client JS required, `sketch` and `midnight` themes) + three `KeyedDiff` tables for **Cycles**, **Edges** (with `sampleEvidence`), and **Nodes** (layer, fan-in/fan-out, instability Δ).
- **Markdown report (for agents and PR comments, `ReportFormat.Agent` / `ReportFormat.Comment`):** Compact, deterministic sections ordered by severity — **Cycles**, **Layer violations**, **Feature-to-feature edges**, **Other added/removed edges** — each row citing `from -> to` and concrete `sourceSymbol -> targetSymbol (path:line)` so an agent can immediately locate and fix an unwanted dependency without re-running analysis.

---

## 7. Phased Delivery Plan, Risks, and Open Questions

### Phased Delivery Plan

#### Phase 0 — Prerequisites
- Land `30-break-core-cycles` on `main` (so `rig` itself starts cycle-free and `TngTech.ArchUnitNET` is on `main`).
- Extract generic Tarjan SCC condensation and `CycleId` from `Rig.Core.Connectivity.Condensation` into pure-domain `Rig.Core.Graphs` (shared by `Connectivity` and `Architecture`).

#### Phase 1 — Smallest Useful First Slice (.NET + TypeScript, Self-Hosted on `rig`)
Why TypeScript alongside .NET for Phase 1: `rig` itself has both `.NET` (`src/`) and `TypeScript` (`web/`), so Phase 1 proves multi-language normalization end-to-end inside one repo with zero extra infrastructure.
- Define `ArchGraph`, `.rig-arch.json` schema/parser, rule evaluator (layers, independence, acyclicity, explicit exceptions + stale-exception ratchet) in `Rig.Core.Architecture` with table and CsCheck property tests.
- Add `IArchitectureExtractor` port + `FakeArchExtractor` in `tests/Rig.Core.Tests/Fakes/`.
- Implement `DotnetArchAdapter` via `src/Rig.Arch.Dotnet` sidecar wrapping `TngTech.ArchUnitNET` (validated against `rig` C# and `Parquet.TypeProvider` F#).
- Implement `TypeScriptArchAdapter` wrapping `dependency-cruiser` (validated against `rig/web` and `design-system`).
- Ship `rig arch graph` and `rig arch check` (including `--json` and `--sarif`), register in `config/command-ownership.json`, and check `.rig-arch.json` into `rig`.

#### Phase 2 — Python, Local Diff, and `rig web` Interactive DAG
- Implement `PythonArchAdapter` wrapping `grimp` via `uv run` (validated against `hearth`, `ynab-budget-companion`, and `rig/tools/image-drift`).
- Ship `rig arch diff` (base-vs-head JSON diff, table and Markdown renderers).
- Build `src/Rig.Web/ArchRoutes.cs` (`/api/ops/arch/...`) and `/ops/arch` interactive layered-DAG view in `web/` reusing `@rtkelly-labs/design-system`'s `layoutServiceGraph` + orthogonal routing, with layer bands, cycle highlighting, feature-to-feature counters, and edge evidence drawer.

#### Phase 3 — Diffra Integration and Estate Rollout
- Add `diffra/arch-graph@1` dataset type and `rig-arch` converter in `rtkelly-labs/Diffra` (plus Markdown + HTML PR delta renderers).
- Enable PR architecture deltas in CI for `rig`, `blog`, `hearth`, and `Lake.NET`.
- Consolidate `tests/Rig.Architecture.Tests/LayerTests.cs` onto `ArchUnitNET` (reading or matching `.rig-arch.json`) and remove `NetArchTest.Rules`.

#### Phase 4 — Rust, Go, C4 Unification, and Optional SCIP
- Implement `RustArchAdapter` (`cargo-modules` + `cargo metadata`) and `GoArchAdapter` (`go list -json ./...`).
- Evaluate feeding `rig arch graph --json` into `rig c4 derive` so `Rig.Core.C4.DotnetScan` can retire its source-text edge heuristic.
- Evaluate a single `ScipAdapter` if deeper symbol-level call graphs or additional languages are later needed.

### Risks and Mitigations

| Risk | Impact | Mitigation |
| :--- | :--- | :--- |
| **Target .NET TFM / Godot assembly resolution in `Rig.Arch.Dotnet`** | `ArchLoader` calling `Assembly.LoadFrom` can fail if target DLLs target a different TFM or native Godot runtime | Verify during Phase 1 spike whether `ArchUnitNET` loads target DLLs purely via Mono.Cecil PE reading without CLR execution; if `Assembly.LoadFrom` is required and fails across TFMs, inspect directly via `Mono.Cecil.AssemblyDefinition.ReadAssembly` inside `Rig.Arch.Dotnet` or load in a collectible `MetadataLoadContext` |
| **Missing portable PDBs in Release builds** | `il-symbol` edges have exact `sourceSymbol -> targetSymbol` but no `sourceFile:line` | Keep `line` nullable in `EdgeEvidence`; default local/CI builds to Debug or `<DebugType>portable</DebugType>` so sequence points are available |
| **TypeScript barrel re-exports (`index.ts`)** | `dependency-cruiser` attributes edges to the barrel file rather than the underlying implementation module | Enforce explicit barrel/public-interface layers in `.rig-arch.json`; document `compiler-module` fidelity honestly |
| **Python dynamic imports (`importlib`) and runtime coupling** | `grimp` (`import-ast`) cannot see string-computed dynamic imports | Record `resolution: "import-ast"` on every Python graph; keep dynamic plugin loading behind explicit registry modules |
| **Tool availability on developer machines and CI** | Missing `depcruise`, `uv`, `cargo-modules`, or `go` causes confusing failures | Return structured exit code `2` with the exact missing tool and install hint (`Brewfile`, `pnpm`, `uv`, `cargo install`); never auto-install tools during `check`/`graph` |
| **Rule drift between `tests/Rig.Architecture.Tests` and `.rig-arch.json`** | Two copies of `rig`'s layer rules can diverge | Make `.rig-arch.json` the single source of truth; have `Rig.Architecture.Tests` load `.rig-arch.json` (or run the shared pure-domain evaluator directly in-process against the `ArchUnitNET` graph) |
| **Web UI latency on large repos** | Running `dotnet build` or `depcruise` synchronously on HTTP requests stalls `/ops/arch` | Never run builds implicitly on `GET /api/ops/arch/graph`; serve cached snapshots (`--no-build` on refresh, explicit user-triggered refresh) and surface staleness timestamp |

### Open Questions for the Owner

1. **Web portal route & location:** Should the interactive layered-DAG view live under `/ops/arch` + `/api/ops/arch/*` (strictly following [docs/web-routes.md](../web-routes.md)'s rule for new features), or as a top-level tab `/arch` beside `/estate` and `/c4`?
2. **Phase 1 second language:** This spec recommends **TypeScript** (`dependency-cruiser`) alongside **.NET** (`ArchUnitNET`) for Phase 1 because `rig` self-hosts both (`src/` + `web/`). Would you prefer **Python** (`grimp`) as the Phase 1 second language instead (e.g., to cover `hearth` immediately)?
3. **Rule source of truth for `rig` itself:** Once `.rig-arch.json` exists in `rig`, should `tests/Rig.Architecture.Tests` evaluate `.rig-arch.json` directly (single source of truth, retiring `NetArchTest.Rules`), or should `CycleTests.cs` / `LayerTests.cs` remain hand-coded C# assertions?
4. **Build responsibility for `.NET` analysis:** Should `rig arch graph` / `rig arch check` inspect already-built assemblies only (failing with exit `2` if `bin/` is missing/stale, fast and side-effect-free), or optionally run `dotnet build --no-restore` unless `--no-build` is passed?
5. **Diffra dataset granularity:** Should `diffra/arch-graph@1` store the full namespace/module graph (richer PR edge diffs, larger payload subject to `maxKeys`), or start with SARIF (`diffra/findings@1`) plus scalar summary counts (`diffra/table@1`) before introducing a dedicated graph dataset type in Diffra?
6. **Exception expiry policy:** Should `exceptions[].expires` in `.rig-arch.json` be required (forcing a time-box on every technical-debt exemption) or optional (relying on the `issue` reference + stale-exception ratchet alone)?
