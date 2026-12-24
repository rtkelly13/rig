# Factory

The software factory is one state machine. Findings, stand-down, the shepherd and tasks are layers under it.
[ADR 0031](../adr/0031-software-factory-state-machines.md) records the decision.

| Guide | When to read |
|:------|:-------------|
| [machines.md](machines.md) | Before changing a bot, a plug-in or the ledger: the work machine, its layers and the properties that must hold |
| [events-and-effects.md](events-and-effects.md) | Before adding an event or an effect: who may append it, the closed effect set, and what each state and zone allows |
| [loops.md](loops.md) | Before adding a bot or a schedule: the triggers, the host, and the guardrails that keep bots aligned |
| [overnight.md](overnight.md) | Before scheduling overnight work: the order of triggers, the shepherd, and how a task uses the same machine |
