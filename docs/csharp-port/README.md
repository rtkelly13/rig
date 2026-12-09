# C# port

[Issue #85](https://github.com/rtkelly13/rig/issues/85) tracks the migration under ADR 0022. The source port is complete (#285): rig is C#. The brand pipeline `image_drift` was the last Python project; it is deleted (ADR 0029), with `rig image cuts` replacing its export.

| Guide | Read when |
| --- | --- |
| [ownership.md](ownership.md) | Why the command-ownership gate was retired, and the named native acceptance procedures, rollout included |
| [acceptance.md](acceptance.md) | Recording or reviewing acceptance for a ported capability: one row per capability/platform with owner, PR, state, evidence and the still-pending native procedure |
