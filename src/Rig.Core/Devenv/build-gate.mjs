#!/usr/bin/env node
// Pre-tool-call hook: holds back an agent's build or test run while the
// machine's build slots are taken, so many agent sessions cannot start builds
// side by side and push an 8 GB laptop into swap until it freezes.
//
//   node build-gate.mjs <port>
//
// The rig web host (127.0.0.1:<port>) owns the queue; this script only asks
// and waits. It sends every shell command to POST /api/gate/build, and the
// host answers "pass" (not a build), "granted" or "wait". While waiting it asks
// again every few seconds, keeping its place with one ticket. After WAIT_MS it
// blocks the command with the host's reason.
//
// One script serves every harness rig wires it into (`rig devenv claude`,
// `codex`, `agy`, `opencode`). Run as a command hook it reads the payload on
// stdin: Claude Code and Codex send tool_input.command and take a
// hookSpecificOutput deny; Antigravity sends toolCall.args.CommandLine and takes
// {"decision":"deny"}. OpenCode's plugin imports gate() instead.
//
// It never breaks a session: a missing host, an older host without the route,
// a slow answer or a payload it does not understand all let the command run.

import { randomUUID } from "node:crypto";
import { realpathSync } from "node:fs";
import { fileURLToPath } from "node:url";

const WAIT_MS = 600_000;
const POLL_MS = 5_000;
const ASK_TIMEOUT_MS = 3_000;
// The host's port when the caller names none: the production web host, or RIG_BUILD_GATE_PORT to aim a test at another.
const DEFAULT_PORT = Number.parseInt(process.env.RIG_BUILD_GATE_PORT ?? "8090", 10);

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

async function ask(port, body) {
  const response = await fetch(`http://127.0.0.1:${port}/api/gate/build`, {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify(body),
    signal: AbortSignal.timeout(ASK_TIMEOUT_MS),
  });
  if (!response.ok) return null;
  const answer = await response.json();
  return typeof answer?.verdict === "string" ? answer : null;
}

// Waits for a build slot. Resolves to null when the command may run, or to the
// reason it may not after WAIT_MS. Never rejects: any failure lets it run.
export async function gate({ command, session = "unknown", port = DEFAULT_PORT }) {
  try {
    const body = { ticket: randomUUID(), session, command };
    const deadline = Date.now() + WAIT_MS;
    let answer = await ask(port, body);
    while (answer?.verdict === "wait" && Date.now() + POLL_MS < deadline) {
      await sleep(POLL_MS);
      answer = await ask(port, body);
    }
    return answer?.verdict === "wait"
      ? `rig build gate: waited ${WAIT_MS / 60_000} minutes for a build slot and none came free (${answer.reason}). ` +
          "Do other work and try the build again later, or tell the user the machine is busy."
      : null;
  } catch {
    return null;
  }
}

// The shell command and session in a hook payload, and how that harness takes a deny.
function read(input) {
  const agy = input?.toolCall;
  if (agy !== undefined) {
    return {
      command: agy?.args?.CommandLine,
      session: input?.conversationId,
      deny: (reason) => ({ decision: "deny", reason }),
    };
  }

  return {
    command: input?.tool_input?.command ?? input?.toolInput?.command,
    session: input?.session_id ?? input?.sessionId,
    deny: (reason) => ({
      hookSpecificOutput: { hookEventName: "PreToolUse", permissionDecision: "deny", permissionDecisionReason: reason },
    }),
  };
}

async function readStdin() {
  const chunks = [];
  for await (const chunk of process.stdin) chunks.push(chunk);
  return Buffer.concat(chunks).toString("utf8");
}

async function main() {
  try {
    const port = Number.parseInt(process.argv[2] ?? `${DEFAULT_PORT}`, 10);
    const { command, session, deny } = read(JSON.parse(await readStdin()));
    const text = Array.isArray(command) && command.every((part) => typeof part === "string") ? command.join(" ") : command;
    if (typeof text === "string") {
      const reason = await gate({ command: text, session: typeof session === "string" ? session : "unknown", port });
      if (reason !== null) process.stdout.write(JSON.stringify(deny(reason)) + "\n");
    }
  } catch {
    // Fail open: the gate must never stop an agent working.
  }
  process.exit(0);
}

const invoked = process.argv[1] !== undefined && (() => {
  try {
    return realpathSync(process.argv[1]) === realpathSync(fileURLToPath(import.meta.url));
  } catch {
    return false;
  }
})();
if (invoked) await main();
