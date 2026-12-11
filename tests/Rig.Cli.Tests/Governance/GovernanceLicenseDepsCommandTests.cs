using System.CommandLine;
using System.Text.Json.Nodes;
using Rig.Cli.Governance;
using Rig.Core.Governance;
using Rig.Core.Processes;
using Rig.Core.Tests;
using Rig.Core.Tests.Fakes;

namespace Rig.Cli.Tests.Governance;

/// <summary>
/// <c>rig repo-governance license-deps</c> end to end over a pnpm checkout in a temp folder, with git, gh and pnpm faked:
/// the verdict and exit code, <c>--json</c>, <c>--emit</c>, and the incomplete and missing-policy paths.
/// </summary>
public sealed class GovernanceLicenseDepsCommandTests : IDisposable
{
    private const string Slug = "acme/widget";

    private const string LicensePolicyJson = """
        {
          "version": "1.2.3",
          "tiers": {
            "permissive": {"tier": 1, "licenses": ["MIT"]},
            "strong_copyleft": {"tier": 3, "licenses": ["GPL-3.0"]}
          },
          "contexts": {
            "shipped": {"allowed": ["permissive"]},
            "tooling": {"allowed": ["permissive"], "with_exception": ["strong_copyleft"]}
          },
          "exceptions": [
            {"ecosystem": "npm", "package": "gpl-cli", "license": "GPL-3.0", "context": "tooling", "reason": "standalone executable"},
            {"ecosystem": "npm", "package": "gone", "license": "MIT", "context": "tooling", "reason": "removed last month"}
          ]
        }
        """;

    private readonly TempDir _root = new();
    private readonly FakeProc _proc = new();

    public GovernanceLicenseDepsCommandTests()
    {
        File.WriteAllText(_root.File($"checkout/config/{RepoPolicies.FileName}"), """{"defaults": {"expected_owner": "acme"}, "profiles": {"acme": {"repos": ["widget"]}}}""");
        File.WriteAllText(_root.File($"checkout/config/{LicensePolicy.FileName}"), LicensePolicyJson);
        File.WriteAllText(_root.File("personal/widget/pnpm-lock.yaml"), "lockfileVersion: '9.0'\n");
        File.WriteAllText(_root.File("personal/widget/package.json"), """{"name": "widget", "dependencies": {"left-pad": "1"}}""");
        _ = _proc.Answer(new Ran(0, $"git@github.com:{Slug}.git\n", string.Empty), "git", "remote", "get-url", "origin");
        _ = _proc.Answer(new Ran(0, $"{Slug}\n", string.Empty), "gh", "repo", "view");
    }

    public void Dispose() => _root.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Repo => Path.Join(_root.Path, "personal", "widget");

    [Fact]
    public async Task A_shipped_copyleft_package_fails_and_an_excepted_tool_and_stale_exception_are_reported()
    {
        Installed(
            production: """{"MIT": [{"name": "left-pad", "versions": ["1.3.0"]}], "GPL-3.0": [{"name": "gpl-lib", "versions": ["2.0.0"]}]}""",
            everything: """{"MIT": [{"name": "left-pad", "versions": ["1.3.0"]}], "GPL-3.0": [{"name": "gpl-lib", "versions": ["2.0.0"]}, {"name": "gpl-cli", "versions": ["5.0.0"]}]}""");

        var (code, report) = await RunAsync("license-deps", Repo);

        Assert.Equal(1, code);
        Assert.Contains("✗ acme/widget\n   npm (pnpm): read: 1 importer(s), 3 package(s)\n   shipped: GPL-3.0 1, MIT 1\n   tooling: GPL-3.0 1\n", report, StringComparison.Ordinal);
        Assert.Matches(@"gpl-cli\s+GPL-3.0\s+tooling\s+strong_copyleft\s+excepted\s+standalone executable", report);
        Assert.Matches(@"gpl-lib\s+GPL-3.0\s+shipped\s+strong_copyleft\s+violation\s+GPL-3.0 is strong_copyleft: not allowed in shipped", report);
        Assert.DoesNotContain("left-pad", report, StringComparison.Ordinal);
        Assert.Contains("! stale exception: npm:gone@MIT (tooling) matched no package in the repos audited\n", report, StringComparison.Ordinal);
        Assert.EndsWith("\nFAILED: 1 dependency licence violation(s) in 1 repo(s).\n", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clean_repo_passes_and_json_and_emit_carry_the_report_and_inventory()
    {
        const string mit = """{"MIT": [{"name": "left-pad", "versions": ["1.3.0"]}]}""";
        Installed(mit, mit);
        var emitted = Path.Join(_root.Path, "out", "inventory.json");

        var (code, json) = await RunAsync("license-deps", Repo, "--json", "--emit", emitted);
        var (_, listed) = await RunAsync("license-deps", Repo, "--list");

        Assert.Equal(0, code);
        var payload = JsonNode.Parse(json)!;
        Assert.Equal(("1.2.3", "pass"), (payload["policy_version"]!.GetValue<string>(), payload["repos"]![0]!["verdict"]!.GetValue<string>()));
        Assert.Equal(2, payload["stale_exceptions"]!.AsArray().Count);
        var inventory = JsonNode.Parse(await File.ReadAllTextAsync(emitted, Token))!;
        Assert.Equal((DependencyLicenses.InventorySchema, 1), (inventory["schema"]!.GetValue<string>(), inventory["schema_version"]!.GetValue<int>()));
        Assert.Equal(1, inventory["repos"]![0]!["contexts"]!["shipped"]!["packages"]!.GetValue<int>());
        Assert.Matches(@"left-pad\s+MIT\s+shipped\s+permissive\s+allowed", listed);
        Assert.EndsWith("\nSUCCESS: every dependency licence in 1 repo(s) is allowed.\n", listed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_repo_that_cannot_be_read_is_incomplete_and_exits_2()
    {
        var (code, report) = await RunAsync("license-deps", Repo);

        Assert.Equal(2, code);
        Assert.Contains("! acme/widget\n   npm (pnpm): UNREADABLE: node_modules is missing", report, StringComparison.Ordinal);
        Assert.EndsWith("\nIncomplete: 1 repo(s) could not be read.\n", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_policy_exits_2_naming_the_file()
    {
        File.Delete(Path.Join(_root.Path, "checkout", "config", LicensePolicy.FileName));

        var (code, report) = await RunAsync("license-deps", Repo);

        Assert.Equal(2, code);
        Assert.Contains($"{LicensePolicy.FileName}: the file does not exist.", report, StringComparison.Ordinal);
    }

    private void Installed(string production, string everything)
    {
        _ = Directory.CreateDirectory(Path.Join(Repo, "node_modules"));
        _ = _proc.Answer(new Ran(0, everything, string.Empty), "pnpm", "--silent", "licenses", "list", "--json");
        _ = _proc.Answer(new Ran(0, production, string.Empty), "pnpm", "--silent", "licenses", "list", "--prod");
    }

    private async Task<(int Code, string Out)> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        var command = new GovernanceCommand(new GovernanceHost(_root.Path, Repo, Path.Join(_root.Path, "checkout")), _proc, new FixedDay(), output, new FakeGitHub());
        var code = await new RootCommand { command.Build() }.Parse(["repo-governance", .. args])
            .InvokeAsync(new InvocationConfiguration { Output = output, Error = TextWriter.Null }, Token);
        return (code, output.ToString().ReplaceLineEndings("\n"));
    }

    private sealed class FixedDay : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    }
}
