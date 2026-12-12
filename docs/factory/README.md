# Factory

The software factory: the state machines every bot runs on, and the loops that drive and align them.
[ADR 0031](../adr/0031-software-factory-is-three-state-machines.md) records the decision.

| Guide | When to read |
|:------|:-------------|
| [machines.md](machines.md) | Before changing a bot, a plug-in or the ledger: the Run, Finding and Policy machines, their events, the effect set and the properties that must hold |
| [loops.md](loops.md) | Before adding a bot or a schedule: the six loops, the coordination mechanisms, and the guardrails that keep bots aligned |
