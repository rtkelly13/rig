using System.Text.Json.Nodes;
using Rig.Core.Governance;
using Rig.Core.Processes;
using Rig.Core.Tests.Fakes;
using Rig.Core.Text;

namespace Rig.Core.Tests.Governance;

/// <summary>
/// <see cref="DependencyLicenses"/>: shipped-versus-tooling classification, exception matching (including stale and
/// overdue ones), verdicts, the inventory, and reading pnpm through a faked process.
/// </summary>
public sealed class DependencyLicensesTests : IDisposable
{
    private static readonly LicensePolicy Policy = LicensePolicy.Parse(LicensePolicyTests.Policy, "test");

    private readonly TempDir _repo = new();

    public void Dispose() => _repo.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DependencyPackage Package(string name, string license, params DependencyUse[] uses) =>
        new("npm", name, license, ["1.0.0"], uses);

    private static DependencyUse ShippedBy(string importer) => new(importer, Published: true, Production: true);

    private static DependencyUse ServedBy(string app) => new(app, Published: false, Production: true);

    private static DependencyUse ToolOf(string importer) => new(importer, Published: true, Production: false);

    private static DependencyLicenseReport Evaluate(params DependencyPackage[] packages) =>
        DependencyLicenses.Evaluate("acme/widget", Policy, [new EcosystemScan("npm", "pnpm", EcosystemStatus.Read, "read", packages)]);

    private static DependencyVerdict Only(DependencyLicenseReport report) => Assert.Single(report.Verdicts);

    [Fact]
    public void A_package_is_shipped_when_any_importer_has_it_in_production()
    {
        var both = Package("react", "MIT", ToolOf("@acme/lib"), ServedBy("@acme/site"));

        Assert.Equal(LicenseContexts.Shipped, both.Context);
        Assert.False(both.ShippedByPublished);
        Assert.Equal(LicenseContexts.Tooling, Package("vitest", "MIT", ToolOf("@acme/lib")).Context);
        Assert.True(Package("react", "MIT", ShippedBy("@acme/lib")).ShippedByPublished);
    }

    [Fact]
    public void Allowed_licences_pass_and_disallowed_ones_are_violations_without_an_exception()
    {
        var report = Evaluate(Package("left-pad", "MIT", ShippedBy("@acme/lib")), Package("gpl-thing", "GPL-3.0", ShippedBy("@acme/lib")));

        Assert.Equal(
            [("gpl-thing", DependencyOutcome.Violation), ("left-pad", DependencyOutcome.Allowed)],
            report.Verdicts.Select(v => (v.Package.Name, v.Outcome)));
        Assert.Contains("not allowed in shipped", Assert.Single(report.Violations).Detail, StringComparison.Ordinal);
        Assert.Empty(report.Matches);
    }

