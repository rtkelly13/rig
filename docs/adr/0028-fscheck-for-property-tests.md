# ADR 0028: Property Tests Use FsCheck

- **Status:** Proposed
- **Applies to:** `tests/Rig.Core.Tests`
- **Supersedes:** "CsCheck (property tests)" in decision 4 of [ADR 0022](0022-csharp-is-rigs-primary-language.md).
  Qualifies decision 6 of [ADR 0025](0025-paket-for-nuget-dependencies.md) on where FSharp.Core may load.

## Context

ADR 0022 chose CsCheck as the counterpart to Hypothesis. The estate's .NET testing defaults have since been set by
evaluation, and they name FsCheck 3: it found every planted bug and shrank to the minimal counterexample 20 times in
20 where CsCheck did so 0 times in 20, it shrinks state machines, and it runs asynchronous properties natively. The
cost it accepts is speed (6 to 10 times slower per 1,000 passing cases) and more set-up. The defaults keep CsCheck
for very large or hot property suites; rig has 17 properties in six files, none of them hot. hearth has already moved.

## Decision

1. **Property tests use FsCheck 3**, called from plain `[Fact]` methods (no adapter package).
2. **Inputs come from `tests/Rig.Core.Tests/Properties.cs`**, whose arbitraries all shrink: a ranged integer, one of a
   set of values, an array, and FsCheck's own `Zip`, `Convert`, `Filter` and `Nullable` over those. FsCheck's
   `Gen.Choose(...).ToArbitrary()` and `Gen.Elements(...)` generate but do not shrink, so tests do not use them
   directly.
3. **CsCheck is removed** from `paket.dependencies`.

## Consequences

- A failing property reports its smallest input and a seed to replay it.
- Asynchronous properties are ordinary synchronous `[Fact]` methods; FsCheck waits for each case.
- **FSharp.Core enters the Main lock** (FsCheck depends on it), referenced only by `Rig.Core.Tests`. ADR 0025's point
  stands: it never enters `Rig.Core` or the published `rig`, and the sidecar keeps its own pinned copy in its group.
- Two generators changed shape, not range. A tiling is picked evenly from all thirteen layouts, where a column layout
  used to be one pick in six; and the slot to split is an index taken modulo the slot count.
