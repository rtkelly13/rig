import { Plugin } from "@opencode/plugin"

/**
 * Shell tokens and substitutions that chain commands or evade glob matching.
 */
const FORBIDDEN_SHELL_TOKENS = [";", "&&", "||", "$(", "`", "\n", "\r"]

/**
 * Strict command prefixes forbidden by estate security policy.
 */
const FORBIDDEN_PREFIXES = [
  "rm -rf",
  "git reset --hard",
  "git clean -fd",
  "git branch -D",
  "git -C",
  "pnpm --filter",
  "pnpm -F",
  "pnpm --dir",
  "pnpm -C",
  "gh repo delete",
]

/**
 * Lightweight OpenCode safety guard plugin.
 *
 * - Intercepts tool execution right before the `shell` tool runs.
 * - Enforces hard estate policy boundaries and blocks subshell / chaining bypasses.
 * - Does NOT overwrite or interfere with user approval prompts (`ask` tier) or allowed commands.
 */
export default Plugin.define({
  id: "estate-guard",
  async setup(ctx) {
    await ctx.tool.hook("execute.before", (event) => {
      if (event.tool !== "shell") {
        return
      }

      const rawCommand = (event.input as { command?: unknown } | undefined)?.command
      if (typeof rawCommand !== "string") {
        return
      }

      const command = rawCommand.trim()
      if (!command) {
        return
      }

      // 1. Reject chaining operators and command substitutions
      for (const token of FORBIDDEN_SHELL_TOKENS) {
        if (command.includes(token)) {
          throw new Error(
            `[Estate Guard] Chained operators and command substitutions are denied: "${command}". Run direct commands only.`
          )
        }
      }

      // 2. Reject commands matching denied policy prefixes
      for (const prefix of FORBIDDEN_PREFIXES) {
        if (command === prefix || command.startsWith(`${prefix} `)) {
          throw new Error(
            `[Estate Guard] Command is hard-denied by estate policy: "${command}".`
          )
        }
      }
    })
  },
})
