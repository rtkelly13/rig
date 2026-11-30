// OpenCode plugin: holds back a shell build or test run while the machine's
// build slots are taken, using the same rig build gate as the Claude Code,
// Codex and Antigravity hooks (../build-gate.mjs, installed beside it by
// `rig devenv opencode`). A throw from execute.before fails that one tool call
// with the message, which the model sees; gate() never throws, so a missing
// rig host lets every command run.

import { gate } from "../build-gate.mjs";

async function check(tool, command, session) {
  if (tool !== "shell" && tool !== "bash") return;
  if (typeof command !== "string") return;
  const reason = await gate({ command, session: typeof session === "string" ? session : "unknown" });
  if (reason !== null) throw new Error(reason);
}

// OpenCode 1.x plugin API, which Orca selects with the same variable.
const v1 = async () => ({
  "tool.execute.before": async (input, output) => check(input?.tool, output?.args?.command, input?.sessionID),
});

export default process.env.ORCA_OPENCODE_PLUGIN_API === "v1" ? v1 : {
  id: "rig-build-gate",
  setup: async (ctx) => {
    await ctx.tool.hook("execute.before", (event) => check(event?.tool, event?.input?.command, event?.sessionID));
  },
};
