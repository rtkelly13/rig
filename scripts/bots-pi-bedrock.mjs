// Minimal stdin/stdout JSON bridge wrapping `earendil-works/pi` against Amazon Bedrock.
// Usage in factory-modules.json:
//   ["node", "scripts/bots-pi-bedrock.mjs", "--model", "anthropic.claude-sonnet", "--family", "anthropic-claude", "--mode", "review"]
// Modes: "review" (Stage 1 silent collector -> ReviewClaim[]) | "discourse" (Stage 3 1-round vote -> DiscourseVote[])
import { spawnSync } from "node:child_process";
import { readFileSync } from "node:fs";

const args = process.argv.slice(2);
const flag = (name, fallback) => {
  const idx = args.indexOf(name);
  return idx >= 0 && idx + 1 < args.length ? args[idx + 1] : fallback;
};

const model = flag("--model", process.env.RIG_BEDROCK_MODEL ?? "anthropic.claude-sonnet");
const family = flag("--family", "anthropic-claude");
const mode = flag("--mode", "review");
const piBin = process.env.RIG_PI_BIN ?? "pi";

const rawInput = readFileSync(0, "utf8").trim();
if (!rawInput) {
  process.stdout.write("[]\n");
  process.exit(0);
}

const payload = JSON.parse(rawInput);
const prompt =
  mode === "discourse"
    ? [
        "You are an anonymized cross-examination reviewer in a 1-round quorum check.",
        "Evaluate ONLY the cited code/evidence below. Do not defer to peer prestige.",
        "Return ONLY a JSON array of DiscourseVote objects:",
        `[{"voter_family":"${family}","vote":"Concur|Withdraw|MaintainDissent","rationale":"...","settling_experiment":"..."}]`,
        "",
        JSON.stringify(payload),
      ].join("\n")
    : [
        "You are a silent Stage 1 code-review collector. Return ONLY verifiable, high-signal defects with primary evidence.",
        "Skip style/formatting nitpicks covered by linters. Return ONLY a JSON array of ReviewClaim objects:",
        `[{"id":"PI-001","collector":"pi-bedrock","kind":"Llm","model_family":"${family}","file":"...","start_line":1,"end_line":1,"category":"security|bug|perf|api|test","severity":"P0|P1|P2|P3","claim":"...","evidence":["file:line"]}]`,
        "",
        JSON.stringify(payload),
      ].join("\n");

const run = spawnSync(piBin, ["--provider", "bedrock", "--model", model, "--print", prompt], {
  encoding: "utf8",
  env: process.env,
  timeout: 180_000,
});

if (run.status !== 0 || !run.stdout) {
  process.stderr.write(run.stderr || `pi exited with status ${run.status}\n`);
  process.stdout.write("[]\n");
  process.exit(0);
}

const match = run.stdout.match(/\[[\s\S]*\]/);
process.stdout.write((match ? match[0] : "[]") + "\n");
