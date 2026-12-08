#pragma warning disable RS0030 // Legacy System.CommandLine awaiting DotMake migration (Issue #234)
using System.CommandLine;
using System.Text.Json.Nodes;
using Rig.Cli.Rendering;
using Rig.Cli.Workspace;
using Rig.Core.Config;
using Rig.Core.Governance;
using Rig.Core.Processes;
using Rig.Core.Roots;
using Rig.Core.Text;

namespace Rig.Cli.Governance;

/// <summary>
/// The in-repo files governance writes: <c>license</c>, <c>sync-templates</c> and <c>gitignore</c>.
/// </summary>
internal sealed partial class GovernanceCommand
{
    private Command License()
    {
        var path = PathArgument();
        var audit = new Option<bool>("--audit") { Description = "Audit license without mutating" };
        var enforce = new Option<bool>("--enforce") { Description = "Write/update canonical LICENSE file" };
        var spdx = new Option<bool>("--spdx") { Description = "Scan source files for SPDX headers" };
        var deps = new Option<bool>("--deps") { Description = "Also audit dependency licences against config/license_policy.json" };
        var type = new Option<string?>("--type", "-t") { Description = "Expected license type (MIT, Apache-2.0, BSD-3-Clause, Unlicense)" };
        var holder = new Option<string?>("--holder") { Description = "Expected copyright holder" };
        var org = OrgOption();
        var all = AllOption();
        var command = new Command("license", "Audits and enforces canonical open source licenses and SPDX headers.") { path, audit, enforce, spdx, deps, type, holder, org, all };
        command.SetAction((parsed, cancellationToken) => LicenseAsync(
            new(parsed.GetValue(path), parsed.GetValue(audit), parsed.GetValue(enforce), parsed.GetValue(spdx), parsed.GetValue(deps), parsed.GetValue(type), parsed.GetValue(holder), parsed.GetValue(org), parsed.GetValue(all)),
            cancellationToken));
        return command;
    }

