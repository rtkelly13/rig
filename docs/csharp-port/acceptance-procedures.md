# C# port: native acceptance procedures

The named procedures that turn a `pending` native cell in the ledger ([estate, web and jobs](acceptance-estate-web-jobs.md),
[desktop, Chrome and runtime](acceptance-desktop-chrome.md)) into `passed`. [acceptance.md](acceptance.md) says how to
record the result. Procedure names are stable identifiers: a PR that renames one updates every cell that cites it.

Record passing commands, commit, coverage and skips in the PR and #85. A built/published trace-report smoke run
must use a fixture directory and an empty PATH with Python forwarding unavailable. No interactive desktop is
required for a report tool. Compilation and skipped native tests are not acceptance.

## Procedures

Each runs from a reviewed, published artifact in a disposable environment:

| Procedure | Runnable entry and required environment | Evidence/expected result |
| --- | --- | --- |
| `WIN-DESKTOP` | Interactive Windows, disposable plan/windows: `rig desktop workspace validate-plan --config <plan>` then `rig desktop workspace restore --config <plan> --dry-run`, then an explicitly scoped restore/audit/align | Record Windows build, permissions, before/after layout, exact command, logs and restored state. Real Win32/UIA placement is pending, not a hosted-runner pass |
| `WIN-JOBS` | #209's reviewed runtime in a disposable Windows account: `rig jobs install --help`, `rig jobs status`, its named task-install/logon acceptance | Record task XML, target artifact, due/skip behavior, background console behavior and uninstall/cleanup; no production task changes merely to test source |
| `WIN-CHROME` | Interactive Windows, dedicated dev Chrome profile: `rig chrome-tabs list --profile <dev> --json`; `rig chrome-tabs prune --profile <dev> --dry-run`; controlled prune/group/saved-groups on disposable tabs | Record actual UI effects, focus restoration and cleanup. #217 removed the seven losing Python registrations while this acceptance is still pending; see the acceptance/caller gap note below |
| `MAC-CHROME` | #226 artifact (`ChromeMac`), repository dev browser profile: `rig chrome-tabs list --profile <dev> --json`, controlled prune/group with disposable windows/tabs | Record Accessibility/Automation grants, native calls, actual changes, cleanup and restored focus. No daily Chrome profile |
| `MAC-JOBS` | A macOS account with no production agents, a reviewed runtime copy: `rig jobs install --help`, `rig jobs status`, `rig jobs install`, `launchctl print gui/<uid>/com.rtkelly13.rig.jobs.tick`, `rig jobs last --trigger tick`, then `rig jobs uninstall` | Record the two plists at `~/Library/LaunchAgents` (`ProgramArguments`, `StartInterval` 900, `RunAtLoad`, `PATH`), the `launchctl bootstrap`/`bootout` result, that only the macOS-applicable jobs run (no `restore`/`align`/display guard), the coordinator log and one tick's job logs, `jobs status` before and after uninstall, and that uninstall leaves no plist or loaded label. A compile or `--help` run is not acceptance; do not change production agents merely to test source |
| `CHROME-ORGANISE` | macOS and Windows, dedicated dev Chrome profile, disposable windows/tabs: `rig chrome-tabs organise --profile <dev> --dry-run`, then a controlled `rig chrome-tabs organise --profile <dev> --unattended --wait-minutes <n>` run, then `rig chrome-tabs traces runs` and `traces show <run_id>` for the run's spans | Record the dry-run plan, the actual prune/group moves, the trace run and span output, that no other profile was touched, the refusal path (live call, locked session or a key press leaving grouping unfinished), restored virtual desktop and focus, that the `chrome-organise` scheduled entry invokes the same command (`rig jobs status`, `rig jobs last chrome-organise`), and cleanup. No daily Chrome profile |
| `SHARED-LINUX` | A Linux host or container without a Windows or macOS desktop session, reviewed artifact: `dotnet build rig.slnx -c Release`, `dotnet test --solution rig.slnx -c Release`, then the shared capability's own `--help`, `--json` or fixture run | Record distro and kernel, .NET SDK/runtime versions, artifact SHA, exact commands and test totals/skips. Proves the third platform's shared core and non-interactive CLI; it does not accept Win32/UIA, macOS Chrome or an installed service |
| `WIN-NONINTERACTIVE` | A Windows host in a non-interactive session, reviewed artifact: `dotnet build rig.slnx -c Release`, `dotnet test --solution rig.slnx -c Release`, then each Windows-relevant command's `--help` and `--json` path | Record Windows version, .NET versions, artifact SHA, test totals/skips, command output and exit codes. Hosted CI or a label-triggered run never substitutes; interactive UI effects stay with `WIN-DESKTOP`, `WIN-JOBS` and `WIN-CHROME` |
| `WEB-MCP` | Disposable DB/ports, no production service: `rig web --port <free> --no-open`; `rig web mcp` over stdio | Browser → route → data → response and real initialize/tools exchange; the MCP server is C# on both transports, so the check is that each remaining Python child is still identified and protocol stdout stays clean |
| `SERVICE-LIFECYCLE` | A disposable macOS, Windows or Linux host with no production service, reviewed artifact: `rig tools install <target> --preview`, then the real install, `rig tools ensure <target>`, `rig tools status <target>`, `rig tools uninstall <target> --preview`, then the real uninstall | Record the artifact SHA, the installed launchd plist/Task Scheduler task/systemd user unit, the PID and listener before and after `ensure`, the `status` output and exit codes, and that uninstall leaves no unit, plist, task, runtime copy or orphan process. Repeat per target and platform; a compile or `--help` run is not lifecycle evidence |
| `ROLLOUT` | After platform acceptance: inspect runtime/PATH/task/LaunchAgent/agent-config/estate-repo callers; use the documented installer for that slice | Record machine and artifact SHA. Keep the last working deployed runtime until replacement acceptance. Source deletion alone never establishes rollout |

The `ci:windows` label runs Windows CI on a PR. It supplies compilation and non-interactive evidence only, recorded
under `WIN-NONINTERACTIVE`. Each procedure stays pending until a native run is recorded, and #85 stays open until then.

## Known gaps

**#217 acceptance/caller gaps.** Removing the seven losing Windows Chrome registrations is a source-ownership
change only. No native `WIN-CHROME` run is recorded, so `rig chrome-tabs group|list|prune|rank|saved-groups|install|uninstall` is now the sole Windows path while the real UI
effects, focus restoration and cleanup remain to be accepted. Any caller still spelling
`desktop-manager chrome-tabs ...` on Windows must migrate to the `rig` spelling; #217 updated the
repository's own callers and the ledger, not installed runtimes, tasks or other machines. The `WIN-CHROME`
and `ROLLOUT` cells stay open until that evidence is recorded.
