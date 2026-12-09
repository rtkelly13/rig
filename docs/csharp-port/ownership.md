# C# port: command ownership (retired) and native acceptance

Tracking: [#85](https://github.com/rtkelly13/rig/issues/85), ADR 0022, and
[#30](https://github.com/rtkelly13/rig/issues/30) (G5).

## The ownership gate is retired

During the Python-to-C# port, `tools/command-ownership` inspected every executable surface (the composed C# command
tree on all three platforms, mains, file apps, projects, Node scripts, launchers, scheduled jobs and MCP tools) and
checked it against a reviewed ledger, `config/command-ownership.json`. It refused a second implementation of one
capability, a platform claim that discovery contradicted, an unreviewed surface, and a retired surface or file coming
back. Its job was to keep Python and C# from both owning a command while slices moved across.

The port finished with #285, and the gate was deleted once it could no longer catch anything the port needed:

- **Commands**: every row had to equal discovery field for field, so the ledger was a hand-copied snapshot.
- **Overlap baseline and duplicate-owner check**: with only C# inspected, discovery derived one capability per command
  path and already refused a repeated path, so the check could not fire.
- **Retired ids**: 146 of 155 named Python surfaces (`py:`, `fallback:`, `python-job:`, `module:`, `script:`) that
  discovery no longer emitted, so they could never match.

The `RetiredFiles` check that refused 369 deleted Python paths coming back is replaced by a broader rule: rig's
`script_ban` policy in [`config/repo_policies.json`](../../config/repo_policies.json) bans `.py` and `.pyi` in every
folder, and `.ls-lint.yml` (run by `ls-lint/action` in the `lint` job, which the required `ci` check needs) enforces it. Before, the `.py` ban
reached only the repository root. There are no exceptions: the last Python, `tools/image-drift`, was deleted by
[ADR 0029](../adr/0029-brand-masters-are-committed-files.md).

What went with it, knowingly: the nine scheduled-job tombstones for the old `desktop-manager` and Python job lines, the refusal of an unlisted executable
project, and CI's composition of the Windows and macOS command trees on a Linux runner. The `rig
--export-command-tree` entry point is replaced by `rig help surface`, which reads the live tree and, with `--check`,
gates its shape in CI ([development.md](../development.md#standards-and-quality-gates)); what the surface should
contain is left to review. The last ledger and the tool are
in git history before this change.

`tools/image-drift` was never inside the gate. ADR 0029 deleted it after porting only its cut export (`rig image cuts`).
Python left on purpose: the Windows `pythonw` task launcher, `uvx mdformat` (`rig md-lint`) and `uvx zizmor` in CI.

## Native acceptance

Named remaining acceptance procedures, all run from a reviewed/published artifact in a disposable environment:

| Procedure | Runnable entry and required environment | Evidence/expected result |
| --- | --- | --- |
| `WIN-DESKTOP` | Interactive Windows, disposable plan/windows: `rig desktop workspace validate-plan --config <plan>` then `rig desktop workspace restore --config <plan> --dry-run`, then an explicitly scoped restore/audit/align | Record Windows build, permissions, before/after layout, exact command, logs and restored state. Real Win32/UIA placement is pending, not a hosted-runner pass |
| `WIN-JOBS` | #209's reviewed runtime in a disposable Windows account: `rig jobs install --help`, `rig jobs status`, its named task-install/logon acceptance | Record task XML, target artifact, due/skip behavior, background console behavior and uninstall/cleanup; no production task changes merely to test source |
| `WIN-CHROME` | Interactive Windows, dedicated dev Chrome profile: `rig chrome-tabs list --profile <dev> --json`; `rig chrome-tabs prune --profile <dev> --dry-run`; controlled prune/group/saved-groups on disposable tabs | Record actual UI effects, focus restoration and cleanup. #217 removed the seven losing Python registrations while this acceptance is still pending; see the acceptance/caller gap note below |
| `MAC-CHROME` | #226 artifact (`ChromeMac`), repository dev browser profile: `rig chrome-tabs list --profile <dev> --json`, controlled prune/group with disposable windows/tabs | Record Accessibility/Automation grants, native calls, actual changes, cleanup and restored focus. No daily Chrome profile |
| `CHROME-ORGANISE` | macOS and Windows, dedicated dev Chrome profile, disposable windows/tabs: `rig chrome-tabs organise --profile <dev> --dry-run`, then a controlled `rig chrome-tabs organise --profile <dev> --unattended --wait-minutes <n>` run, then `rig chrome-tabs traces runs` and `traces show <run_id>` for the run's spans | Record the dry-run plan, the actual prune/group moves, the trace run and span output, that no other profile was touched, the refusal path (live call, locked session or a key press leaving grouping unfinished), restored virtual desktop and focus, that the `chrome-organise` scheduled entry invokes the same command (`rig jobs status`, `rig jobs last chrome-organise`), and cleanup. No daily Chrome profile |
| `SHARED-LINUX` | A Linux host or container without a Windows or macOS desktop session, reviewed artifact: `dotnet build rig.slnx -c Release`, `dotnet test --solution rig.slnx -c Release`, then the shared capability's own `--help`, `--json` or fixture run | Record distro and kernel, .NET SDK/runtime versions, artifact SHA, exact commands and test totals/skips. Proves the third platform's shared core and non-interactive CLI; it does not accept Win32/UIA, macOS Chrome or an installed service |
| `WIN-NONINTERACTIVE` | A Windows host in a non-interactive session, reviewed artifact: `dotnet build rig.slnx -c Release`, `dotnet test --solution rig.slnx -c Release`, then each Windows-relevant command's `--help` and `--json` path | Record Windows version, .NET versions, artifact SHA, test totals/skips, command output and exit codes. Hosted CI or a label-triggered run never substitutes; interactive UI effects stay with `WIN-DESKTOP`, `WIN-JOBS` and `WIN-CHROME` |
| `WEB-MCP` | Disposable DB/ports, no production service: `rig web --port <free> --no-open`; `rig web mcp` over stdio | Browser → route → data → response and real initialize/tools exchange; the MCP server is C# on both transports, so the check is that each remaining Python child is still identified and protocol stdout stays clean |
| `SERVICE-LIFECYCLE` | A disposable macOS, Windows or Linux host with no production service, reviewed artifact: `rig tools install <target> --preview`, then the real install, `rig tools ensure <target>`, `rig tools status <target>`, `rig tools uninstall <target> --preview`, then the real uninstall | Record the artifact SHA, the installed launchd plist/Task Scheduler task/systemd user unit, the PID and listener before and after `ensure`, the `status` output and exit codes, and that uninstall leaves no unit, plist, task, runtime copy or orphan process. Repeat per target and platform; a compile or `--help` run is not lifecycle evidence |
| `ROLLOUT` | After platform acceptance: inspect runtime/PATH/task/LaunchAgent/agent-config/estate-repo callers; use the documented installer for that slice | Record machine and artifact SHA. Keep the last working deployed runtime until replacement acceptance. Source deletion alone never establishes rollout |

Windows CI can be triggered from this Mac by the `ci:windows` label. It supplies compilation/noninteractive
evidence only, recorded under `WIN-NONINTERACTIVE`. These procedures remain pending until a native run is
recorded. Do not close #85 until they are.

**#217 acceptance/caller gaps.** Removing the seven losing Windows Chrome registrations is a source-ownership
change only. No native `WIN-CHROME` run is recorded from this Mac, so `rig chrome-tabs group|list|prune|rank|saved-groups|install|uninstall` is now the sole Windows path while the real UI
effects, focus restoration and cleanup remain to be accepted. Any caller still spelling
`desktop-manager chrome-tabs ...` on Windows must migrate to the `rig` spelling; #217 updated the
repository's own callers, not installed runtimes, tasks or other machines. The `WIN-CHROME`
and `ROLLOUT` rows above stay open until that evidence is recorded.
