#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Text;
using System.Text.Json.Nodes;
using Rig.Cli.Rendering;
using Rig.Core.Governance;
using Rig.Core.Text;

namespace Rig.Cli.Governance;

/// <summary>
/// The <c>vision-audit</c> check: enforces a root <c>VISION.md</c> and a shared opening hook paragraph aligned across
/// <c>VISION.md</c>, <c>README.md</c>, and any docs overview page.
/// </summary>
internal sealed partial class GovernanceCommand
{
    private Command VisionAuditCommand()
    {
        var path = new Argument<string?>("path") { Description = "Target repository directory path (defaults to CWD)", Arity = ArgumentArity.ZeroOrOne };
        var all = new Option<bool>("--all", "-a") { Description = "Audit all personal repositories under <code root>/personal" };
        var org = OrgOption();
        var json = new Option<bool>("--json") { Description = "Emit findings as JSON for an agent to act on" };
        var strict = new Option<bool>("--strict") { Description = "Fail on warnings too (such as missing VISION.md links), not only errors" };
        var command = new Command(
            "vision-audit",
            "Audits that repositories have a root VISION.md with an opening hook paragraph aligned with README.md and any docs overview "
            + "(docs/01-overview.md, docs/overview.md, docs/README.md, or docs/index.md). Exits 0 when clean, 1 on findings, 2 when no targets are found.")
        {
            path, all, org, json, strict,
        };
        command.SetAction((parsed, cancellationToken) => VisionAuditAsync(
            parsed.GetValue(path),
            parsed.GetValue(all),
            parsed.GetValue(org),
            parsed.GetValue(json),
            parsed.GetValue(strict),
            cancellationToken));
        return command;
    }

    private async Task<int> VisionAuditAsync(string? path, bool all, string? org, bool json, bool strict, CancellationToken cancellationToken)
    {
        var (policies, repos) = Governed();
        _ = policies;
        var targets = await repos.ResolveTargetsAsync(path, all, host.PersonalDir, host.Cwd, org, cancellationToken).ConfigureAwait(false);
        if (targets.Count == 0)
        {
            if (json)
            {
                var empty = new JsonObject
                {
                    ["results"] = new JsonArray(),
                    ["checks"] = new JsonArray([.. VisionAudit.Checks.Select(name => (JsonNode?)name)]),
                };
                await output.WriteLineAsync(JsonOutput.Format(empty), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await output.WriteLineAsync("❌ No target repositories found.", cancellationToken).ConfigureAwait(false);
            }

            return 2;
        }

        var results = targets.Select(VisionAudit.Audit).ToList();
        if (json)
        {
            var payload = new JsonObject
            {
                ["results"] = new JsonArray([.. results.Select(JsonNode (r) => r.ToJson())]),
                ["checks"] = new JsonArray([.. VisionAudit.Checks.Select(name => (JsonNode?)name)]),
            };
            await output.WriteLineAsync(JsonOutput.Format(payload), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await output.WriteAsync(RenderVisionAudit(results), cancellationToken).ConfigureAwait(false);
        }

        var failed = results.Any(r => r.Failed || (strict && r.HasWarnings));
        return failed ? 1 : 0;
    }

    private static string RenderVisionAudit(IReadOnlyList<VisionAuditResult> results)
    {
        var text = new StringBuilder();
        foreach (var result in results)
        {
            if (result.Findings.Count == 0)
            {
                _ = text.Append("✓ ").Append(result.Repo).Append(": clean\n");
                continue;
            }

            var table = new TextTable($"{result.Repo} — VISION.md audit", [("Check", false), ("Severity", false), ("Where", false), ("Finding", false)]);
            foreach (var finding in result.Findings)
            {
                _ = table.Add(
                    finding.Check,
                    VisionAudit.SeverityName(finding.Severity),
                    finding.Line is { } line ? $"{finding.Path}:{line}" : finding.Path,
                    finding.Message);
            }

            _ = text.Append(table.Render()).Append('\n');
        }

        return text.ToString();
    }
}
