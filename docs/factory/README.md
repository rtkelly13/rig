# Factory

The software factory: the state machines every bot runs on, and the loops that drive and align them.
[ADR 0031](../adr/0031-software-factory-state-machines.md) records the decision.

| Guide | When to read |
|:------|:-------------|
| [machines.md](machines.md) | Before changing a bot, a plug-in or the ledger: the Run, Finding and Policy machines, their events, the effect set and the properties that must hold |
| [events-and-effects.md](events-and-effects.md) | Before adding an event or an effect: who may append each event, the closed effect set, and what each state, zone and Policy state allows |
| [loops.md](loops.md) | Before adding a bot or a schedule: the seven loops, the coordination mechanisms, and the guardrails that keep bots aligned |
| [overnight.md](overnight.md) | Before scheduling overnight work or letting a bot implement anything: the order of overnight work, the PR shepherd, and the capped Task machine |
