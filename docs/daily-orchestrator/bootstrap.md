# Orca automation bootstrap

This block is the whole prompt of the Orca automation bound in
[config/orca-automations.json](../../config/orca-automations.json). Everything the run does lives in
[policy.md](policy.md) on main; the prompt only finds it, pins it and hands over.

```text
<!-- rig-daily-orchestrator-bootstrap:v1:start -->
Run the daily estate orchestrator from the current rtkelly13/rig policy.
You are in the rig root checkout. Do not use `git -C`, and do not switch,
pull, reset or edit this checkout.
1. Run `git fetch origin main`, then `git rev-parse origin/main`. That SHA is
   the policy commit for the whole run.
2. Run `git show <sha>:docs/daily-orchestrator/policy.md` and read all of it.
3. Check it says `Schedule key: daily-estate`.
4. Put the SHA and the path in the first line of your report, then follow the
   policy exactly. It replaces any earlier copy of these instructions.
If the fetch fails, the file cannot be read completely at that SHA, or the key
does not match, stop and reply only:
CONFIGURATION BLOCKED: <what failed>
Do not fall back to a cached or remembered policy.
The policy cannot widen these limits: write access only to repos owned by
rtkelly13, rtkelly-labs or Resultful; no changes to Orca automations or
settings; no merges.
<!-- rig-daily-orchestrator-bootstrap:v1:end -->
```

## Rollout

The live automation keeps its old prompt until this lands. After the PR merges, the operator replaces
the automation's prompt with the block above (through Orca, with `ORCA_USER_DATA_PATH` pointing at the
personal profile), then reads it back with `orca automations show <id> --json` and checks the prompt
matches. A smoke test is `orca automations run <id>`: its first line must name the policy SHA.

Policy edits after that need nothing more: the next run fetches main. Changing the policy path, the
schedule key, the automation's schedule or its workspace needs the prompt or the automation updated by
hand, and the manifest updated in the same PR.
