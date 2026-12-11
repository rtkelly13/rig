#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Rig.Cli.Rendering;
using Rig.Core.Config;
using Rig.Core.Governance;
using Rig.Core.Text;

namespace Rig.Cli.Governance;

/// <summary>
/// <c>license-deps</c>: audits each repo's dependency licences against <c>config/license_policy.json</c>. A sibling of
/// <c>license</c> rather than a flag on it: <c>license</c> checks the repo's own LICENSE file and none of its flags
/// (<c>--enforce</c>, <c>--type</c>, <c>--holder</c>, <c>--spdx</c>) mean anything for dependencies, while this one
/// has its own outputs (<c>--json</c>, <c>--emit</c>) and exit codes.
/// </summary>
internal sealed partial class GovernanceCommand
{
    private Command LicenseDeps()
    {
        var path = PathArgument();
        var json = new Option<bool>("--json") { Description = "Print the full report as JSON: every package, its context, tier and outcome" };
        var emit = new Option<string?>("--emit")
        {
            Description = $"Write the inventory ({DependencyLicenses.InventorySchema} v{DependencyLicenses.InventorySchemaVersion}) to this path: "
                + "licences per context with package counts, exceptions matched, and stale exceptions",
        };
        var list = new Option<bool>("--list") { Description = "List every package, not only exceptions and violations" };
        var org = OrgOption();
        var all = AllOption();
        var command = new Command(
            "license-deps",
            "Audits dependency licences against config/license_policy.json. Each package is shipped (in a production tree) or "
            + "tooling (anything else) and is judged by its licence tier in that context, or by a named exception. Reads pnpm "
            + "workspaces per importer; NuGet, Python and npm/yarn lockfiles are reported as not yet supported. Exits 0 when "
            + "every package is allowed, 1 on a violation, 2 when an ecosystem could not be read. Stale exceptions (matching "
            + "nothing in the repos audited, whose ecosystem was read) and a past review_by are warnings.")
        {
            path, json, emit, list, org, all,
        };
        command.SetAction((parsed, cancellationToken) => LicenseDepsAsync(
            new(parsed.GetValue(path), parsed.GetValue(json), parsed.GetValue(emit), parsed.GetValue(list), parsed.GetValue(org), parsed.GetValue(all)),
            cancellationToken));
        return command;
    }

    private async Task<int> LicenseDepsAsync(LicenseDepsOptions options, CancellationToken cancellationToken)
    {
        LicensePolicy policy;
        try
        {
            policy = LicensePolicy.Load(host.LicensePolicyFile);
        }
        catch (ConfigLoadException e)
        {
            await output.WriteLineAsync($"✗ {e.Message}", cancellationToken).ConfigureAwait(false);
            return 2;
        }

        var (_, repos) = Governed();
        var targets = await repos.ResolveTargetsAsync(options.Path, options.All, host.PersonalDir, host.Cwd, options.Org, cancellationToken).ConfigureAwait(false);
        var reports = new List<DependencyLicenseReport>();
        foreach (var target in targets)
        {
            var repo = await repos.GhRepoNameAsync(target, cancellationToken).ConfigureAwait(false) is { Length: > 0 } slug ? slug : FolderName(target);
            var scans = await DependencyLicenses.ScanAsync(proc, target, cancellationToken).ConfigureAwait(false);
            reports.Add(DependencyLicenses.Evaluate(repo, policy, scans));
        }

        var stale = DependencyLicenses.Stale(policy, reports);
        var overdue = DependencyLicenses.Overdue(policy, DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime));
        if (options.Emit is { Length: > 0 } emitPath)
        {
            var full = Path.GetFullPath(emitPath, host.Cwd);
            _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, JsonOutput.Format(DependencyLicenses.Inventory(policy, reports)) + "\n", new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        }

