#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Text.Json.Nodes;
using Rig.Cli.Rendering;
using Rig.Core.Estate;
using Rig.Core.Orca;
using Rig.Core.Processes;
using Rig.Core.Storage;
using Rig.Core.Text;

namespace Rig.Cli.Estate;

/// <summary>
/// <c>rig estate sessions</c>: triages local Orca sessions and worktrees, classifying each as ready to offload to a
/// paired Orca machine (<c>move</c> / <c>push-then-move</c>), already present remotely (<c>already-remote</c>),
/// finished and removable (<c>remove</c>), or kept locally (<c>keep</c>). Read-only unless <c>--apply</c>.
/// </summary>
/// <param name="host">Working directory (the current worktree is never offloaded).</param>
/// <param name="bridge">Reads local/remote Orca sessions and executes offloads.</param>
/// <param name="git">Inspects cleanliness and pushes clean branches on <c>--apply</c>.</param>
/// <param name="isMacOs">Whether this host is macOS (enables macOS host-bound heuristics).</param>
/// <param name="output">Where the triage table or JSON goes.</param>
/// <param name="error">Where warnings and failures go.</param>
/// <param name="sourceRole">This machine's recorded role (<c>personal</c>, <c>factory</c>, or <c>unset</c>).</param>
internal sealed class SessionsCommand(
    EstateHost host,
    IOrcaSessionBridge bridge,
    Git git,
    bool isMacOs,
    TextWriter output,
    TextWriter error,
    MachineRole sourceRole = MachineRole.Unset)
{
    /// <summary>The <c>sessions</c> subcommand.</summary>
    public Command Build()
    {
        var to = new Option<string?>("--to")
        {
            Description = "Target paired Orca environment (id or name, e.g. 100.66.13.122). Auto-selected when exactly one paired environment exists.",
        };
        var repos = new Option<string[]>("--repo")
        {
            Description = "Only include these repositories (repeatable).",
            AllowMultipleArgumentsPerToken = false,
        };
        var all = new Option<bool>("--all") { Description = "Include inactive sessions without agents, unread flags, or open/finished PRs." };
        var includeWorking = new Option<bool>("--include-working") { Description = "Also plan offloading sessions whose agent is currently working." };
        var removeLocal = new Option<bool>("--remove-local") { Description = "With --apply, remove the local worktree through Orca after creating the remote copy." };
        var apply = new Option<bool>("--apply") { Description = "Push clean branches when needed and create matching worktrees/agents on --to." };
        var json = new Option<bool>("--json") { Description = "Emit machine-readable JSON." };

        var command = new Command(
            "sessions",
            "Triage local Orca sessions and offload portable work to a paired Orca machine.\n\n"
            + "Read-only unless --apply. Classifies each local worktree as `move`, `push-then-move`, `already-remote`, "
            + "`remove` (merged/closed PR), or `keep` (current worktree, dirty, working, host-bound, or repo missing on target).")
        {
            to, repos, all, includeWorking, removeLocal, apply, json,
        };
        command.SetAction((parsed, cancellationToken) => RunAsync(
            new Args(
                parsed.GetValue(to),
                parsed.GetValue(repos) ?? [],
                parsed.GetValue(all),
                parsed.GetValue(includeWorking),
                parsed.GetValue(removeLocal),
                parsed.GetValue(apply),
                parsed.GetValue(json)),
            cancellationToken));
        return command;
    }

    private sealed record Args(
        string? To,
        string[] Repos,
        bool All,
        bool IncludeWorking,
        bool RemoveLocal,
        bool Apply,
        bool Json);

    private async Task<int> RunAsync(Args args, CancellationToken cancellationToken)
    {
        string? targetSelector = args.To;
        TargetHostState? target = null;
        try
        {
            if (string.IsNullOrWhiteSpace(targetSelector))
            {
                var envs = await bridge.ListEnvironmentsAsync(cancellationToken).ConfigureAwait(false);
                if (envs.Count == 1)
                {
                    targetSelector = envs[0].Name;
                }
            }

            if (!string.IsNullOrWhiteSpace(targetSelector))
            {
                target = await bridge.ReadTargetHostAsync(targetSelector, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OrcaUnavailableException e)
        {
            await error.WriteLineAsync($"Could not reach paired Orca target: {e.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
            if (args.Apply || !string.IsNullOrWhiteSpace(args.To))
            {
                return 2;
            }
        }

        if (args.Apply && target is null)
        {
            await error.WriteLineAsync("Pass --to <environment> (or pair a single remote Orca server) before running --apply.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 2;
        }

        IReadOnlyList<LocalSessionSnapshot> raw;
        try
        {
            raw = await bridge.ListLocalSessionsAsync(host.WorkingDirectory, cancellationToken).ConfigureAwait(false);
        }
        catch (OrcaUnavailableException e)
        {
            await error.WriteLineAsync($"Could not read local Orca sessions: {e.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 2;
        }

        var policy = new SessionTriagePolicy(args.All, args.IncludeWorking, isMacOs, sourceRole);
        var repoFilter = args.Repos.Length > 0 ? new HashSet<string>(args.Repos, StringComparer.OrdinalIgnoreCase) : null;
        var offload = new SessionOffload(bridge, git);
        var enriched = await offload.EnrichGitStateAsync(raw, repoFilter, policy, cancellationToken).ConfigureAwait(false);
        var plan = SessionTriage.Plan(enriched, target, policy);
        var final = args.Apply
            ? await offload.ApplyAsync(plan, args.RemoveLocal, cancellationToken).ConfigureAwait(false)
            : plan;

        if (args.Json)
        {
            await output.WriteLineAsync(Dump(final, target?.Environment, sourceRole, args.Apply).AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await RenderAsync(final, target?.Environment, sourceRole, args.Apply, cancellationToken).ConfigureAwait(false);
        }

        return final.Any(d => d.Failed) ? 1 : 0;
    }

    internal static string Dump(IReadOnlyList<SessionDecision> rows, string? target, MachineRole sourceRole, bool applied)
    {
        var payload = new JsonObject
        {
            ["target"] = target,
            ["source_role"] = sourceRole.ToString().ToLowerInvariant(),
            ["applied"] = applied,
            ["summary"] = new JsonObject
            {
                ["total"] = rows.Count,
                ["move"] = rows.Count(r => r.Verdict == SessionTriage.Move),
                ["push_then_move"] = rows.Count(r => r.Verdict == SessionTriage.PushThenMove),
                ["factory_work"] = rows.Count(r => r.FactoryWork),
                ["already_remote"] = rows.Count(r => r.Verdict == SessionTriage.AlreadyRemote),
                ["remove"] = rows.Count(r => r.Verdict == SessionTriage.Remove),
                ["keep"] = rows.Count(r => r.Verdict == SessionTriage.Keep),
            },
            ["sessions"] = new JsonArray([.. rows.Select(r => (JsonNode)new JsonObject
            {
                ["verdict"] = r.Verdict,
                ["factory_work"] = r.FactoryWork,
                ["repo"] = r.Session.Repo,
                ["workspace"] = r.Session.DisplayName,
                ["branch"] = r.Session.Branch,
                ["path"] = r.Session.Path,
                ["worktree_id"] = r.Session.WorktreeId,
                ["status"] = r.Session.Status,
                ["unread"] = r.Session.Unread,
                ["agent"] = r.Session.Agent?.AgentType,
                ["agent_state"] = r.Session.Agent?.State,
                ["linked_pr"] = r.Session.LinkedPrNumber,
                ["pr_state"] = r.Session.LinkedPrState,
                ["dirty_files"] = r.Session.DirtyFiles,
                ["unpushed_commits"] = r.Session.UnpushedCommits,
                ["recommended_agent"] = r.RecommendedAgent,
                ["target_environment"] = r.TargetEnvironment,
                ["target_repo_id"] = r.TargetRepoId,
                ["reason"] = r.Reason,
                ["outcome"] = r.Outcome,
                ["remote_worktree_id"] = r.RemoteWorktreeId,
                ["detail"] = r.Detail,
            })]),
        };
        return JsonOutput.Format(payload);
    }

    private async Task RenderAsync(IReadOnlyList<SessionDecision> rows, string? target, MachineRole sourceRole, bool applied, CancellationToken cancellationToken)
    {
        var mode = applied ? "applied" : "dry run — pass --apply to offload";
        var targetLabel = target ?? "(no paired environment)";
        var roleLabel = sourceRole == MachineRole.Unset ? string.Empty : $" · source: {sourceRole.ToString().ToLowerInvariant()}";
        var title = $"Orca session triage -> {targetLabel}{roleLabel} ({mode})";
        var columns = applied
            ? new (string, bool)[] { ("Verdict", false), ("Repo", false), ("Workspace", false), ("Branch", false), ("Outcome", false), ("Detail", false) }
            : new (string, bool)[] { ("Verdict", false), ("Repo", false), ("Workspace", false), ("Branch", false), ("Agent", false), ("Reason", false) };
        var table = new TextTable(title, columns);
        foreach (var row in rows)
        {
            if (applied)
            {
                _ = table.Add(
                    row.Verdict,
                    row.Session.Repo,
                    row.Session.DisplayName,
                    row.Session.Branch,
                    row.Outcome ?? "-",
                    row.Detail ?? row.Reason);
            }
            else
            {
                var agent = row.Session.Agent is { } a ? $"{a.AgentType}:{a.State}" : "-";
                _ = table.Add(
                    row.Verdict,
                    row.Session.Repo,
                    row.Session.DisplayName,
                    row.Session.Branch,
                    agent,
                    row.Reason);
            }
        }

        var counts = new[]
        {
            $"{rows.Count(r => r.Verdict == SessionTriage.Move)} move",
            $"{rows.Count(r => r.Verdict == SessionTriage.PushThenMove)} push-then-move",
            $"{rows.Count(r => r.Verdict == SessionTriage.AlreadyRemote)} already-remote",
            $"{rows.Count(r => r.Verdict == SessionTriage.Remove)} remove",
            $"{rows.Count(r => r.Verdict == SessionTriage.Keep)} keep",
        };
        await output.WriteLineAsync((table.Render() + "\n" + string.Join(" · ", counts)).AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}
