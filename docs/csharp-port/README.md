# C# port

[Issue #85](https://github.com/rtkelly13/rig/issues/85) tracks the migration under ADR 0022. The source port is complete (#285): rig is C#, and `tools/image-drift` is the one Python project.

| Guide | Read when |
| --- | --- |
| [ownership.md](ownership.md) | Porting or deleting a command: inspected ownership ledger, CI refusals, exact duplicate baseline and rollout inventory |
| [acceptance.md](acceptance.md) | Recording or reviewing acceptance for a ported capability: one row per capability/platform with owner, PR, state, evidence and the still-pending native procedure |
| [acceptance-estate-web-jobs.md](acceptance-estate-web-jobs.md) | The ledger rows for the ownership gate, triage, jobs, estate, web and root tools |
| [acceptance-desktop-chrome.md](acceptance-desktop-chrome.md) | The ledger rows for Chrome, the runtime, C4, the desktop workspace manager and `work list` |
| [acceptance-procedures.md](acceptance-procedures.md) | Running a native acceptance procedure (`WIN-DESKTOP`, `MAC-JOBS`, `ROLLOUT` and the rest) and the gaps still open |