        if (options.Json)
        {
            var payload = new JsonObject
            {
                ["policy_version"] = policy.Version,
                ["repos"] = new JsonArray([.. reports.Select(JsonNode (r) => DependencyLicenses.ToJson(r))]),
                ["stale_exceptions"] = new JsonArray([.. stale.Stale.Select(e => (JsonNode?)e.Key)]),
                ["undetermined_exceptions"] = new JsonArray([.. stale.Undetermined.Select(e => (JsonNode?)e.Key)]),
                ["overdue_exceptions"] = new JsonArray([.. overdue.Select(e => (JsonNode?)e.Key)]),
            };
            await output.WriteLineAsync(JsonOutput.Format(payload), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await output.WriteAsync(RenderLicenseDeps(policy, reports, stale, overdue, options.List), cancellationToken).ConfigureAwait(false);
        }

        var violations = reports.Sum(r => r.Violations.Count);
        var incomplete = reports.Count(r => r.Incomplete);
        if (!options.Json)
        {
            var summary = violations > 0
                ? $"\nFAILED: {violations} dependency licence violation(s) in {reports.Count(r => r.Violations.Count > 0)} repo(s)."
                : incomplete > 0
                    ? $"\nIncomplete: {incomplete} repo(s) could not be read."
                    : $"\nSUCCESS: every dependency licence in {reports.Count} repo(s) is allowed.";
            await output.WriteLineAsync(summary, cancellationToken).ConfigureAwait(false);
        }

        return violations > 0 ? 1 : incomplete > 0 ? 2 : 0;
    }

    private static string RenderLicenseDeps(
        LicensePolicy policy, IReadOnlyList<DependencyLicenseReport> reports, StaleExceptions stale, IReadOnlyList<LicenseWaiver> overdue, bool list)
    {
        var text = new StringBuilder(Panel($"Dependency Licenses (policy v{policy.Version})"));
        foreach (var report in reports)
        {
            var mark = report.Violations.Count > 0 ? "✗" : report.Incomplete ? "!" : report.Unaudited ? "·" : "✓";
            _ = text.Append(CultureInfo.InvariantCulture, $"{mark} {report.Repo}\n");
            if (report.Ecosystems.Count == 0)
            {
                _ = text.Append("   no dependency manifests found\n");
            }

            foreach (var scan in report.Ecosystems)
            {
                _ = text.Append(CultureInfo.InvariantCulture, $"   {scan.Ecosystem} ({scan.Tool}): {StatusWord(scan.Status)}: {scan.Detail}\n");
            }

            foreach (var context in LicenseContexts.All)
            {
                var counts = report.Verdicts.Where(v => v.Context == context)
                    .GroupBy(v => v.Package.License, StringComparer.Ordinal)
                    .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => $"{g.Key} {g.Count()}")
                    .ToList();
                if (counts.Count > 0)
                {
                    _ = text.Append(CultureInfo.InvariantCulture, $"   {context}: {string.Join(", ", counts)}\n");
                }
            }

            var rows = report.Verdicts.Where(v => list || v.Outcome != DependencyOutcome.Allowed || v.Exception is not null).ToList();
            if (rows.Count > 0)
            {
                var table = new TextTable(null, [("Package", false), ("Licence", false), ("Context", false), ("Tier", false), ("Outcome", false), ("Why", false)]);
                foreach (var row in rows)
                {
                    var context = row.Context == row.Package.Context ? row.Context : $"{row.Context} (was {row.Package.Context})";
                    var why = row.Detail ?? (row.Exception is not null ? $"allowed anyway; exception {row.Exception.Package} not needed" : string.Empty);
                    _ = table.Add(row.Package.Name, row.Package.License, context, row.Ruling.Tier, DependencyLicenses.Outcome(row.Outcome), why);
                }

                _ = text.Append(table.Render());
            }

            _ = text.Append('\n');
        }

        foreach (var exception in stale.Stale)
        {
            _ = text.Append(CultureInfo.InvariantCulture, $"! stale exception: {exception.Key} matched no package in the repos audited\n");
        }

        if (stale.Undetermined.Count > 0)
        {
            _ = text.Append(CultureInfo.InvariantCulture, $"· {stale.Undetermined.Count} exception(s) not checked for staleness: their ecosystem was not read in every repo audited\n");
        }

        foreach (var exception in overdue)
        {
            _ = text.Append(CultureInfo.InvariantCulture, $"! exception past review_by {exception.ReviewBy:yyyy-MM-dd}: {exception.Key}\n");
        }

        return text.ToString();
    }

    private static string StatusWord(EcosystemStatus status) => status switch
    {
        EcosystemStatus.Read => "read",
        EcosystemStatus.Unsupported => "not yet supported",
        _ => "UNREADABLE",
    };

    private sealed record LicenseDepsOptions(string? Path, bool Json, string? Emit, bool List, string? Org, bool All);
}