    private async Task<int> LicenseAsync(LicenseOptions options, CancellationToken cancellationToken)
    {
        var audit = options.Audit || !options.Enforce;
        var (policies, repos) = Governed();
        var git = new Git(proc, host.CodeRoot);
        var scopes = EstateScopes.Load(host.ScopesFile);
        var targets = await repos.ResolveTargetsAsync(options.Path, options.All, host.PersonalDir, host.Cwd, options.Org, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(Panel($"License Governance ({options.Type ?? "policy config"})"), cancellationToken).ConfigureAwait(false);
        var year = time.GetUtcNow().Year;
        var failures = 0;
        var table = options.All && !options.Enforce
            ? new TextTable(
                "Estate Licence Audit",
                [("Repo", false), ("Visibility", false), ("Licence", false), ("Holder", false), ("Fork", false), ("Verdict", false), ("Fix", false)])
            : null;
        foreach (var target in targets)
        {
            var name = FolderName(target);
            var identity = await repos.IdentityAsync(target, cancellationToken).ConfigureAwait(false);
            var repo = identity.Resolved
                ? identity.Slug
                : await repos.GhRepoNameAsync(target, cancellationToken).ConfigureAwait(false) is { Length: > 0 } slug ? slug : name;
            var key = await PolicyKeys.OfAsync(git, scopes, target, cancellationToken).ConfigureAwait(false);
            var type = options.Type is { Length: > 0 } given ? given : policies.LicenseType(key);
            var holder = options.Holder is { Length: > 0 } named ? named : policies.CopyrightHolder(key);
            var isFork = identity.IsFork || policies.IsForkLicense(key);
            var isPrivate = string.Equals(identity.Visibility, "PRIVATE", StringComparison.OrdinalIgnoreCase);
            if (options.Enforce)
            {
                var aligned = Licenses.Align(target, type, holder, year, dryRun: false);
                await output.WriteLineAsync($"{(aligned.Changed ? "✓" : "·")} {name} ({repo}): {aligned.Message}", cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var result = Licenses.Inspect(target, type, holder, year, isFork: isFork, isPrivate: isPrivate);
                if (!result.IsAligned)
                {
                    failures++;
                }

                if (table is not null)
                {
                    var visibility = identity.Visibility.Length > 0 ? identity.Visibility.ToLowerInvariant() : "unknown";
                    var licenceText = result.Exists ? result.DetectedType ?? "unknown" : "none";
                    var holderText = result.CopyrightLines.Count > 0 ? string.Join("; ", result.CopyrightLines) : "-";
                    var forkText = isFork ? "yes" : "no";
                    var verdict = result.IsAligned ? (result.Exists ? "ok" : "ok (private)") : "fail";
                    var fix = result.IsAligned ? "-" : string.Join("; ", result.Details);
                    _ = table.Add(repo, visibility, licenceText, holderText, forkText, verdict, fix);
                }
                else if (result.IsAligned)
                {
                    await output.WriteLineAsync($"✓ {name} ({repo}): {(result.Exists ? result.DetectedType : "none (private)")} (valid)", cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await output.WriteLineAsync($"✗ {name} ({repo}): not aligned", cancellationToken).ConfigureAwait(false);
                    foreach (var detail in result.Details)
                    {
                        await output.WriteLineAsync($"   - {detail}", cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            if (options.Spdx)
            {
                var scan = Licenses.AuditSpdx(target, type);
                await output.WriteLineAsync(scan.MissingSpdx.Count > 0
                    ? $"   SPDX: {scan.MissingSpdx.Count}/{scan.TotalFiles} source files missing headers"
                    : $"   SPDX: all {scan.TotalFiles} files compliant", cancellationToken).ConfigureAwait(false);
            }
        }

        if (table is not null)
        {
            await output.WriteAsync(table.Render(), cancellationToken).ConfigureAwait(false);
        }

        var depViolations = 0;
        var depIncomplete = 0;
        if (options.Deps && audit)
        {
            LicensePolicy depPolicy;
            try
            {
                depPolicy = LicensePolicy.Load(host.LicensePolicyFile);
            }
            catch (ConfigLoadException e)
            {
                await output.WriteLineAsync($"✗ {e.Message}", cancellationToken).ConfigureAwait(false);
                return 2;
            }

            var depReports = new List<DependencyLicenseReport>();
            foreach (var target in targets)
            {
                var identity = await repos.IdentityAsync(target, cancellationToken).ConfigureAwait(false);
                var repo = identity.Resolved
                    ? identity.Slug
                    : await repos.GhRepoNameAsync(target, cancellationToken).ConfigureAwait(false) is { Length: > 0 } slug ? slug : FolderName(target);
                var scans = await DependencyLicenses.ScanAsync(proc, target, cancellationToken).ConfigureAwait(false);
                depReports.Add(DependencyLicenses.Evaluate(repo, depPolicy, scans));
            }

            var stale = DependencyLicenses.Stale(depPolicy, depReports);
            var overdue = DependencyLicenses.Overdue(depPolicy, DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime));
            await output.WriteLineAsync(string.Empty, cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(RenderLicenseDeps(depPolicy, depReports, stale, overdue, list: false), cancellationToken).ConfigureAwait(false);
            depViolations = depReports.Sum(r => r.Violations.Count);
            depIncomplete = depReports.Count(r => r.Incomplete);
        }

        if (!audit)
        {
            return 0;
        }

        if (failures > 0 || depViolations > 0)
        {
            if (failures > 0)
            {
                await output.WriteLineAsync($"\nFAILED: {failures} repo(s) failed license compliance.", cancellationToken).ConfigureAwait(false);
            }

            if (depViolations > 0)
            {
                await output.WriteLineAsync($"\nFAILED: {depViolations} dependency licence violation(s).", cancellationToken).ConfigureAwait(false);
            }

            return 1;
        }

        if (depIncomplete > 0)
        {
            await output.WriteLineAsync($"\nIncomplete: {depIncomplete} repo(s) had unreadable dependency manifests.", cancellationToken).ConfigureAwait(false);
            return 2;
        }

        await output.WriteLineAsync("\nSUCCESS: all inspected repos have valid licenses.", cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private Command SyncTemplates()
    {
        var path = PathArgument();
        var audit = new Option<bool>("--audit") { Description = "Audit templates without mutating" };
        var apply = new Option<bool>("--apply") { Description = "Write/update community and issue templates" };
        var dryRun = new Option<bool>("--dry-run") { Description = "Preview template writes without saving" };
        var email = new Option<string?>("--email") { Description = "Contact email for Code of Conduct" };
        var org = OrgOption();
        var all = AllOption();
        var command = new Command("sync-templates", "Audits and synchronizes GitHub Issue Forms, PR templates, and community health files.")
        {
            path, audit, apply, dryRun, email, org, all,
        };
        command.SetAction((parsed, cancellationToken) => SyncTemplatesAsync(
            parsed.GetValue(path), parsed.GetValue(audit), parsed.GetValue(apply), parsed.GetValue(dryRun), parsed.GetValue(email), parsed.GetValue(org), parsed.GetValue(all), cancellationToken));
        return command;
    }

    private async Task<int> SyncTemplatesAsync(string? path, bool audit, bool apply, bool dryRun, string? email, string? org, bool all, CancellationToken cancellationToken)
    {
        audit = audit || !apply;
        var (policies, repos) = Governed();
        var git = new Git(proc, host.CodeRoot);
        var scopes = EstateScopes.Load(host.ScopesFile);
        var targets = await repos.ResolveTargetsAsync(path, all, host.PersonalDir, host.Cwd, org, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(Panel("Community & Issue Templates"), cancellationToken).ConfigureAwait(false);
        var failures = 0;
        foreach (var target in targets)
        {
            var name = FolderName(target);
            var repo = await repos.GhRepoNameAsync(target, cancellationToken).ConfigureAwait(false) is { Length: > 0 } slug ? slug : name;
            if (apply)
            {
                var contact = email is { Length: > 0 }
                    ? email
                    : policies.ContactEmail(await PolicyKeys.OfAsync(git, scopes, target, cancellationToken).ConfigureAwait(false));
                var synced = OssTemplates.Sync(target, new(name, repo, contact), dryRun);
                await WriteGroupAsync(synced.Changed, $"{name} ({repo})", synced.Messages, "all templates up to date").ConfigureAwait(false);
                continue;
            }

            var result = OssTemplates.Inspect(target);
            if (result.IsFullyAligned)
            {
                await output.WriteLineAsync($"✓ {name} ({repo}): all {result.TotalTemplates} templates present", cancellationToken).ConfigureAwait(false);
                continue;
            }

            failures++;
            await output.WriteLineAsync($"! {name} ({repo}): missing {result.Missing.Count}/{result.TotalTemplates} templates", cancellationToken).ConfigureAwait(false);
            foreach (var missing in result.Missing)
            {
                await output.WriteLineAsync($"   - {missing}", cancellationToken).ConfigureAwait(false);
            }
        }

        await SummaryAsync(audit, failures, $"{failures} repo(s) missing community templates.", "Run with --apply to write missing templates.", "all inspected repos have complete community templates.").ConfigureAwait(false);
        return 0;
    }

    private Command Gitignore()
    {
        var path = PathArgument();
        var all = AllOption();
        var org = OrgOption();
        var language = new Option<string?>("--language", "-l") { Description = "Language preset(s) to enforce (e.g. 'python', 'dotnet', 'node')" };
        var apply = new Option<bool>("--apply") { Description = "Apply missing gitignore entries. Without this, audits only." };
        var dryRun = new Option<bool>("--dry-run") { Description = "Preview mutations without applying changes" };
        var json = new Option<bool>("--json") { Description = "Output results as JSON" };
        var command = new Command("gitignore", "Audit or synchronize common .gitignore rules across repositories.") { path, all, org, language, apply, dryRun, json };
        command.SetAction((parsed, cancellationToken) => GitignoreAsync(
            new(parsed.GetValue(path), parsed.GetValue(all), parsed.GetValue(org), parsed.GetValue(language), parsed.GetValue(apply), parsed.GetValue(dryRun), parsed.GetValue(json)),
            cancellationToken));
        return command;
    }

    private async Task<int> GitignoreAsync(GitignoreOptions options, CancellationToken cancellationToken)
    {
        var (policies, repos) = Governed();
        var targets = await repos.ResolveTargetsAsync(options.Path, options.All, host.PersonalDir, host.Cwd, options.Org, cancellationToken).ConfigureAwait(false);
        if (targets.Count == 0)
        {
            await output.WriteLineAsync("❌ No target repositories found.", cancellationToken).ConfigureAwait(false);
            return 2;
        }

        IReadOnlyList<string>? languages = options.Language is { Length: > 0 } given
            ? [.. given.Split(',').Select(part => part.Trim()).Where(part => part.Length > 0)]
            : null;
        var gitignores = new Gitignores(new Git(proc, host.CodeRoot), EstateScopes.Load(host.ScopesFile), policies);
        var rows = new JsonArray();
        var mode = options.Apply ? options.DryRun ? "ENFORCE (DRY-RUN)" : "ENFORCE (APPLY)" : "AUDIT";
        var table = new TextTable("Repository .gitignore Status", [("Repository", false), ("Languages", false), ("Status", false), ("Details", false)]);
        var drift = false;
        foreach (var target in targets)
        {
            var name = FolderName(target);
            if (options.Apply)
            {
                var aligned = await gitignores.AlignAsync(target, options.DryRun, languages, cancellationToken).ConfigureAwait(false);
                rows.Add(WorkspaceCommand.Row(name, target, aligned));
                _ = table.Add(name, WorkspaceCommand.Languages(aligned.Languages), aligned.Status, aligned.Added.Count > 0 ? $"Added: {string.Join(", ", aligned.Added)}" : "Already configured");
                continue;
            }

            var inspected = await gitignores.InspectAsync(target, languages, cancellationToken).ConfigureAwait(false);
            drift |= !inspected.IsAligned;
            rows.Add(WorkspaceCommand.Row(name, target, inspected));
            _ = table.Add(name, WorkspaceCommand.Languages(inspected.Languages), inspected.Status, inspected.MissingLines.Count > 0 ? $"Missing: {string.Join(", ", inspected.MissingLines)}" : "Fully compliant");
        }

        if (options.Json)
        {
            await output.WriteLineAsync(JsonOutput.Format(rows), cancellationToken).ConfigureAwait(false);
            return drift ? 1 : 0;
        }

        await output.WriteAsync(Panel($"Common .gitignore: {mode}"), cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(table.Render(), cancellationToken).ConfigureAwait(false);
        if (!drift)
        {
            return 0;
        }

        await output.WriteLineAsync("\nRun 'repo-governance gitignore --apply' or 'workspace gitignore sync' to fix.", cancellationToken).ConfigureAwait(false);
        return 1;
    }

    private Command Editorconfig()
    {
        var path = PathArgument();
        var audit = new Option<bool>("--audit") { Description = "Audit .editorconfig without mutating" };
        var enforce = new Option<bool>("--enforce") { Description = "Write/update canonical .editorconfig file" };
        var dryRun = new Option<bool>("--dry-run") { Description = "Preview .editorconfig writes without saving" };
        var org = OrgOption();
        var all = AllOption();
        var command = new Command("editorconfig", "Audits and enforces canonical .editorconfig formatting and style rules across repositories.")
        {
            path, audit, enforce, dryRun, org, all,
        };
        command.SetAction((parsed, cancellationToken) => EditorconfigAsync(
            parsed.GetValue(path), parsed.GetValue(audit), parsed.GetValue(enforce), parsed.GetValue(dryRun), parsed.GetValue(org), parsed.GetValue(all), cancellationToken));
        return command;
    }

    private async Task<int> EditorconfigAsync(string? path, bool audit, bool enforce, bool dryRun, string? org, bool all, CancellationToken cancellationToken)
    {
        audit = audit || !enforce;
        var (_, repos) = Governed();
        var targets = await repos.ResolveTargetsAsync(path, all, host.PersonalDir, host.Cwd, org, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(Panel("EditorConfig Governance"), cancellationToken).ConfigureAwait(false);
        var table = new TextTable("Repository .editorconfig Status", [("Repository", false), ("Kind", false), ("Status", false), ("Details", false)]);
        var failures = 0;
        foreach (var target in targets)
        {
            var name = FolderName(target);
            var isDotnet = ReviewToolConfigs.IsDotnetRepo(target);
            var kind = isDotnet ? ".NET" : "General";
            if (enforce)
            {
                var aligned = RepoHygiene.AlignEditorconfig(target, dryRun);
                var detail = aligned.Status switch
                {
                    "already_configured" => "Already configured",
                    "aligned" => dryRun ? "Would create canonical .editorconfig" : "Created canonical .editorconfig",
                    _ => aligned.Reason ?? aligned.Status,
                };
                _ = table.Add(name, kind, aligned.Status, detail);
                continue;
            }

            var inspected = RepoHygiene.InspectEditorconfig(target);
            if (!inspected.IsAligned)
            {
                failures++;
            }

            var status = inspected.IsAligned ? "✓ COMPLIANT" : "✗ DRIFT";
            var message = inspected.IsAligned ? "Valid .editorconfig" : inspected.Reason ?? inspected.Status;
            _ = table.Add(name, kind, status, message);
        }

        await output.WriteAsync(table.Render(), cancellationToken).ConfigureAwait(false);
        if (audit && failures > 0)
        {
            await output.WriteLineAsync($"\nFAILED: {failures} repo(s) failed .editorconfig compliance. Run with --enforce to fix.", cancellationToken).ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync("\nSUCCESS: All inspected repositories are compliant with .editorconfig rules.", cancellationToken).ConfigureAwait(false);
        return 0;
    }

    private sealed record GitignoreOptions(string? Path, bool All, string? Org, string? Language, bool Apply, bool DryRun, bool Json);

    private sealed record LicenseOptions(string? Path, bool Audit, bool Enforce, bool Spdx, bool Deps, string? Type, string? Holder, string? Org, bool All);
}
