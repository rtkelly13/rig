# ADR 0027: Architecture Rules Use ArchUnitNET and Mono.Cecil, Not NetArchTest

- **Status:** Proposed
- **Applies to:** `tests/Rig.Architecture.Tests`
- **Supersedes:** the layer-contract sentence of decision 4 of [ADR 0022](0022-csharp-is-rigs-primary-language.md)
  ("Layer contracts move from import-linter to NetArchTest and project references").

## Context

rig's architecture tests ran on two libraries. ArchUnitNET read the namespace graph for the cycle and role-layering
rules. NetArchTest did two smaller jobs: it answered "does Rig.Core depend on X", and it handed each type to rig's own
predicates as a `Mono.Cecil.TypeDefinition`, which is how the `[CliCommand]` guardrails read members and method bodies.

The estate's .NET testing defaults name ArchUnitNET for architecture rules and reject NetArchTest.Rules: no release
since 2021, no cycle rule, a false positive on records, and no licence in its nuspec. hearth already runs on
ArchUnitNET alone.

## Decision

1. **NetArchTest.Rules is removed.** `Rig.Architecture.Tests` references ArchUnitNET and Mono.Cecil.
2. **Dependency rules ask ArchUnitNET's model.** `Compiled.CoreDependenciesOn(root)` lists each Rig.Core type that
   references anything under `root`, with the type it references.
3. **Rules that read members or IL use Mono.Cecil directly.** ArchUnitNET's model does not keep method bodies, so
   `Compiled.CoreTypes` and `Compiled.CliTypes` are the assemblies' own types as Cecil reads them, and each rule is a
   plain predicate over a `TypeDefinition`. Mono.Cecil was already in the lock (both libraries depend on it); it is now
   declared because the tests use it by name.
4. **The assemblies are read once**, in `Compiled`, for the whole test assembly.

## Consequences

- One architecture library instead of two, and the one the rest of the estate uses.
- `Compiled.CoreTypes` and `Compiled.CliTypes` leave out the compiler's own types (closures, state machines, anonymous
  types, `<PrivateImplementationDetails>`) and anything nested in them. NetArchTest left out the nested ones only, so
  `Core_types_live_under_the_core_namespace` no longer needs its own filter for the rest.
- A failing dependency rule names the type and what it references, where NetArchTest named only the type.