    [Fact]
    public void A_tooling_exception_judges_a_private_apps_production_copy_as_tooling_and_is_needed()
    {
        var verdict = Only(Evaluate(Package("native-lib", "LGPL-3.0-or-later", ServedBy("@acme/site"))));

        Assert.Equal((DependencyOutcome.Excepted, LicenseContexts.Tooling), (verdict.Outcome, verdict.Context));
        Assert.StartsWith("judged as tooling, not shipped: app-only", verdict.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_tooling_exception_cannot_cover_a_package_a_published_importer_ships()
    {
        var report = Evaluate(Package("lightningcss-darwin-arm64", "MPL-2.0", ShippedBy("@acme/lib"), ToolOf("@acme/other")));
        var verdict = Only(report);

        Assert.Equal((DependencyOutcome.Violation, LicenseContexts.Shipped), (verdict.Outcome, verdict.Context));
        Assert.EndsWith("the tooling exception cannot cover it: published @acme/lib ships it", verdict.Detail, StringComparison.Ordinal);
        Assert.False(Assert.Single(report.Matches).Needed);
    }

    [Fact]
    public void A_later_shipped_exception_covers_what_an_earlier_tooling_one_for_the_same_package_cannot()
    {
        var policy = LicensePolicy.Parse(
            LicensePolicyTests.Policy.Replace(
                "\"context\": \"tooling\", \"reason\": \"build binary\"},",
                "\"context\": \"tooling\", \"reason\": \"build binary\"},\n" +
                "{\"ecosystem\": \"npm\", \"package\": \"lightningcss-*\", \"license\": \"MPL-2.0\", \"context\": \"shipped\", \"reason\": \"ships in the lib\"},",
                StringComparison.Ordinal),
            "t");
        var report = DependencyLicenses.Evaluate(
            "acme/widget",
            policy,
            [new EcosystemScan("npm", "pnpm", EcosystemStatus.Read, "read", [Package("lightningcss-darwin-arm64", "MPL-2.0", ShippedBy("@acme/lib"))])]);
        var verdict = Only(report);

        Assert.Equal((DependencyOutcome.Excepted, LicenseContexts.Shipped), (verdict.Outcome, verdict.Context));
        Assert.Equal(LicenseContexts.Shipped, verdict.Exception!.Context);
        Assert.Equal((LicenseContexts.Shipped, true), (Assert.Single(report.Matches).Exception.Context, report.Matches[0].Needed));
    }

    [Fact]
    public void An_exception_for_a_package_the_policy_already_allows_matches_but_is_not_needed()
    {
        var report = Evaluate(Package("lightningcss-linux-x64-gnu", "MPL-2.0", ToolOf("@acme/lib")));

        Assert.Equal(DependencyOutcome.Allowed, Only(report).Outcome);
        var match = Assert.Single(report.Matches);
        Assert.Equal(("lightningcss-*", false), (match.Exception.Package, match.Needed));
        Assert.Equal(["lightningcss-linux-x64-gnu@1.0.0"], match.Packages);
    }

    [Fact]
    public void A_shipped_exception_covers_an_unknown_licence_but_none_covers_a_forbidden_tier()
    {
        var unknown = Only(Evaluate(Package("mystery", "UNLICENSED", ShippedBy("@acme/lib"))));
        var anyCase = Only(Evaluate(Package("mystery", "unlicensed", ShippedBy("@acme/lib"))));
        var gpl = Only(DependencyLicenses.Evaluate(
            "acme/widget",
            LicensePolicy.Parse(LicensePolicyTests.Policy.Replace("\"package\": \"mystery\", \"license\": \"UNLICENSED\"", "\"package\": \"mystery\", \"license\": \"GPL-3.0\"", StringComparison.Ordinal), "t"),
            [new EcosystemScan("npm", "pnpm", EcosystemStatus.Read, "read", [Package("mystery", "GPL-3.0", ShippedBy("@acme/lib"))])]));

        Assert.Equal((DependencyOutcome.Excepted, "unknown"), (unknown.Outcome, unknown.Ruling.Tier));
        Assert.Equal(DependencyOutcome.Excepted, anyCase.Outcome);
        Assert.Equal(DependencyOutcome.Violation, gpl.Outcome);
        Assert.EndsWith("no exception can approve it", gpl.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Stale_exceptions_are_those_no_audited_repo_matched()
    {
        var first = Evaluate(Package("lightningcss-linux-x64-gnu", "MPL-2.0", ToolOf("@acme/lib")));
        var second = Evaluate(Package("native-lib", "LGPL-3.0-or-later", ServedBy("@acme/site")));

        Assert.Equal(["mystery", "native-lib", "never-installed"], DependencyLicenses.Stale(Policy, [first]).Stale.Select(e => e.Package).Order(StringComparer.Ordinal));
        Assert.Equal(["mystery", "never-installed"], DependencyLicenses.Stale(Policy, [first, second]).Stale.Select(e => e.Package).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_exception_whose_ecosystem_was_unread_or_absent_is_undetermined_not_stale()
    {
        var read = Evaluate(Package("lightningcss-linux-x64-gnu", "MPL-2.0", ToolOf("@acme/lib")));
        var unread = DependencyLicenses.Evaluate("acme/other", Policy, [new EcosystemScan("npm", "pnpm", EcosystemStatus.Unreadable, "no node_modules", [])]);
        var dotnetOnly = DependencyLicenses.Evaluate("acme/lib-net", Policy, [new EcosystemScan("nuget", "dotnet", EcosystemStatus.Unsupported, "later", [])]);

        var npmLockfile = DependencyLicenses.Evaluate("acme/legacy", Policy, [new EcosystemScan("npm", "npm", EcosystemStatus.Unsupported, "later", [])]);

        var withUnread = DependencyLicenses.Stale(Policy, [read, unread]);
        var withUnsupported = DependencyLicenses.Stale(Policy, [read, npmLockfile]);
        var nugetOnly = DependencyLicenses.Stale(Policy, [dotnetOnly]);

        Assert.Equal((0, 3), (withUnread.Stale.Count, withUnread.Undetermined.Count));
        Assert.Equal((0, 3), (withUnsupported.Stale.Count, withUnsupported.Undetermined.Count));
        Assert.Empty(DependencyLicenses.Inventory(Policy, [read, npmLockfile])["stale_exceptions"]!.AsArray());
        Assert.Equal((0, 4), (nugetOnly.Stale.Count, nugetOnly.Undetermined.Count));
        Assert.Empty(DependencyLicenses.Inventory(Policy, [dotnetOnly])["stale_exceptions"]!.AsArray());
    }

    [Fact]
    public void Exceptions_past_their_review_date_are_overdue()
    {
        Assert.Empty(DependencyLicenses.Overdue(Policy, new DateOnly(2026, 1, 31)));
        Assert.Equal("native-lib", Assert.Single(DependencyLicenses.Overdue(Policy, new DateOnly(2026, 2, 1))).Package);
    }

    [Fact]
    public void An_unreadable_ecosystem_makes_the_report_incomplete_not_a_pass()
    {
        var report = DependencyLicenses.Evaluate("acme/widget", Policy, [new EcosystemScan("npm", "pnpm", EcosystemStatus.Unreadable, "no node_modules", [])]);

        Assert.True(report.Incomplete);
        Assert.Equal("incomplete", DependencyLicenses.ToJson(report)["verdict"]!.GetValue<string>());
    }

    [Fact]
    public void The_inventory_is_versioned_sorted_and_counts_licences_per_context()
    {
        var report = Evaluate(
            Package("zod", "MIT", ShippedBy("@acme/lib")),
            Package("react", "MIT", ShippedBy("@acme/lib")),
            Package("native-lib", "LGPL-3.0-or-later", ServedBy("@acme/site")),
            Package("gpl-thing", "GPL-3.0", ShippedBy("@acme/lib")));

        var inventory = DependencyLicenses.Inventory(Policy, [report]);
        var repo = inventory["repos"]![0]!;

        Assert.Equal((DependencyLicenses.InventorySchema, 1, "9.9.9"), (inventory["schema"]!.GetValue<string>(), inventory["schema_version"]!.GetValue<int>(), inventory["policy_version"]!.GetValue<string>()));
        Assert.Equal(
            """{"packages":3,"licenses":[{"license":"GPL-3.0","tier":"strong_copyleft","packages":1},{"license":"MIT","tier":"permissive","packages":2}]}""",
            repo["contexts"]!["shipped"]!.ToJsonString());
        Assert.Equal(1, repo["contexts"]!["tooling"]!["packages"]!.GetValue<int>());
        Assert.Equal("violation", repo["verdict"]!.GetValue<string>());
        Assert.Equal("native-lib", repo["exceptions"]![0]!["package"]!.GetValue<string>());
        Assert.Equal(["lightningcss-*", "mystery", "never-installed"], inventory["stale_exceptions"]!.AsArray().Select(e => e!["package"]!.GetValue<string>()));
        Assert.Equal(JsonOutput.Format(inventory), JsonOutput.Format(DependencyLicenses.Inventory(Policy, [Evaluate([.. report.Verdicts.Select(v => v.Package).Reverse()])])));
    }

    [Fact]
    public void Pnpm_output_parses_and_its_empty_answer_reads_as_no_packages()
    {
        const string json = """{"MIT": [{"name": "react", "versions": ["19.0.0"], "license": "MIT"}], "MIT and ISC": [{"name": "@visx/vendor", "versions": ["3.12.0", "3.13.0"]}]}""";

        Assert.Empty(DependencyLicenses.ParsePnpmLicenses("No licenses in packages found\n"));
        Assert.Equal(
            [("react", "MIT", "19.0.0"), ("@visx/vendor", "MIT and ISC", "3.12.0,3.13.0")],
            DependencyLicenses.ParsePnpmLicenses(json).Select(p => (p.Name, p.License, string.Join(',', p.Versions))));
        Assert.ThrowsAny<Exception>(() => DependencyLicenses.ParsePnpmLicenses("[1]"));
    }

    [Fact]
    public async Task Pnpm_is_read_per_importer_splitting_production_from_tooling()
    {
        var proc = PnpmWorkspace();

        var scan = Assert.Single(await DependencyLicenses.ScanAsync(proc, _repo.Path, Token));

        Assert.Equal(EcosystemStatus.Read, scan.Status);
        Assert.Equal(
            [
                ("caniuse-lite", "CC-BY-4.0", "@acme/lib:dev,@acme/site:prod"),
                ("react", "MIT", "@acme/lib:prod,@acme/site:prod"),
                ("vitest", "MIT", "@acme/lib:dev"),
            ],
            scan.Packages.Select(p => (p.Name, p.License, string.Join(',', p.Uses.Select(u => $"{u.Importer}:{(u.Production ? "prod" : "dev")}")))));
        Assert.False(scan.Packages.Single(p => p.Name == "caniuse-lite").ShippedByPublished);
        Assert.True(scan.Packages.Single(p => p.Name == "react").ShippedByPublished);
    }

    [Fact]
    public async Task Pnpm_without_node_modules_or_with_a_failing_list_is_unreadable_not_empty()
    {
        await File.WriteAllTextAsync(_repo.File("pnpm-lock.yaml"), "lockfileVersion: '9.0'\n", Token);
        var missing = Assert.Single(await DependencyLicenses.ScanAsync(new FakeProc(), _repo.Path, Token));

        var proc = PnpmWorkspace().Answer(new Ran(1, string.Empty, "ERR_PNPM_BROKEN boom"), "pnpm", "--silent", "--filter", "@acme/site");
        var failing = Assert.Single(await DependencyLicenses.ScanAsync(proc, _repo.Path, Token));

        Assert.Equal((EcosystemStatus.Unreadable, true), (missing.Status, missing.Detail.StartsWith("node_modules is missing", StringComparison.Ordinal)));
        Assert.Equal((EcosystemStatus.Unreadable, "`pnpm licenses list` failed for @acme/site: ERR_PNPM_BROKEN boom"), (failing.Status, failing.Detail));
    }

    [Fact]
    public async Task A_failing_workspace_listing_or_a_missing_lockfile_is_unreadable()
    {
        var proc = PnpmWorkspace().Answer(new Ran(1, string.Empty, "ERR_PNPM_WORKSPACE nope"), "pnpm", "ls");
        var failing = Assert.Single(await DependencyLicenses.ScanAsync(proc, _repo.Path, Token));

        using var bare = new TempDir();
        _ = bare.File("package.json");
        var unlocked = Assert.Single(await DependencyLicenses.ScanAsync(new FakeProc(), bare.Path, Token));

        Assert.Equal((EcosystemStatus.Unreadable, "`pnpm ls` failed: ERR_PNPM_WORKSPACE nope"), (failing.Status, failing.Detail));
        Assert.Equal((EcosystemStatus.Unreadable, true), (unlocked.Status, unlocked.Detail.StartsWith("package.json without a lockfile", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_importer_that_declares_dependencies_but_lists_none_is_unreadable()
    {
        var proc = PnpmWorkspace();
        _ = proc.Answer(new Ran(0, "No licenses in packages found\n", string.Empty), "pnpm", "--silent", "--filter", "@acme/site");

        var scan = Assert.Single(await DependencyLicenses.ScanAsync(proc, _repo.Path, Token));

        Assert.Equal("@acme/site declares dependencies but pnpm listed none: is it installed?", scan.Detail);
    }

    [Fact]
    public async Task Without_a_workspace_the_root_is_the_only_importer_and_no_filter_is_passed()
    {
        await File.WriteAllTextAsync(_repo.File("pnpm-lock.yaml"), "lockfileVersion: '9.0'\n", Token);
        await File.WriteAllTextAsync(_repo.File("package.json"), """{"name": "app", "private": true, "dependencies": {"react": "19"}}""", Token);
        _ = _repo.Folder("node_modules");
        const string react = """{"MIT": [{"name": "react", "versions": ["19.0.0"]}]}""";
        var proc = new FakeProc().Answer(new Ran(0, react, string.Empty), "pnpm", "--silent", "licenses", "list");

        var scan = Assert.Single(await DependencyLicenses.ScanAsync(proc, _repo.Path, Token));

        Assert.Equal(new DependencyUse("app", Published: false, Production: true), Assert.Single(Assert.Single(scan.Packages).Uses));
        Assert.DoesNotContain(proc.Requests, r => r.Argv.Contains("--filter") || r.Argv.Contains("ls"));
    }

    [Fact]
    public async Task NuGet_python_and_npm_lockfiles_are_reported_as_not_yet_supported()
    {
        _ = _repo.File("widget.slnx");
        _ = _repo.File("pyproject.toml");
        _ = _repo.File("package-lock.json");

        var scans = await DependencyLicenses.ScanAsync(new FakeProc(), _repo.Path, Token);

        Assert.Equal(
            [("npm", EcosystemStatus.Unsupported), ("nuget", EcosystemStatus.Unsupported), ("python", EcosystemStatus.Unsupported)],
            scans.Select(s => (s.Ecosystem, s.Status)));
        Assert.Empty(await DependencyLicenses.ScanAsync(new FakeProc(), _repo.Folder("empty"), Token));
        Assert.Equal("unaudited", DependencyLicenses.Evaluate("acme/widget", Policy, scans).Verdict);
    }

    // Two importers: @acme/lib (published) ships react and builds with vitest and caniuse-lite; @acme/site (private) serves react and caniuse-lite.
    private FakeProc PnpmWorkspace()
    {
        File.WriteAllText(_repo.File("pnpm-lock.yaml"), "lockfileVersion: '9.0'\n");
        _ = _repo.Folder("node_modules");
        File.WriteAllText(_repo.File("packages/lib/package.json"), """{"name": "@acme/lib", "dependencies": {"react": "19"}}""");
        File.WriteAllText(_repo.File("apps/site/package.json"), """{"name": "@acme/site", "private": true, "dependencies": {"react": "19"}}""");
        File.WriteAllText(_repo.File("pnpm-workspace.yaml"), "packages: ['packages/*', 'apps/*']\n");

        // pnpm prints one array per project tree; read them all.
        var importers = new JsonArray(new JsonObject { ["name"] = "@acme/lib", ["path"] = Path.Join(_repo.Path, "packages", "lib"), ["private"] = false }).ToJsonString()
            + "\n" + new JsonArray(new JsonObject { ["name"] = "@acme/site", ["path"] = Path.Join(_repo.Path, "apps", "site"), ["private"] = true }).ToJsonString();
        const string libProd = """{"MIT": [{"name": "react", "versions": ["19.0.0"]}]}""";
        const string libAll = """{"MIT": [{"name": "react", "versions": ["19.0.0"]}, {"name": "vitest", "versions": ["3.0.0"]}], "CC-BY-4.0": [{"name": "caniuse-lite", "versions": ["1.0.1"]}]}""";
        const string siteProd = """{"MIT": [{"name": "react", "versions": ["19.0.0"]}], "CC-BY-4.0": [{"name": "caniuse-lite", "versions": ["1.0.1"]}]}""";
        return new FakeProc()
            .Answer(new Ran(0, importers, string.Empty), "pnpm", "ls", "--recursive")
            .Answer(new Ran(0, libAll, string.Empty), "pnpm", "--silent", "--filter", "@acme/lib", "licenses", "list", "--json")
            .Answer(new Ran(0, libProd, string.Empty), "pnpm", "--silent", "--filter", "@acme/lib", "licenses", "list", "--prod")
            .Answer(new Ran(0, siteProd, string.Empty), "pnpm", "--silent", "--filter", "@acme/site", "licenses", "list");
    }
}
